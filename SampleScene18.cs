#nullable enable
using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Mononotonka.Samples.ThreeD;

namespace Mononotonka;

/// <summary>生成したサーキットとパイプ、3つの診断路面を走行します。</summary>
internal sealed partial class SampleScene18 : IScene
{
    private const float CircuitRideHeight = 1.22f;
    // 診断コースも生成コースも同じ吸着力で比べる。
    internal const float SharedCourseAdhesion = 2400f;
    private const float SharedPullScale = 3f;
    private const float SharedCourseGravity = 123f, SharedCourseGravityRange = 15f;
    private HoverSettings3D _settings = new();
    private Mesh3D? _roadLight, _roadDark, _body, _nose;
    private CollisionWorld3D _world = null!;
    private HoverMotor3D _motor = null!;
    private FollowCamera3D _follow = null!;
    private Camera3D _camera = null!;
    private const string OverviewTarget = "SampleScene18.Overview";
    private const int OverviewWidth = 280, OverviewHeight = 208;
    private Camera3D _overviewCamera = null!;
    private bool _overviewCreated;
    private (Vector3 Position, Vector3 Up, Vector3 Forward, int FaceId) _start;
    private HoverStep3D _step;
    private HoverRelease3D _lastRelease;
    private KeyboardState _previous;
    private double _accumulator;
    private const float MaxPitch = MathF.PI / 6f, PitchResponseSeconds = .5f;
    private const float CruiseSpeed = 75f, DashSpeed = 90f, ExcessRetentionPerSecond = .7f;
    private float _excessDeceleration;
    private float _pitchInput, _pitch;
    private int _mode;
    private bool _jumpPending;
    private float _airSeconds, _awaySeconds;
    private bool _jumpFlight;

    /// <summary>診断シーン用の機体メッシュを生成し、生成したサーキットで開始します。</summary>
    public void Initialize()
    {
        var hull = BuildCarHull();
        _body = Ton.G3D.CreateMesh(hull.Vertices, hull.Indices, Color.Gold);
        _nose = Ton.G3D.CreateBox(new Vector3(0.54f, 0.16f, 0.67f), Color.White);
        _previous = Keyboard.GetState();
        SelectRoute(4);
        Ton.Gra.CreateRenderTarget(OverviewTarget, OverviewWidth, OverviewHeight);
        _overviewCreated = true;
    }

    /// <summary>対象路面を読み込み、表示と衝突判定を同時に切り替えます。</summary>
    private void SelectRoute(int mode, bool createMeshes = true)
    {
        ReleaseRace();
        float rideHeight = mode is 4 or 6 ? CircuitRideHeight : 1f;
        _settings = new HoverSettings3D
        {
            RideHeight = rideHeight, ReleaseHeight = rideHeight + 1f,
            Gravity = Vector3.Down * 19.62f,
            CarryLandingSpeed = true,
            AdhesionPullScale = SharedPullScale, AttachedGravityScale = 1f,
            CourseGravity = SharedCourseGravity, CourseGravityRange = SharedCourseGravityRange
        };
        var (course, position, up, forward, faceId) = mode >= 4
            ? GenerateRace(mode, createMeshes) : HoverDiagnosticCourse.Create(mode);
        if (createMeshes)
        {
            _roadLight?.Dispose();
            _roadDark?.Dispose();
            _roadLight = mode < 4 ? HoverDiagnosticCourse.CreateMesh(course, true, mode) : null;
            _roadDark = mode < 4 ? HoverDiagnosticCourse.CreateMesh(course, false, mode) : null;
        }
        _overviewCamera = CreateOverviewCamera(course, mode);
        _world = course.CreateCollisionWorld();
        _motor = new HoverMotor3D(_world, _settings);
        _excessDeceleration = (1f - MathF.Pow(ExcessRetentionPerSecond, _settings.StepSeconds)) / _settings.StepSeconds;
        _follow = FollowCamera3D.Create(CameraPreset.Pipe);
        _follow.Options.Distance = mode == 2 ? 4f : 5.5f;
        _follow.Options.Height = 1.6f;
        _start = (position, up, forward, faceId);
        _mode = mode;
        ResetDrive();
    }

    /// <summary>路面ごとの開始点へ戻し、物理、カメラ、操作履歴を初期化します。</summary>
    private void ResetDrive()
    {
        _checkpoint = _laps = 0;
        _energy = 65;
        _raceTime = _best = 0;
        _lastRaceEvent = "";
        RecoverDrive();
    }

