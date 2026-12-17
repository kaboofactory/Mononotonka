#nullable enable
using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Mononotonka.Samples.ThreeD;

namespace Mononotonka;

/// <summary>空中の円柱を足がかりに、立方体の天井を目指す3Dアクション例。</summary>
internal sealed class SampleScene19 : IScene
{
    private static readonly Vector3 Back = Vector3.Normalize(new Vector3(1, 0, 1.6f));
    // 画面右と奥を床へ投影し、表示と操作で同じ向きを使う。
    private static readonly Vector3 Right = Vector3.Cross(Vector3.Up, Back);
    private static readonly Color Dark = new(10, 19, 36);
    private static readonly RenderSettings3D Lighting = new()
    {
        ClearColor = Dark, AmbientColor = new(133, 150, 179),
        LightDirection = Vector3.Normalize(new Vector3(-.5f, -.8f, .4f)),
        LightColor = new(115, 103, 85)
    };
    private readonly PlatformTower3D _tower = new();
    private readonly Camera3D _camera = new();
    private const float OutsideFieldOfViewDegrees = 49f, CameraNear = .1f, CameraFar = 80f;
    private bool _insideView, _viewToggleWasDown;
    private float _yaw, _pitch;
    private const float LookDeadZone = .15f;
    private const float YawSpeed = MathHelper.Pi, PitchSpeed = MathHelper.PiOver2;
    private Mesh3D[] _platforms = [];
    private Texture3D[] _frames = [];
    private const int BallsPerType = 10;
    private readonly Ball[] _balls = new Ball[BallsPerType * 2];
    private readonly Cylinder3D[] _ballPlatforms;
    private const float BallClearance = .0005f;
    private Texture3D _ballImage = null!;
    private Mesh3D _ballMesh = null!;

    /// <summary>描画方法にかかわらず、中心位置と半径を使って球を動かします。</summary>
    private struct Ball
    {
        public Vector3 Position, Velocity;
        public float Radius, FloorSpeedSquared;
        public Material3D Material;
    }
    private Vector3 _focus;
    private KeyboardState _previous;
    private double _accumulator;
    private double _animation;
    private float _stableY;
    private bool _jumpPending;
    private int _respawns;

    /// <summary>足場と同じ位置、半径、厚さで球の衝突判定を用意します。</summary>
    public SampleScene19()
    {
        _ballPlatforms = _tower.Platforms.Select(p => new Cylinder3D(p.Top, p.Radius, p.Thickness)).ToArray();
    }

    /// <summary>足場・天井・キャラクター画像を初期化する。</summary>
    public void Initialize()
    {
        _previous = Keyboard.GetState();
        _insideView = false;
        _yaw = _pitch = 0;
        _viewToggleWasDown = _previous.IsKeyDown(Keys.V) || GamePad.GetState(PlayerIndex.One).IsButtonDown(Buttons.Y);
        SetCameraPerspective();
        _platforms = new Mesh3D[_tower.Platforms.Count];
        for (int i = 0; i < _platforms.Length; i++)
        {
            var p = _tower.Platforms[i];
            var color = i == 0 ? new Color(84, 182, 181)
                : i == _platforms.Length - 1 ? new Color(205, 150, 50)
                : new Color(71, 143, 203);
            _platforms[i] = Ton.G3D.CreateCylinder(p.Radius, p.Thickness, color, PlatformTower3D.CylinderSegments);
        }
        _frames = new Texture3D[5];
        for (int i = 0; i < _frames.Length; i++) _frames[i] = MakeFrame(i);
        _ballImage = MakeBallImage();
        _ballMesh = MakeBallMesh();
        ResetBalls();
        UpdateCamera(0, true);
    }