    /// <summary>最後に通過した正規の地点へ、走破状況を保って戻します。</summary>
    private void RecoverDrive()
    {
        var spawn = _start;
        if (_mode == 4 && _checkpoint > 0 && _track!.TryGetAnchor("respawn" + _checkpoint, out var anchor))
            spawn = (anchor.Position, anchor.Up, anchor.Forward, anchor.FaceId);
        Matrix frame = Matrix.CreateWorld(Vector3.Zero, spawn.Forward, spawn.Up);
        _motor.Reset(spawn.Position, Quaternion.CreateFromRotationMatrix(frame), faceId: spawn.FaceId);
        _tracker?.Reset(spawn.Position, LocateCar());
        _boost = 0;
        _camera = _follow.Reset(GetCameraTarget(), _world);
        _accumulator = 0;
        _pitchInput = _pitch = 0;
        _step = default;
        _lastRelease = default;
        _airSeconds = _awaySeconds = 0;
        _jumpFlight = false;
        _jumpPending = false;
        _rampJumpSpeed = 0;
    }

    /// <summary>物理姿勢を追従カメラが使う座標と向きに変換します。</summary>
    private FollowTarget3D GetCameraTarget()
    {
        var state = _motor.State;
        return new FollowTarget3D(state.Position, state.Velocity,
            Vector3.Transform(Vector3.Forward, state.Orientation),
            Vector3.Transform(Vector3.Up, state.Orientation),
            state.Contact?.Normal);
    }

    /// <summary>操作を読み込み、ホバーを固定刻み、カメラを描画フレームごとに更新します。</summary>
    public void Update(GameTime gameTime)
    {
        var keys = Keyboard.GetState();
        if (Pressed(keys, Keys.D1) && _mode != 1) SelectRoute(1);
        else if (Pressed(keys, Keys.D2) && _mode != 2) SelectRoute(2);
        else if (Pressed(keys, Keys.D3) && _mode != 3) SelectRoute(3);
        else if (Pressed(keys, Keys.D4) && _mode != 4) SelectRoute(4);
        else if (Pressed(keys, Keys.D5) && _mode != 5) SelectRoute(5);
        else if (Pressed(keys, Keys.D6) && _mode != 6) SelectRoute(6);
        else if (Ton.Input.IsJustPressed("L")) SelectRoute(_mode == 1 ? 6 : _mode - 1);
        else if (Ton.Input.IsJustPressed("R")) SelectRoute(_mode == 6 ? 1 : _mode + 1);
        if (Pressed(keys, Keys.R) || Ton.Input.IsJustPressed("X")) ResetDrive();
        if (Pressed(keys, Keys.D)) _debug = !_debug;
        _jumpPending |= Pressed(keys, Keys.Space) || Ton.Input.IsJustPressed("Y");
        _previous = keys;

        float elapsed = (float)Math.Min(gameTime.ElapsedGameTime.TotalSeconds, 0.10);
        var stick = ReadControls();
        _pitchInput = stick.Y;
        float throttle = Ton.Input.IsPressed("B") ? -1f : Ton.Input.IsPressed("A") ? 1f : 0f;
        UpdateDrive(elapsed, new Vector2(stick.X, throttle));
    }

    /// <summary>右旋回と機首下げを正とし、軸ごとに方向キーを左スティックより優先します。</summary>
    private static Vector2 ReadControls()
    {
        var stick = Ton.Input.GetLeftStick();
        bool left = Ton.Input.IsPressed("Left"), right = Ton.Input.IsPressed("Right");
        bool up = Ton.Input.IsPressed("Up"), down = Ton.Input.IsPressed("Down");
        if (left || right) stick.X = (right ? 1f : 0f) - (left ? 1f : 0f);
        if (up || down) stick.Y = (up ? 1f : 0f) - (down ? 1f : 0f);
        return stick;
    }

    /// <summary>固定刻みで走行し、空中でコース全体から離れたときだけ開始点に戻します。</summary>
    private void UpdateDrive(float elapsed, Vector2 controls)
    {
        if (elapsed <= 0) return;
        _accumulator += elapsed;
        while (_accumulator >= _settings.StepSeconds)
        {
            Vector3 velocity = _motor.State.Velocity;
            Quaternion orientation = _motor.State.Orientation;
            Vector3 forward = Vector3.Transform(Vector3.Forward, orientation);
            // 平面で空中にいる間は、丘の登り角のままアクセルで上昇し続けないようにします。
            if ((_mode is 3 or 4) && !_motor.State.Contact.HasValue)
            {
                forward.Y = 0;
                forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : Vector3.Zero;
            }
            float speed = Vector3.Dot(velocity, forward);
            float drive = Math.Min(MathF.Max(0, controls.Y) * 23f, MathF.Max(0, CruiseSpeed - speed) / _settings.StepSeconds);
            if (!_motor.State.Contact.HasValue && _pitch < 0) drive *= 1 + _pitch;
            Vector3 acceleration = drive * forward + MathF.Min(0, controls.Y) * velocity * 3f;
            // プレートの加速中は目標速度を超えていても切り下げません。
            if (_boost > 0)
            {
                float target = _mode == 6 ? OrbitDashSpeed : DashSpeed;
                acceleration += forward * Math.Clamp((target - speed) / _settings.StepSeconds - drive, 0f, 16f);
            }
            float jumpSpeed = MathF.Max(_jumpPending ? 13f : 0f, _rampJumpSpeed);
            bool airborne = !_motor.State.Contact.HasValue || jumpSpeed > 0;
            if (!airborne && _boost <= 0 && speed > CruiseSpeed)
                acceleration -= forward * ((speed - CruiseSpeed) * _excessDeceleration);
            float pitchStep = _settings.StepSeconds / PitchResponseSeconds;
            _pitch += Math.Clamp((airborne ? _pitchInput : 0f) - _pitch, -pitchStep, pitchStep);
            if (airborne)
            {
                // 引き起こしによる減速は前進中だけ適用し、後退を防ぎます。
                float thrust = _pitch * 12f;
                acceleration += forward * MathF.Max(thrust, -MathF.Max(0, Vector3.Dot(velocity, forward)) / _settings.StepSeconds);
            }
            _rampJumpSpeed = 0;
            _step = _motor.Step(new HoverInput3D
            {
                DriveAcceleration = acceleration,
                AirPitch = airborne ? _pitch : 0f,
                // 機体の上軸に対する正回転は左旋回。
                TurnRate = -controls.X * 1.6f,
                JumpSpeed = jumpSpeed
            });
            if (_tracker != null) RaceTick();
            if (_step.Release != default) _lastRelease = _step.Release;
            _jumpPending = false;
            _accumulator -= _settings.StepSeconds;
            if (IsOffCourse())
            {
                RecoverDrive();
                return;
            }
        }
        _camera = _follow.Update(GetCameraTarget(), default, elapsed, _world);
    }

    /// <summary>最寄りの路面から30 m以上離れた状態が1秒続き、ジャンプの猶予も過ぎたかを判定します。</summary>
    private bool IsOffCourse()
    {
        if (_motor.State.Contact.HasValue)
        {
            _airSeconds = _awaySeconds = 0;
            _jumpFlight = false;
            return false;
        }

        if (_step.Release == HoverRelease3D.Jump) _jumpFlight = true;
        _airSeconds += _settings.StepSeconds;
        bool nearRoad = _world.OverlapSphere(_motor.State.Position, 30f,
            CollisionMask3D.Road, Span<OverlapHit3D>.Empty) != 0;
        _awaySeconds = nearRoad ? 0 : _awaySeconds + _settings.StepSeconds;
        return _awaySeconds >= 1f && (!_jumpFlight || _airSeconds >= 2f);
    }

    /// <summary>キーボードの新規押下のみを検出します。</summary>
    private bool Pressed(KeyboardState keys, Keys key) => keys.IsKeyDown(key) && _previous.IsKeyUp(key);

    /// <summary>全頂点が小画面の余白内に収まる固定カメラを作ります。診断用パイプは横、立体八の字は斜め上、道路は真上から見ます。</summary>
    private static Camera3D CreateOverviewCamera(Course3D course, int mode)
    {
        const float fov = MathHelper.PiOver4;
        const float margin = 14f;
        Vector3 back = mode >= 3 ? Vector3.Up : Vector3.Right;
        Vector3 up = mode >= 3 ? Vector3.Right : Vector3.Up;
        // 立体八の字は長い X 軸を画面の横に取り、斜め上から交差部の高低差を見せる。
        if (mode == 5)
        {
            back = Vector3.Normalize(new Vector3(0, 1, 0.45f));
            up = Vector3.Cross(back, Vector3.Right);
        }
        Vector3 right = Vector3.Cross(up, back);
        Vector3 min = course.Vertices[0], max = min;
        foreach (var p in course.Vertices)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        // 各頂点の奥行きも含め、透視投影後に上下左右の余白を確保できる距離を求めます。
        Vector3 center = (min + max) * 0.5f;
        float focal = OverviewHeight * 0.5f / MathF.Tan(fov * 0.5f);
        float distance = 0;
        foreach (var p in course.Vertices)
        {
            Vector3 offset = p - center;
            float x = MathF.Abs(Vector3.Dot(offset, right)) / (OverviewWidth * 0.5f - margin);
            float y = MathF.Abs(Vector3.Dot(offset, up)) / (OverviewHeight * 0.5f - margin);
            distance = MathF.Max(distance, Vector3.Dot(offset, back) + MathF.Max(1f, focal * MathF.Max(x, y)));
        }
        var camera = new Camera3D();
        camera.LookAt(center + back * distance, center, up);
        camera.SetPerspective(fov, 0.5f, distance + (max - min).Length() + 1f);
        return camera;
    }