    /// <summary>フレーム間で押下を保持し、固定刻みの移動に画面基準で渡す。</summary>
    public void Update(GameTime gameTime)
    {
        var keys = Keyboard.GetState();
        var elapsed = Math.Clamp(gameTime.ElapsedGameTime.TotalSeconds, 0, .1);
        bool viewDown = keys.IsKeyDown(Keys.V) || GamePad.GetState(PlayerIndex.One).IsButtonDown(Buttons.Y);
        ChangeCameraViewIfPressed(viewDown);
        bool restart = (keys.IsKeyDown(Keys.R) && _previous.IsKeyUp(Keys.R)) || Ton.Input.IsJustPressed("X");
        if (restart)
        {
            _tower.Reset();
            ResetBalls();
            _jumpPending = false;
            _accumulator = _animation = 0;
        }
        _jumpPending |= (keys.IsKeyDown(Keys.Space) && _previous.IsKeyUp(Keys.Space)) || Ton.Input.IsJustPressed("A");
        _previous = keys;
        Vector2 move = Ton.Input.GetVector();
        // 足元より低い視点では投影が反転するため、カメラの水平方向で操作を合わせます。
        Vector3 worldMove;
        if (!_insideView)
            worldMove = Right * move.X + Back * move.Y;
        else if (_camera.Position.Y <= _tower.Feet.Y || !_camera.TryGetGroundMove(move, _tower.Feet, out worldMove))
        {
            var back = Vector3.Normalize(new Vector3(-_camera.Forward.X, 0, -_camera.Forward.Z));
            worldMove = Vector3.Cross(Vector3.Up, back) * move.X + back * move.Y;
        }
        _accumulator += elapsed;
        _animation += elapsed;
        while (_accumulator >= PlatformTower3D.StepSeconds)
        {
            _tower.Step(new Vector2(worldMove.X, worldMove.Z), _jumpPending);
            StepBalls();
            _jumpPending = false;
            _accumulator -= PlatformTower3D.StepSeconds;
        }
        bool snap = restart || _respawns != _tower.RespawnCount;
        _respawns = _tower.RespawnCount;
        bool recenter = _insideView && Ton.Input.IsJustPressed("R3");
        if (restart || recenter) _yaw = _pitch = 0;
        else if (_insideView) RotateCamera(Ton.Input.GetRightStick(), (float)elapsed);
        UpdateCamera((float)elapsed, snap || recenter);
    }

    /// <summary>右スティックの傾きに応じて室内視点を回し、手を離した角度を保ちます。</summary>
    private void RotateCamera(Vector2 stick, float seconds)
    {
        float length = stick.Length();
        if (length <= LookDeadZone) return;
        stick *= (MathF.Min(1f, length) - LookDeadZone) / ((1f - LookDeadZone) * length);
        _yaw = MathHelper.WrapAngle(_yaw - stick.X * YawSpeed * seconds);
        _pitch = Math.Clamp(_pitch + stick.Y * PitchSpeed * seconds, -MathHelper.PiOver4, MathHelper.PiOver4);
    }

    /// <summary>押した瞬間だけ視点を切り替え、次の移動から新しい画面の向きを使う。</summary>
    private void ChangeCameraViewIfPressed(bool down)
    {
        bool pressed = down && !_viewToggleWasDown;
        _viewToggleWasDown = down;
        if (!pressed) return;
        _insideView = !_insideView;
        SetCameraPerspective();
        UpdateCamera(0, true);
    }

    /// <summary>中の視点では壁際でも足場を見渡せるよう、外の視点より画角を広げる。</summary>
    private void SetCameraPerspective() => _camera.SetPerspective(MathHelper.ToRadians(
        _insideView ? PlatformTowerCamera3D.InsideFieldOfViewDegrees : OutsideFieldOfViewDegrees), CameraNear, CameraFar);

    /// <summary>現在の視点に応じて追従位置を更新し、切替や復帰では補間をリセットする。</summary>
    private void UpdateCamera(float elapsed, bool snap)
    {
        Vector3 feet = _tower.Feet;
        if (_insideView)
        {
            var back = Vector3.Transform(Back, Matrix.CreateRotationY(_yaw));
            PlatformTowerCamera3D.UpdateInside(_camera, feet, back, elapsed, snap, _pitch);
            return;
        }
        if (snap || _tower.GroundIndex >= 0) _stableY = feet.Y;
        // ジャンプ中は高度の変化を弱く反映し、落下中に下を向かない。
        float targetY = MathF.Max(_stableY, feet.Y - .9f) + 1.9f;
        var target = new Vector3(feet.X * .45f, targetY, feet.Z * .45f);
        _focus = snap ? target : Vector3.Lerp(_focus, target, 1f - MathF.Exp(-7f * elapsed));
        _camera.LookAt(_focus + Back * 11.7f + Vector3.Up * 5.2f, _focus, Vector3.Up);
    }