    /// <summary>追加仮想画面に路面を描き、内周でも隠れないように現在位置を2Dで重ねます。</summary>
    private void RenderOverview(Vector3 position)
    {
        var previous = Ton.Gra.CurrentTargetName;
        Ton.Gra.SetRenderTarget(OverviewTarget);
        try
        {
            Vector2 pixel;
            using (var pass = Ton.G3D.Begin(_overviewCamera, _overviewLighting))
            {
                DrawTrack(pass);
                if (!pass.TryProject(position, out pixel, out _)) return;
            }

            int x = (int)MathF.Round(pixel.X), y = (int)MathF.Round(pixel.Y);
            Ton.Gra.FillRect(x - 6, y - 6, 13, 13, Color.Black);
            Ton.Gra.FillRect(x - 4, y - 4, 9, 9, Color.Gold);
            Ton.Gra.FillRect(x - 1, y - 1, 3, 3, Color.White);
        }
        finally
        {
            Ton.Gra.SetRenderTarget(previous);
        }
    }

    /// <summary>診断路面と車体を3Dで描き、走行状態を2Dで重ねます。</summary>
    public void Draw()
    {
        var state = _motor.State;
        RenderOverview(state.Position);
        var world = Matrix.CreateRotationX(-_pitch * MaxPitch) *
            Matrix.CreateFromQuaternion(state.Orientation) * Matrix.CreateTranslation(state.Position);
        using (var pass = Ton.G3D.Begin(_camera, _raceLighting))
        {
            DrawTrack(pass);
            if (_track != null) DrawRaceProps(pass);
            pass.Draw(_body!, world);
            pass.Draw(_nose!, Matrix.CreateTranslation(0, 0.35f, -0.49f) * world);
            if (state.Contact is { } contact) pass.DrawLine(contact.Point, contact.Point + contact.Normal * 2, Color.LimeGreen);
        }

        const int inset = 16;
        int left = Ton.Gra.CurrentTargetWidth - OverviewWidth - inset;
        int top = Ton.Gra.CurrentTargetHeight - OverviewHeight - inset;
        Ton.Gra.FillRect(left - 2, top - 2, OverviewWidth + 4, OverviewHeight + 4, Color.LightSkyBlue);
        Ton.Gra.Draw(OverviewTarget, left, top);

        string route = _mode == 6 ? "ORBIT RING" : _mode == 4 ? "SKY CIRCUIT" : _mode == 5 ? "SKY PIPE" : _mode == 1 ? "外周（逆さまから開始）" : _mode == 2 ? "内周" : "平面（低グリップ区間）";
        Ton.Gra.FillRect(16, 16, 720, 122, new Color(12, 20, 34, 224));
        Ton.Gra.DrawText($"18 立体テストコース / {route}", 28, 22, Color.White, 0.68f);
        string surface = state.Contact is { } contactState
            ? contactState.MaterialId == "low-grip" ? "低グリップ区間" : "吸着中"
            : "空中";
        Ton.Gra.DrawText($"速度 {state.Velocity.Length() * 3.6f:F0} km/h   {surface}   離脱理由: {_lastRelease}", 28, 53, Color.LightSkyBlue, 0.54f);
        Ton.Gra.DrawText("Z／A：加速  X／B：ブレーキ  左右：旋回  上下：空中姿勢  Space／Y：ジャンプ", 28, 80, Color.White, 0.43f);
        Ton.Gra.DrawText("1～6／LB・RB：コース切替   R／X：やり直し   Backspace／Back：一覧", 28, 107, Color.LightGray, 0.49f);
        if (_track != null) DrawRaceHud();
    }

    /// <summary>シーンが所有する追加仮想画面とGPUメッシュを解放します。</summary>
    public void Terminate()
    {
        if (_overviewCreated)
        {
            Ton.Gra.ReleaseRenderTarget(OverviewTarget);
            _overviewCreated = false;
        }
        _roadLight?.Dispose();
        _roadDark?.Dispose();
        ReleaseRace();
        _body?.Dispose();
        _nose?.Dispose();
        _roadLight = _roadDark = _body = _nose = null;
    }
}