    /// <summary>部屋の中に球を散らし、各球が跳ね返る速さを決めます。</summary>
    private void ResetBalls()
    {
        var random = Random.Shared;
        Color[] palette = [Color.Coral, Color.Gold, Color.Turquoise, Color.HotPink, Color.LawnGreen, Color.Orchid];
        foreach (ref var ball in _balls.AsSpan())
        {
            ball.Radius = .22f + random.NextSingle() * .19f;
            float span = PlatformTower3D.RoomSize - 2 * ball.Radius;
            float height;
            do
            {
                height = random.NextSingle() * span;
                ball.Position = new((random.NextSingle() - .5f) * span, height + ball.Radius,
                    (random.NextSingle() - .5f) * span);
            } while (FindPlatform(ball.Position, ball.Position, ball.Radius, out _, out _, out _));
            float angle = random.NextSingle() * MathHelper.TwoPi;
            float speed = 2f + random.NextSingle() * 4f;
            ball.Velocity = new(MathF.Cos(angle) * speed, (random.NextSingle() - .5f) * 30f,
                MathF.Sin(angle) * speed);
            // 縁で反射すると横方向にも勢いが移るため、床での速さは全方向を合わせて保存します。
            ball.FloorSpeedSquared = ball.Velocity.LengthSquared() + 2 * PlatformTower3D.Gravity * height;
            ball.Material = new Material3D { Tint = palette[random.Next(palette.Length)] };
        }
    }

    /// <summary>移動経路で最初に触れる足場を探します。同時にめり込んでいる場合は深い方を優先します。</summary>
    private bool FindPlatform(Vector3 from, Vector3 to, float radius, out float fraction, out Vector3 normal, out float depth)
    {
        fraction = float.PositiveInfinity;
        normal = Vector3.Zero;
        depth = 0;
        foreach (var platform in _ballPlatforms)
        {
            if (!platform.TrySweepSphere(from, to, radius, out float time, out var axis, out float overlap)) continue;
            if (time < fraction || (time == fraction && overlap > depth))
                (fraction, normal, depth) = (time, axis, overlap);
        }
        return float.IsFinite(fraction);
    }

    /// <summary>球を固定刻みで進め、足場と部屋の六面で反射させます。</summary>
    private void StepBalls()
    {
        const float dt = PlatformTower3D.StepSeconds;
        foreach (ref var ball in _balls.AsSpan())
        {
            ref var p = ref ball.Position;
            ref var v = ref ball.Velocity;
            v.Y -= PlatformTower3D.Gravity * dt * .5f;
            float remaining = dt;
            // 接触位置まで進み、反射後も残り時間を使って移動します。
            for (int i = 0; i < 4 && remaining > 0; i++)
            {
                var end = p + v * remaining;
                if (!FindPlatform(p, end, ball.Radius, out float fraction, out var normal, out float depth))
                {
                    p = end;
                    break;
                }
                p = Vector3.Lerp(p, end, fraction) + normal * (depth + BallClearance);
                if (Vector3.Dot(v, normal) < 0) v = Vector3.Reflect(v, normal);
                remaining *= 1 - fraction;
            }
            v.Y -= PlatformTower3D.Gravity * dt * .5f;
            float limit = PlatformTower3D.RoomSize * .5f - ball.Radius;
            if (MathF.Abs(p.X) > limit) { p.X = Math.Clamp(p.X, -limit, limit); v.X = -v.X; }
            if (MathF.Abs(p.Z) > limit) { p.Z = Math.Clamp(p.Z, -limit, limit); v.Z = -v.Z; }
            if (p.Y < ball.Radius)
            {
                p.Y = ball.Radius;
                v.Y = MathF.Abs(v.Y);
            }
            else if (p.Y > PlatformTower3D.RoomSize - ball.Radius)
            {
                p.Y = PlatformTower3D.RoomSize - ball.Radius;
                v.Y = -MathF.Abs(v.Y);
            }
            // 固定刻みの端数によって、着地を繰り返すたびに勢いが増減するのを防ぎます。
            float speedSquared = ball.FloorSpeedSquared - 2 * PlatformTower3D.Gravity * (p.Y - ball.Radius);
            if (speedSquared > 0 && v.LengthSquared() > 0) v *= MathF.Sqrt(speedSquared / v.LengthSquared());
        }
    }

    /// <summary>左上から光を受ける球を白黒で描き、描画時に色を付けられるようにします。</summary>
    private static Texture3D MakeBallImage()
    {
        const int size = 96;
        var pixels = new Color[size * size];
        var light = Vector3.Normalize(new Vector3(-.45f, -.6f, .7f));
        var highlight = Vector3.Normalize(light + Vector3.UnitZ);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var xy = new Vector2((2 * x + 1f) / size - 1, (2 * y + 1f) / size - 1);
            if (xy.LengthSquared() > 1) continue;
            var normal = new Vector3(xy, MathF.Sqrt(1 - xy.LengthSquared()));
            float diffuse = MathF.Max(0, Vector3.Dot(normal, light));
            float gloss = MathF.Pow(MathF.Max(0, Vector3.Dot(normal, highlight)), 85);
            float shade = MathF.Min(1, .28f + .55f * diffuse + .65f * gloss + .15f * (1 - normal.Z));
            pixels[y * size + x] = new Color(shade, shade, shade);
        }
        return Ton.G3D.CreateTexture(size, size, pixels);
    }

    /// <summary>正二十面体の各面に独立した法線を付け、光が面ごとに変わる球を作ります。</summary>
    private static Mesh3D MakeBallMesh()
    {
        float g = (1 + MathF.Sqrt(5)) / 2;
        Vector3[] corners = [new(-1,g,0), new(1,g,0), new(-1,-g,0), new(1,-g,0),
            new(0,-1,g), new(0,1,g), new(0,-1,-g), new(0,1,-g),
            new(g,0,-1), new(g,0,1), new(-g,0,-1), new(-g,0,1)];
        int[] faces = [0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11,
            1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
            3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9,
            4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1];
        var vertices = new VertexPositionNormalTexture[faces.Length];
        var indices = new int[faces.Length];
        for (int i = 0; i < faces.Length; i += 3)
        {
            var normal = Vector3.Normalize(corners[faces[i]] + corners[faces[i+1]] + corners[faces[i+2]]);
            for (int j = i; j < i + 3; j++)
            {
                vertices[j] = new(Vector3.Normalize(corners[faces[j]]), normal, Vector2.Zero);
                indices[j] = j;
            }
        }
        return Ton.G3D.CreateMesh(vertices, indices);
    }

    /// <summary>部屋、足場、球、キャラクターを描き、最後に操作説明を重ねます。</summary>
    public void Draw()
    {
        using (var pass = Ton.G3D.Begin(_camera, Lighting))
        {
            DrawRoom(pass);
            for (int i = 0; i < _platforms.Length; i++)
            {
                var p = _tower.Platforms[i];
                pass.Draw(_platforms[i], Matrix.CreateTranslation(p.Top - Vector3.Up * (p.Thickness * .5f)));
                Color rim = i == _tower.CheckpointIndex ? Color.Turquoise
                    : i == _platforms.Length - 1 ? Color.Gold : new Color(137, 196, 222);
                Ring(pass, p.Top + Vector3.Up * .015f, p.Radius, PlatformTower3D.CylinderSegments, rim);
            }
            for (int i = 0; i < _balls.Length; i++)
            {
                ref var ball = ref _balls[i];
                if (i < BallsPerType)
                    pass.DrawBillboard(_ballImage, ball.Position, new Vector2(2 * ball.Radius),
                        blend: BlendMode3D.Cutout, tint: ball.Material.Tint);
                else
                    pass.Draw(_ballMesh, Matrix.CreateScale(ball.Radius) *
                        Matrix.CreateRotationY((float)_animation + i) * Matrix.CreateTranslation(ball.Position), ball.Material);
            }
            if (_tower.TryMarker(out var marker))
                Ring(pass, marker + Vector3.Up * .035f, .22f, 16, Color.White);
            Vector3 v = _tower.Velocity;
            int frame = _tower.GroundIndex < 0 ? (v.Y >= 0 ? 3 : 4)
                : v.X * v.X + v.Z * v.Z < .16f ? 0 : 1 + (int)(_animation * 9) % 2;
            const float height = PlatformTower3D.CharacterHeight;
            pass.DrawBillboard(_frames[frame], _tower.Feet + Vector3.Up * (height * .5f),
                new Vector2(height * .72f, height), Vector3.Up, BlendMode3D.Cutout);
        }

        Ton.Gra.FillRect(16, 16, 594, 118, new Color(10, 19, 36, 224));
        Ton.Gra.DrawText(_tower.Cleared ? "CLEAR! 天井に届いた！" : "空中の足場を渡って、天井に頭をタッチ！",
            28, 22, _tower.Cleared ? Color.Gold : Color.White, .58f);
        Ton.Gra.DrawText("移動: 矢印／左スティック   ジャンプ: Space／A", 28, 52, Color.LightCyan, .48f);
        Ton.Gra.DrawText("最初から: R／X   一覧に戻る: Backspace／Back", 28, 77, Color.LightGray, .46f);
        Ton.Gra.DrawText(_insideView ? "箱の中   右スティック: 見回す   R3: 視点リセット   V／Y: 切替" : "視点: 外から   V／Yで切替",
            28, 101, Color.Gold, .46f);
    }

    /// <summary>カメラ側を切り欠き、奥の2壁の格子と床・天井の枠で立方体を示す。</summary>
    private void DrawRoom(RenderPass3D pass)
    {
        const float edge = PlatformTower3D.RoomSize;
        float half = edge * .5f;
        Color faint = new(39, 64, 88), trim = new(184, 140, 63);
        for (int i = 0; i <= 7; i++)
        {
            float y = edge * i / 7, t = y - half;
            pass.DrawLine(new(-half, y, -half), new(half, y, -half), faint);
            pass.DrawLine(new(-half, y, -half), new(-half, y, half), faint);
            pass.DrawLine(new(t, 0, -half), new(t, edge, -half), faint);
            pass.DrawLine(new(-half, 0, t), new(-half, edge, t), faint);
            if (_insideView)
            {
                // 箱の中からは手前側も格子で示す。足場やキャラクターは壁の色で隠さない。
                pass.DrawLine(new(-half, y, half), new(half, y, half), faint);
                pass.DrawLine(new(half, y, -half), new(half, y, half), faint);
                pass.DrawLine(new(t, 0, half), new(t, edge, half), faint);
                pass.DrawLine(new(half, 0, t), new(half, edge, t), faint);
            }
        }
        pass.DrawLine(new(-half, edge, -half), new(half, edge, -half), trim);
        pass.DrawLine(new(-half, edge, -half), new(-half, edge, half), trim);
        pass.DrawLine(new(half, edge, half), new(half, edge, -half), trim);
        pass.DrawLine(new(half, edge, half), new(-half, edge, half), trim);
        // 金色の天井格子なら、上から見下ろしても足場やキャラを覆い隠さない。
        if (_tower.Feet.Y >= edge - 5f || _tower.Cleared)
            for (int i = 1; i < 7; i++)
            {
                float t = edge * i / 7 - half;
                var grid = _tower.Cleared ? Color.Gold : trim;
                pass.DrawLine(new(t, edge, -half), new(t, edge, half), grid);
                pass.DrawLine(new(-half, edge, t), new(half, edge, t), grid);
            }
    }

    /// <summary>水平な輪郭を同じ分割数で描く。</summary>
    private static void Ring(RenderPass3D pass, Vector3 center, float radius, int sides, Color color)
    {
        var previous = center + Vector3.Right * radius;
        for (int i = 1; i <= sides; i++)
        {
            float a = i * MathHelper.TwoPi / sides;
            var next = center + new Vector3(MathF.Cos(a), 0f, MathF.Sin(a)) * radius;
            pass.DrawLine(previous, next, color);
            previous = next;
        }
    }

    /// <summary>靴底が画像下端に来る透過ピクセル絵を一枚作る。</summary>
    private static Texture3D MakeFrame(int frame)
    {
        const int width = 23, height = 32;
        var pixels = new Color[width * height];
        Color line = new(29, 34, 53), hair = new(68, 44, 68), skin = new(255, 201, 149);
        Color jacket = new(67, 197, 191), scarf = new(247, 106, 74), boot = new(84, 115, 163);
        void Rect(int x, int y, int w, int h, Color c)
        {
            for (int py = y; py < y + h; py++)
                for (int px = x; px < x + w; px++) pixels[py * width + px] = c;
        }

        int left = frame is 2 or 3 ? 24 : 26, right = frame is 1 or 3 ? 24 : 26;
        Rect(6,left,5,6,line); Rect(12,right,5,6,line);
        Rect(7,left+1,3,4,boot); Rect(13,right+1,3,4,boot);
        Rect(5,30,6,2,line); Rect(12,30,6,2,line);
        Rect(6,30,4,1,boot); Rect(13,30,4,1,boot);
        Rect(5,15,13,12,line); Rect(6,16,11,9,jacket); Rect(8,23,7,2,new(42, 129, 150));
        int arm = frame == 3 ? 13 : frame == 4 ? 17 : 18;
        Rect(3,arm,4,6,line); Rect(16,arm,4,6,line);
        Rect(4,arm+1,2,4,skin); Rect(17,arm+1,2,4,skin);
        Rect(6,14,11,3,scarf); Rect(frame == 2 ? 2 : 3,16,5,2,scarf);
        Rect(5,4,13,11,line); Rect(6,5,11,9,hair);
        Rect(7,8,9,5,skin); Rect(8,10,1,2,line); Rect(14,10,1,2,line);
        Rect(9,0,6,6,line); Rect(10,1,4,4,scarf);
        return Ton.G3D.CreateTexture(width, height, pixels);
    }

    /// <summary>このシーンが作った描画資源を解放する。</summary>
    public void Terminate()
    {
        foreach (var mesh in _platforms) mesh?.Dispose();
        foreach (var frame in _frames) frame?.Dispose();
        _ballImage?.Dispose();
        _ballMesh?.Dispose();
        _platforms = [];
        _frames = [];
    }
}
