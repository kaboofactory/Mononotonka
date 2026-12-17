using System;
using System.Reflection;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Graphics;
using System.Collections.Generic;
using Mononotonka;
using Mononotonka.Samples.ThreeD;

/// <summary>描画を省き、立体テストコースの実際の入力と物理更新を検証します。</summary>
internal static class DriveChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type Scene = typeof(GameMain).Assembly.GetType("Mononotonka.SampleScene18", true)!;
    private static readonly MethodInfo Update = Scene.GetMethod("UpdateDrive", Instance)!;

    /// <summary>検証条件が成立しない場合に原因を報告します。</summary>
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    /// <summary>実際の入力取得処理にキーボードとパッドの状態を渡します。</summary>
    internal static void Input()
    {
        Ton.Input.Initialize();
        var key = typeof(TonInput).GetField("_currentKeyboard", Instance)!;
        var pad = typeof(TonInput).GetField("_currentGamePad", Instance)!;
        var read = Scene.GetMethod("ReadControls", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldKey = key.GetValue(Ton.Input);
        var oldPad = pad.GetValue(Ton.Input);
        try
        {
            foreach (float sign in new[] { -1f, 1f })
            {
                pad.SetValue(Ton.Input, default(GamePadState));
                key.SetValue(Ton.Input, new KeyboardState(sign > 0 ? Keys.Right : Keys.Left));
                Check(((Vector2)read.Invoke(null, null)!).X == sign, "Keyboard steering");
                key.SetValue(Ton.Input, default(KeyboardState));
                pad.SetValue(Ton.Input, new GamePadState(new Vector2(sign * 0.5f, sign * 0.5f), Vector2.Zero, 0, 0, Buttons.None));
                var analog = (Vector2)read.Invoke(null, null)! * sign;
                Check(analog.X is > 0 and < 1 && analog.Y is > 0 and < 1, $"Analog response {analog}");
            }
            pad.SetValue(Ton.Input, default(GamePadState));
            Check((Vector2)read.Invoke(null, null)! == Vector2.Zero, "Disconnected pad is not neutral");
        }
        finally
        {
            key.SetValue(Ton.Input, oldKey);
            pad.SetValue(Ton.Input, oldPad);
        }
    }

    /// <summary>GPUを使わずに実コースの開始状態を用意します。</summary>
    private static (object Scene, HoverMotor3D Motor) Start(int mode)
    {
        var scene = Activator.CreateInstance(Scene, true)!;
        Scene.GetMethod("SelectRoute", Instance)!.Invoke(scene, [mode, false]);
        return (scene, (HoverMotor3D)Scene.GetField("_motor", Instance)!.GetValue(scene)!);
    }

    /// <summary>全コースの頂点と開始位置のマーカーが小画面に収まり、走行しても俯瞰視点が変わらないことを調べます。</summary>
    internal static void Overview()
    {
        const BindingFlags constant = BindingFlags.Static | BindingFlags.NonPublic;
        int width = (int)Scene.GetField("OverviewWidth", constant)!.GetRawConstantValue()!;
        int height = (int)Scene.GetField("OverviewHeight", constant)!.GetRawConstantValue()!;
        float aspect = width / (float)height;
        var field = Scene.GetField("_overviewCamera", Instance)!;
        for (int mode = 1; mode <= 6; mode++)
        {
            var (scene, motor) = Start(mode);
            var camera = (Camera3D)field.GetValue(scene)!;
            var world = (CollisionWorld3D)Scene.GetField("_world", Instance)!.GetValue(scene)!;
            var course = (Course3D)typeof(CollisionWorld3D).GetProperty("Course", Instance)!.GetValue(world)!;
            Matrix transform = camera.View * camera.GetProjection(aspect);
            Vector2 size = new(width, height);
            Vector2 min = size, max = Vector2.Zero;

            // RenderPass3D.TryProject と同じクリップ座標系で、GPUなしに画面端の余白まで検査。
            Vector2 Project(Vector3 point)
            {
                var p = Vector4.Transform(new Vector4(point, 1), transform);
                if (!(p.W > 0 && p.Z > 0 && p.Z < p.W))
                    throw new InvalidOperationException($"Route {mode}: depth clipped at {point}");
                return new Vector2((1 + p.X / p.W) * width / 2, (1 - p.Y / p.W) * height / 2);
            }

            foreach (var vertex in course.Vertices)
            {
                Vector2 pixel = Project(vertex);
                if (!(pixel.X >= 7 && pixel.Y >= 7 && pixel.X <= width - 7 && pixel.Y <= height - 7))
                    throw new InvalidOperationException($"Route {mode}: {vertex} clipped at {pixel} of {size}");
                min = Vector2.Min(min, pixel);
                max = Vector2.Max(max, pixel);
            }
            Vector2 fill = (max - min) / size;
            Check(MathF.Min(fill.X, fill.Y) > 0.25f && MathF.Max(fill.X, fill.Y) > 0.65f,
                $"Route {mode}: overview too small or edge-on, fill {fill}");
            Vector2 start = Project(motor.State.Position);
            Check(start.X >= 7 && start.Y >= 7 && start.X <= width - 7 && start.Y <= height - 7,
                $"Route {mode}: start marker clipped at {start}");
            for (int i = 0; i < 120; i++) Update.Invoke(scene, [1f / 120f, Vector2.UnitY]);
            var after = (Camera3D)field.GetValue(scene)!;
            Check(after.View * after.GetProjection(aspect) == transform, $"Route {mode}: overview moved");
            Check(Vector2.Distance(start, Project(motor.State.Position)) > 1, $"Route {mode}: stationary marker");
            Console.WriteLine($"    Route {mode}: {course.Vertices.Count} vertices inside {size}, bounds {min} to {max}");
        }
    }

    /// <summary>逆さまの外壁と内壁で機体の右方向を基準に旋回を検証します。</summary>
    internal static void Steering()
    {
        for (int mode = 1; mode <= 2; mode++)
        {
            foreach (float sign in new[] { -1f, 1f })
            {
                var (scene, motor) = Start(mode);
                var right = Vector3.Transform(Vector3.Right, motor.State.Orientation);
                Update.Invoke(scene, [0.1f, new Vector2(sign, 1)]);
                var forward = Vector3.Transform(Vector3.Forward, motor.State.Orientation);
                Check(Vector3.Dot(right, forward) * sign > 0.05f, $"Steering reversed on route {mode}");
                var step = (HoverStep3D)Scene.GetField("_step", Instance)!.GetValue(scene)!;
                Check(step.AvailableAdhesion > 80, $"Insufficient adhesion {step.AvailableAdhesion} on route {mode}");
            }
        }
    }

    /// <summary>高速ジャンプでは即復帰せず、実際に落下したときだけ開始状態へ戻ることを確認します。</summary>
    internal static void Recovery()
    {
        for (int mode = 1; mode <= 3; mode++)
        {
            var (scene, motor) = Start(mode);
            var start = motor.State;
            var forward = Vector3.Transform(Vector3.Forward, start.Orientation);
            motor.Reset(start.Position, start.Orientation, forward * 75, start.Contact!.Value.FaceId);
            Scene.GetField("_jumpPending", Instance)!.SetValue(scene, true);
            bool landed = false;
            for (int tick = 1; tick <= 150; tick++)
            {
                Update.Invoke(scene, [1f / 120f, Vector2.Zero]);
                Check(motor.State.Tick == tick, $"Jump reset on route {mode} at tick {tick}");
                if (tick == 1) Check(!motor.State.Contact.HasValue, $"Jump ignored on route {mode}");
                landed |= motor.State.Contact.HasValue;
            }
            if (mode != 3) Check(landed, $"Pipe jump failed to land on route {mode}");
            motor.Reset(start.Position + Vector3.Down * 500f, start.Orientation, Vector3.Down);
            for (int i = 0; i < 60 && motor.State.Position != start.Position; i++)
                Update.Invoke(scene, [0.1f, Vector2.Zero]);
            var end = motor.State;
            Check(end.Position == start.Position && end.Velocity == Vector3.Zero && end.Orientation == start.Orientation &&
                end.Contact?.FaceId == start.Contact?.FaceId, $"Recovery failed on route {mode}");
        }
    }

    /// <summary>パイプは全開で二周し、平面では丘でも接地を維持します。</summary>
    internal static void Traverse()
    {
        for (int mode = 1; mode <= 3; mode++)
        {
            var (scene, motor) = Start(mode);
            var world = (CollisionWorld3D)Scene.GetField("_world", Instance)!.GetValue(scene)!;
            var course = (Course3D)typeof(CollisionWorld3D).GetProperty("Course", Instance)!.GetValue(world)!;
            int faces = course.Faces.Count;
            var stepField = Scene.GetField("_step", Instance)!;
            var clearance = mode <= 2 ? new HullClearance(scene) : null;
            int laps = 0, previous = motor.State.Contact!.Value.FaceId;
            for (int tick = 1; tick <= (mode == 3 ? 300 : 5200); tick++)
            {
                var old = motor.State;
                Update.Invoke(scene, [1f / 120f, Vector2.UnitY]);
                var state = motor.State;
                if (tick % 8 == 0 && state.Contact.HasValue) clearance?.Sample(state.Position, state.Orientation);
                var step = (HoverStep3D)stepField.GetValue(scene)!;
                Check(state.Tick == tick, $"Route {mode} reset at tick {tick}");
                if (mode == 3)
                {
                    Check(state.Contact.HasValue, $"Unified attraction lost flat hill support: {step.Release}");
                    continue;
                }
                Check(state.Contact.HasValue, $"Route {mode} lost contact at tick {tick}: {step.Release}, position {state.Position}");
                int face = state.Contact!.Value.FaceId;
                if (previous > faces * 0.9f && face < faces * 0.1f)
                {
                    // 高速時は1ステップで1 mを超えるため、速度から求めた移動量と比較します。
                    float expectedDistance = old.Velocity.Length() / 120f;
                    Check(MathF.Abs(Vector3.Distance(old.Position, state.Position) - expectedDistance) < .05f &&
                        Vector3.Dot(old.Velocity, state.Velocity) > 0, $"Route {mode} seam discontinuity: distance={Vector3.Distance(old.Position,state.Position)}, speed={old.Velocity.Length()}, release={step.Release}");
                    if (++laps == 2) break;
                }
                previous = face;
            }
            clearance?.Verify($"Diagnostic {mode}");
            Check(mode == 3 || laps == 2, $"Route {mode}: laps={laps}");
            if (mode == 3)
            {
                // 丘の検証とは別に、最終区間から先頭区間まで低速で走行します。
                int last = faces - 2;
                var triangle = course.Faces[last];
                var indices = triangle.Indices;
                var point = (course.Vertices[indices[0]] + course.Vertices[indices[1]] + course.Vertices[indices[2]]) / 3;
                var frame = Matrix.CreateWorld(Vector3.Zero, Vector3.Forward, triangle.Normal);
                motor.Reset(point + triangle.Normal, Quaternion.CreateFromRotationMatrix(frame), frame.Forward * 10, last);
                for (int i = 1; i <= 60; i++)
                {
                    Update.Invoke(scene, [1f / 120f, Vector2.Zero]);
                    Check(motor.State.Tick == i && motor.State.Contact.HasValue, "Low-grip seam lost contact");
                }
                Check(motor.State.Contact!.Value.FaceId < 8, "Low-grip seam did not wrap");
            }
        }
    }

    /// <summary>全開で丘を越え、通常は接地を保ち、手動ジャンプではカーブ手前の路面に着地します。</summary>
    internal static void FlatHillLanding()
    {
        foreach (bool manual in new[] { false, true })
        {
            var (scene, motor) = Start(3);
            var stepField = Scene.GetField("_step", Instance)!;
            bool jumpSent = false;
            int takeoff = 0;
            for (int tick = 1; tick <= 650; tick++)
            {
                var before = motor.State;
                if (manual && !jumpSent && before.Position.Z < -44f && before.Contact.HasValue)
                {
                    Scene.GetField("_jumpPending", Instance)!.SetValue(scene, true);
                    jumpSent = true;
                }
                Update.Invoke(scene, [1f / 120f, Vector2.UnitY]);
                var state = motor.State;
                Check(state.Tick == tick, "Unexpected course-out after the first hill");
                Check(state.Position.Z > -182f, "The car must land with road left before the curve");
                var step = (HoverStep3D)stepField.GetValue(scene)!;
                if (!manual)
                {
                    Check(state.Contact.HasValue, $"Flat hill unexpectedly detached: {step.Release}");
                    if (state.Position.Z < -110f) break;
                    Check(tick < 650, "Did not cross hill");
                    continue;
                }
                if (takeoff == 0 && !state.Contact.HasValue)
                {
                    takeoff = tick;
                    Check(step.Release == HoverRelease3D.Jump,
                        $"Unexpected hill departure: {step.Release}");
                }
                if (takeoff != 0 && state.Contact.HasValue)
                {
                    Check(tick - takeoff >= 30, "The car must actually stay airborne long enough to see the jump");
                    break;
                }
                Check(tick < 650, "No landing after the first hill");
            }
        }
    }

    /// <summary>サンプルの平面カーブを走り、車体だけでなく進行方向も操舵に追従することを確認します。</summary>
    internal static void FlatCurve()
    {
        var (scene, motor) = Start(3);
        var world = (CollisionWorld3D)Scene.GetField("_world", Instance)!.GetValue(scene)!;
        var course = (Course3D)typeof(CollisionWorld3D).GetProperty("Course", Instance)!.GetValue(world)!;
        Vector3 entry = course.Segments["track"].Center[64];
        Check(world.TryRaycast(entry + Vector3.Up * 2, Vector3.Down, 4, CollisionMask3D.Road, out var hit),
            "Flat curve entry has no road");
        motor.Reset(entry + Vector3.Up, Quaternion.Identity, Vector3.Forward * 60f, hit.Surface.FaceId);
        for (int tick = 1; tick <= 150; tick++)
        {
            Update.Invoke(scene, [1f / 120f, new Vector2(0.62f, 0)]);
            Check(motor.State.Tick == tick && motor.State.Contact.HasValue, $"Lost the flat curve at tick {tick}");
        }
        var direction = Vector3.Normalize(motor.State.Velocity);
        Check(direction.X > 0.75f && motor.State.Position.X > 25f,
            $"Steering failed to change the direction of travel: {direction}, {motor.State.Position}");
        Check(course.Materials["low-grip"].LateralGrip < course.Materials["road"].LateralGrip,
            "The straight test strip must still have lower grip than the bends");
    }

    /// <summary>方向入力からキーボードだけを除外できることを確認します。</summary>
    internal static void InputKeyboardExclusion()
    {
        Ton.Input.Initialize();
        var input = Ton.Input;
        var key = typeof(TonInput).GetField("_currentKeyboard", Instance)!;
        var pad = typeof(TonInput).GetField("_currentGamePad", Instance)!;
        var consumed = typeof(TonInput).GetField("_isInputConsumed", Instance)!;
        var oldKey = key.GetValue(input);
        var oldPad = pad.GetValue(input);
        var oldConsumed = consumed.GetValue(input);
        try
        {
            consumed.SetValue(input, false);
            key.SetValue(input, new KeyboardState(Keys.Left, Keys.Down));
            pad.SetValue(input, default(GamePadState));
            Check(input.GetVector(false) == Vector2.Zero, "Disconnected pad must ignore held keys");
            Check(input.GetVector(true) == input.GetVector() && input.GetVector(true).X < 0 && input.GetVector(true).Y > 0,
                "Keyboard opt-in must preserve digital directions");
            foreach (float sign in new[] { -1f, 1f })
            {
                var stick = new Vector2(0.25f, 0.5f) * sign;
                pad.SetValue(input, new GamePadState(stick, Vector2.Zero, 0, 0, Buttons.None));
                var analog = input.GetVector(false) * sign;
                Check(analog.X > 0 && analog.Y < 0 && analog.Length() < 1 && input.GetLeftStick() == stick,
                    $"Wrong screen-space analog response: {analog}");
                pad.SetValue(input, new GamePadState(stick, Vector2.Zero, 0, 0,
                    sign > 0 ? Buttons.DPadUp | Buttons.DPadRight : Buttons.DPadDown | Buttons.DPadLeft));
                var combined = input.GetVector(false) * sign;
                Check(combined.X > 0 && combined.Y < 0 && MathF.Abs(combined.Length() - 1f) < 1e-5f,
                    $"Wrong combined controller direction: {combined}");
                Check(input.GetVector(true) == input.GetVector(), "Legacy and explicit keyboard opt-in disagree");
            }
            input.ConsumeInput();
            Check(input.GetVector(false) == Vector2.Zero && input.GetVector(true) == Vector2.Zero &&
                  input.GetLeftStick() == Vector2.Zero, "Consumed inputs must be neutral");
        }
        finally
        {
            key.SetValue(input, oldKey);
            pad.SetValue(input, oldPad);
            consumed.SetValue(input, oldConsumed);
        }
    }

    /// <summary>方向入力の各入力元を個別に切り替え、既定値と互換呼び出しを確認します。</summary>
    internal static void InputSources()
    {
        Ton.Input.Initialize();
        var input = Ton.Input;
        var key = typeof(TonInput).GetField("_currentKeyboard", Instance)!;
        var pad = typeof(TonInput).GetField("_currentGamePad", Instance)!;
        var consumed = typeof(TonInput).GetField("_isInputConsumed", Instance)!;
        var oldKey = key.GetValue(input);
        var oldPad = pad.GetValue(input);
        var oldConsumed = consumed.GetValue(input);
        try
        {
            consumed.SetValue(input, false);
            key.SetValue(input, new KeyboardState(Keys.Left));
            var stick = new Vector2(0.25f, 0.5f);
            pad.SetValue(input, new GamePadState(stick, Vector2.Zero, 0, 0, Buttons.DPadDown));
            for (int bits = 0; bits < 8; bits++)
            {
                bool arrows = (bits & 1) != 0, dpad = (bits & 2) != 0, left = (bits & 4) != 0;
                var expected = new Vector2(arrows ? -1 : 0, dpad ? 1 : 0);
                if (left) expected += new Vector2(stick.X, -stick.Y);
                if (expected.LengthSquared() > 1) expected.Normalize();
                var actual = input.GetVector(useArrowKeys: arrows, useDPad: dpad, useLeftStick: left);
                Check(Vector2.DistanceSquared(actual, expected) < 1e-10f, $"Input sources {bits}: {actual}, expected {expected}");
            }
            Check(input.GetVector() == input.GetVector(true, true, true) &&
                  input.GetVector(includeKeyboard: true) == input.GetVector() &&
                  input.GetVector(includeKeyboard: false) == input.GetVector(useArrowKeys: false) &&
                  input.GetVector(false) == input.GetVector(useArrowKeys: false), "Input source defaults or legacy options changed");
            Check(input.GetVector(useDPad: false) == input.GetVector(true, false, true) &&
                  input.GetVector(useLeftStick: false) == input.GetVector(true, true, false), "Wrong source option defaults");
            pad.SetValue(input, new GamePadState(new Vector2(0.75f, 0), Vector2.Zero, 0, 0, Buttons.DPadLeft));
            Check(input.GetVector() == new Vector2(-0.25f, 0), "Duplicate digital direction must count once");
            pad.SetValue(input, new GamePadState(stick, Vector2.Zero, 0, 0, Buttons.DPadRight));
            Check(input.GetVector() == new Vector2(stick.X, -stick.Y), "Opposing digital directions must cancel without canceling the stick");
            Check(input.GetLeftStick() == stick, "Raw stick must retain MonoGame axes");
            pad.SetValue(input, default(GamePadState));
            Check(input.GetVector() == -Vector2.UnitX && input.GetVector(useArrowKeys: false) == Vector2.Zero,
                "Disconnected controller must not interfere with keyboard");
            input.ConsumeInput();
            Check(input.GetVector() == Vector2.Zero && input.GetVector(true, false, true) == Vector2.Zero,
                "Consumed direction input must be neutral");
        }
        finally
        {
            key.SetValue(input, oldKey);
            pad.SetValue(input, oldPad);
            consumed.SetValue(input, oldConsumed);
        }
    }

    /// <summary>右スティックの生の軸と、左スティックや方向入力との独立を確認します。</summary>
    internal static void RightStick()
    {
        Ton.Input.Initialize();
        var input = Ton.Input;
        var key = typeof(TonInput).GetField("_currentKeyboard", Instance)!;
        var pad = typeof(TonInput).GetField("_currentGamePad", Instance)!;
        var consumed = typeof(TonInput).GetField("_isInputConsumed", Instance)!;
        var oldKey = key.GetValue(input);
        var oldPad = pad.GetValue(input);
        var oldConsumed = consumed.GetValue(input);
        try
        {
            key.SetValue(input, default(KeyboardState));
            consumed.SetValue(input, false);
            var left = new Vector2(0.25f, -0.5f);
            var right = new Vector2(-0.5f, 0.25f);
            pad.SetValue(input, new GamePadState(left, right, 0, 0, Buttons.None));
            Check(input.GetRightStick() == right && input.GetLeftStick() == left, "Stick axes or player side changed");
            Check(input.GetVector() == new Vector2(left.X, -left.Y), "Right stick leaked into directional input");
            input.ConsumeInput();
            Check(input.GetRightStick() == Vector2.Zero, "Consumed right stick must be neutral");
            consumed.SetValue(input, false);
            pad.SetValue(input, default(GamePadState));
            Check(input.GetRightStick() == Vector2.Zero, "Disconnected right stick must be neutral");
        }
        finally
        {
            key.SetValue(input, oldKey);
            pad.SetValue(input, oldPad);
            consumed.SetValue(input, oldConsumed);
        }
    }

    /// <summary>実描画の車体を固定刻みの走行姿勢に置き、路面側への余裕を比較します。</summary>
    private sealed class HullClearance
    {
        private readonly CollisionWorld3D _world;
        private readonly List<Vector3> _samples = new();
        private static readonly Vector3[] OldBody = BoxBottom(0.675f, -0.22f, 1.125f, 0);
        private static readonly Vector3[] OldNose = BoxBottom(0.375f, -.01f, .4f, -1.11f);
        private float _old = float.PositiveInfinity, _new = float.PositiveInfinity;
        private int _observations;

        private static Vector3[] BoxBottom(float halfWidth, float bottom, float halfLength, float z)
        {
            var points = new List<Vector3>();
            for (int ix = -2; ix <= 2; ix++)
            for (int iz = -4; iz <= 4; iz++)
                points.Add(new(halfWidth * ix / 2, bottom, z + halfLength * iz / 4));
            return points.ToArray();
        }

        internal HullClearance(object scene)
        {
            _world = (CollisionWorld3D)Scene.GetField("_world", Instance)!.GetValue(scene)!;
            _samples.AddRange(BoxBottom(.27f, .27f, .335f, -.49f));
            var build = Scene.GetMethod("BuildCarHull", BindingFlags.NonPublic | BindingFlags.Static)!;
            var (vertices, indices) = ((VertexPositionNormalTexture[], int[]))build.Invoke(null, null)!;
            Check(indices.Length >= 18 && indices.Length % 3 == 0, "Invalid car hull topology");
            foreach (int index in indices)
                Check(index >= 0 && index < vertices.Length, "Car hull index outside vertex array");
            foreach (var v in vertices)
                Check(MathF.Abs(v.Normal.LengthSquared() - 1) < 1e-4f, "Car hull normal not unit length");
            for (int i = 0; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i+1]];
                var c = vertices[indices[i+2]];
                var cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                Check(cross.LengthSquared() > 1e-8f, "Degenerate car hull triangle");
                var normal = Vector3.Normalize(cross);
                Check(Vector3.Dot(a.Normal, normal) > .999f && Vector3.Dot(b.Normal, normal) > .999f &&
                    Vector3.Dot(c.Normal, normal) > .999f, "Vertex normals disagree with triangle winding");
                for (int u = 0; u <= 4; u++)
                for (int v = 0; v <= 4 - u; v++)
                    _samples.Add(a.Position + (b.Position - a.Position) * (u / 4f) + (c.Position - a.Position) * (v / 4f));
            }
        }

        internal void Sample(Vector3 position, Quaternion orientation)
        {
            var up = Vector3.Transform(Vector3.Up, orientation);
            float Measure(IEnumerable<Vector3> samples)
            {
                float min = float.PositiveInfinity;
                foreach (var local in samples)
                {
                    var point = position + Vector3.Transform(local, orientation);
                    if (_world.TryRaycast(point + 3 * up, -up, 6, CollisionMask3D.Road, out var hit))
                        min = MathF.Min(min, hit.Distance - 3f);
                }
                return min;
            }
            _old = MathF.Min(_old, MathF.Min(Measure(OldBody), Measure(OldNose)));
            _new = MathF.Min(_new, Measure(_samples));
            _observations++;
        }

        internal void Verify(string name)
        {
            Console.WriteLine($"{name} visual hull: original min {_old:F3}m, wedge min {_new:F3}m ({_observations} poses).");
            Check(_observations > 100 && float.IsFinite(_old) && float.IsFinite(_new), "No visual clearance samples");
            Check(_new > .03f && _new > _old + .08f, $"Insufficient visual clearance: {_new:F3}m vs {_old:F3}m");
        }
    }
    /// <summary>入力だけで生成路面を一周する。車体やゲート判定の内部状態は書き換えない。</summary>
    internal static void GeneratedLap()
    {
        var (scene, motor) = Start(4);
        var clearance = new HullClearance(scene);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var laps = Scene.GetField("_laps", Instance)!;
        var boost = Scene.GetField("_boost", Instance)!;
        var checkpoints = Scene.GetField("_checkpoint", Instance)!;
        var stepField = Scene.GetField("_step", Instance)!;
        int highest = 0, rampJumps = 0;
        bool inRampFlight = false;
        bool accelerated = false;
        float distance = 0;
        Check(track.Length > 1500, "Expected a longer circuit");
        bool inverted = false, upright = false;
        int lastBank = 0, reversals = 0;
        for (int tick = 1; tick <= 15000; tick++)
        {
            var s = motor.State;
            if (tick % 4 == 0 && s.Contact.HasValue) clearance.Sample(s.Position, s.Orientation);
            if (s.Contact is { } c && track.TryLocate(c.FaceId, c.Point, out var ground))
                distance = ground.Distance;
            var up = Vector3.Transform(Vector3.Up, s.Orientation);
            if (s.Contact.HasValue && up.Y < -0.96f) inverted = true;
            if (inverted && s.Contact.HasValue && up.Y > 0.96f) upright = true;
            if (upright && s.Contact.HasValue)
            {
                var bank = Vector3.Transform(Vector3.Right, s.Orientation).Y;
                if (MathF.Abs(bank) > 0.40f)
                {
                    int sign = Math.Sign(bank);
                    if (lastBank != 0 && lastBank != sign) reversals++;
                    lastBank = sign;
                }
            }
            var target = track.Sample(distance + 13).Position;
            var right = Vector3.Transform(Vector3.Right, s.Orientation);
            float turn = Math.Clamp(Vector3.Dot(right, target - s.Position) * 0.35f, -1, 1);
            turn = Math.Clamp(turn + 0.025f * MathF.Sin(tick * 0.03f), -1f, 1f);
            float throttle = 1;
            Update.Invoke(scene, [1f / 120f, new Vector2(inRampFlight ? 0 : turn, throttle)]);
            var step = (HoverStep3D)stepField.GetValue(scene)!;
            if (step.Release == HoverRelease3D.Jump)
            {
                Check(distance is >= 102 and <= 106, $"Uncommanded jump at d={distance:F2}m");
                rampJumps++;
                inRampFlight = true;
            }
            Check(motor.State.Contact.HasValue || inRampFlight, $"Road detached at d={distance:F2}m");
            if (motor.State.Contact.HasValue) inRampFlight = false;
            accelerated |= (float)boost.GetValue(scene)! > 0;
            highest = Math.Max(highest, (int)checkpoints.GetValue(scene)!);
            Check(motor.State.Tick == tick, $"Road reset at tick {tick}, d={distance}, p={s.Position}");
            if ((int)laps.GetValue(scene)! == 1)
            {
                Check(inverted && upright && reversals >= 2, $"Inversion {inverted}, upright {upright}, bank reversals {reversals}");
                Check(accelerated && highest == 2, "Missed boost or checkpoint during lap");
                Check(rampJumps == 1 && !inRampFlight, $"Expected one ramp hop, got {rampJumps}");
                clearance.Verify("Road");
                Console.WriteLine($"Generated road complete in {tick} ticks, distance {track.Length:F2}m, bank reversals {reversals}.");
                return;
            }
        }
        throw new InvalidOperationException($"No lap, checkpoint={highest}, d={distance}, p={motor.State.Position}");
    }

    /// <summary>うねり・反転区間の異なる断面から全開で切り込み、車体位置と接地を観測します。</summary>
    internal static void BankedRoadSteering()
    {
        var (scene, motor) = Start(4);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
        var stepField = Scene.GetField("_step", Instance)!;
        var clearance = new HullClearance(scene);
        var standard = new HoverSettings3D();
        foreach (int mode in new[] { 1, 2, 3, 5 })
        {
            var (other, _) = Start(mode);
            var otherSettings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(other)!;
            Check(otherSettings.RideHeight == standard.RideHeight &&
                otherSettings.ReleaseHeight == otherSettings.RideHeight + 1f, $"Mode {mode} hover height changed");
        }
        Check(settings.Radius == standard.Radius && settings.RideHeight > standard.RideHeight,
            "Generated road should increase hover height without changing the centered collision sphere");
        int roadHits = 0, walls = 0, releases = 0;
        float maxSurfaceKick = 0;
        foreach (float distance in new[] { 470f, 700f, 1440f, 1540f, 1640f, 1840f })
        foreach (float direction in new[] { -1f, 1f })
        {
            Check(track.TrySampleRoadSurface(distance, .5f, settings.RideHeight, out var pose), "No road test pose");
            var orientation = Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, pose.Forward, pose.Up));
            motor.Reset(pose.Position, orientation, pose.Forward * 72, pose.FaceId);
            for (int tick = 1; tick <= 150; tick++)
            {
                var before = motor.State;
                Update.Invoke(scene, [1f / 120f, new Vector2(direction * MathF.Sin(tick * .028f), 1)]);
                var state = motor.State;
                var step = (HoverStep3D)stepField.GetValue(scene)!;
                Check(state.Tick == tick, $"Unexpected reset at d={distance}, tick={tick}");
                Check(Vector3.Distance(before.Position, state.Position) < 2f,
                    $"Motion discontinuity at d={distance}, tick={tick}, {before.Position} → {state.Position}");
                if (step.FirstWallFaceId.HasValue) walls++;
                else if (step.FirstImpactSeconds.HasValue)
                {
                    roadHits++;
                    var up = before.Contact?.Normal ?? pose.Up;
                    maxSurfaceKick = Math.Max(maxSurfaceKick, Vector3.Dot(state.Velocity - before.Velocity, up));
                }
                if (step.Release != HoverRelease3D.None) releases++;
                if (tick % 8 == 0 && state.Contact.HasValue) clearance.Sample(state.Position, state.Orientation);
            }
        }
        clearance.Verify("Banked steering");
        Check(roadHits < 35, $"Unexpectedly frequent road impacts when steering: {roadHits}");
        Console.WriteLine($"Banked steering: road impacts {roadHits}, wall impacts {walls}, releases {releases}, peak road normal delta {maxSurfaceKick:F2}m/s.");
    }
    /// <summary>速度に応じた先読み操舵で一周し、操作していないのに生じる離陸を数えます。</summary>
    internal static void VariableLeadLap()
    {
        var (scene, motor) = Start(4);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var stepField = Scene.GetField("_step", Instance)!;
        var laps = Scene.GetField("_laps", Instance)!;
        float d = 0;
        int releaseCount = 0, rampJumps = 0;
        bool inRampFlight = false;
        for (int tick = 1; tick <= 8000; tick++)
        {
            var s = motor.State;
            if (s.Contact is { } contact && track.TryLocate(contact.FaceId, contact.Point, out var location))
                d = location.Distance;
            var forward = track.Sample(d + Math.Clamp(s.Velocity.Length() * .2f, 8f, 22f)).Position;
            var right = Vector3.Transform(Vector3.Right, s.Orientation);
            float turn = Math.Clamp(Vector3.Dot(right, forward - s.Position) * .35f, -1f, 1f);
            Update.Invoke(scene, [1f / 120f, new Vector2(inRampFlight ? 0 : turn, 1)]);
            var step = (HoverStep3D)stepField.GetValue(scene)!;
            if (step.Release == HoverRelease3D.Jump && d is >= 102 and <= 106)
            {
                rampJumps++;
                inRampFlight = true;
            }
            else if (step.Release != HoverRelease3D.None)
            {
                releaseCount++;
                Console.WriteLine($"Variable-lead road release {step.Release} at d={d:F1}, tick={tick}, contact impact {step.FirstImpactSeconds}.");
            }
            if (motor.State.Contact.HasValue) inRampFlight = false;
            Check(motor.State.Tick == tick, $"Unexpected reset at d={d:F1}, tick={tick}");
            if ((int)laps.GetValue(scene)! == 1)
            {
                Check(rampJumps == 1 && !inRampFlight, $"Expected one ramp hop, got {rampJumps}");
                Check(releaseCount == 0, $"Uncommanded launch during variable-lead lap: {releaseCount} releases");
                Console.WriteLine($"Variable-lead road complete at tick {tick}, releases {releaseCount}.");
                return;
            }
        }
        throw new InvalidOperationException($"Variable-lead road lap incomplete: d={d:F1}, releases={releaseCount}");
    }
    /// <summary>全ルートで吸着補正倍率と路面ごとの吸着上限が統一されていることを確認します。</summary>
    internal static void CommonAttraction()
    {
        for (int mode = 1; mode <= 5; mode++)
        {
            var (scene, motor) = Start(mode);
            var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
            var world = (CollisionWorld3D)Scene.GetField("_world", Instance)!.GetValue(scene)!;
            var course = (Course3D)typeof(CollisionWorld3D).GetProperty("Course", Instance)!.GetValue(world)!;
            Check(settings.AdhesionPullScale == 3f && settings.ReleaseHeight == settings.RideHeight + 1f,
                $"Mode {mode} pull scale or release height differs");
            Check(settings.Gravity == Vector3.Down * 19.62f && settings.AttachedGravityScale == 1f &&
                  settings.CourseGravity == 123f && settings.CourseGravityRange == 15f,
                $"World or course gravity differs on mode {mode}");
            foreach (var face in course.Faces)
                if (face.Layer == CollisionMask3D.Road)
                    Check(course.Materials[face.MaterialId].AdhesionMax == 2400f, $"Mode {mode}, {face.MaterialId} attraction differs");
            Update.Invoke(scene, [1f / 120f, Vector2.Zero]);
            var step = (HoverStep3D)Scene.GetField("_step", Instance)!.GetValue(scene)!;
            Check(motor.State.Contact.HasValue && step.AvailableAdhesion == 2400f, $"Mode {mode} motor used wrong adhesion");
        }
    }
    /// <summary>コース4にだけ両側の点光源が入り、切替で持ち越さないことを確かめます。</summary>
    internal static void CircuitPointLights()
    {
        var (scene, _) = Start(4);
        var lighting = Scene.GetField("_raceLighting", Instance)!;
        var overview = Scene.GetField("_overviewLighting", Instance)!;
        var race = (RenderSettings3D)lighting.GetValue(scene)!;
        var map = (RenderSettings3D)overview.GetValue(scene)!;
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        Check(race.PointLights.Count == 2 && race.PointLights.SequenceEqual(map.PointLights),
            "Both passes must use the same two point lights.");
        Check(track.TrySampleRoadSurface(46f, .23f, 4.5f, out var warm)
            && Vector3.DistanceSquared(warm.Position, race.PointLights[0].Position) < 1e-6f,
            "Warm light was not placed above the left side of the road.");
        Check(track.TrySampleRoadSurface(76f, .77f, 4.5f, out var cool)
            && Vector3.DistanceSquared(cool.Position, race.PointLights[1].Position) < 1e-6f,
            "Cool light was not placed above the right side of the road.");
        Check(race.PointLights[0].Color.R > race.PointLights[0].Color.B
            && race.PointLights[1].Color.B > race.PointLights[1].Color.R,
            "Point lights should have contrasting colors.");
        Scene.GetMethod("SelectRoute", Instance)!.Invoke(scene, [5, false]);
        Check(((RenderSettings3D)lighting.GetValue(scene)!).PointLights.Count == 0
            && ((RenderSettings3D)overview.GetValue(scene)!).PointLights.Count == 0,
            "Unlit routes must not inherit the previous course's point lights.");
    }

    /// <summary>三つのデカールを立体の短い斜面と側面に組み立てることを調べます。</summary>
    internal static void CircuitJumpGeometry()
    {
        var (scene, _) = Start(4);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var world = track.Course.CreateCollisionWorld();
        var footprints = track.Parts.Where(p => p.StyleId == "jump").ToArray();
        Check(footprints.Length == 3, $"Expected three ramp footprints, got {footprints.Length}");
        var build = Scene.GetMethod("MakeJumpWedge", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var patch in footprints)
        {
            var (top, skirt) = ((CourseMeshPart3D, CourseMeshPart3D))build.Invoke(null,
                [patch, (Func<float, Vector3>)(_ => Vector3.Up)])!;
            Check(top.Indices.Length > 0 && skirt.Indices.Length > 0, "Ramp lacks slope or skirt");
            var corners = top.Vertices.Select(v => v.Position).ToArray();
            float width = corners.Max(p => p.X) - corners.Min(p => p.X);
            float depth = corners.Max(p => p.Z) - corners.Min(p => p.Z);
            float rise = corners.Max(p => p.Y) - corners.Min(p => p.Y);
            Check(width is > 6 and < 8 && depth is > 2.5f and < 3.5f && rise is > .75f and < 1.2f,
                $"Ramp not a short rising wedge: width {width:F2}, depth {depth:F2}, rise {rise:F2}");
            var rear = corners.Where(p => p.Z < corners.Min(q => q.Z) + .1f).Average(p => p.Y);
            var front = corners.Where(p => p.Z > corners.Max(q => q.Z) - .1f).Average(p => p.Y);
            Check(rear - front > .75f, "Ramp rises in the wrong direction");
            var lip = corners.MaxBy(p => p.Y);
            Check(world.TryRaycast(lip + Vector3.Up, Vector3.Down, 2.2f, CollisionMask3D.Solid, out var hit) &&
                  hit.Surface.Layer == CollisionMask3D.Road && lip.Y - hit.Surface.Point.Y > .8f,
                  "The ramp lip must not be a physical collider");
        }
    }
    /// <summary>同じ進入速度で機首を操作し、滞空時間、飛距離、着地速度の変化を比較します。</summary>
    internal static void AirPitch()
    {
        float lastTime = 0, lastDistance = 0, lastSpeed = float.MaxValue;
        foreach (float pitch in new[] { 1f, 0f, -1f })
        {
            var (scene, motor) = Start(4);
            var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
            var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
            Check(track.TrySampleRoadSurface(86, .5f, settings.RideHeight, out var pose), "No approach");
            motor.Reset(pose.Position, Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, pose.Forward, pose.Up)),
                pose.Forward * 73f, pose.FaceId);
            ((CourseEventTracker3D)Scene.GetField("_tracker", Instance)!.GetValue(scene)!).Reset(pose.Position);
            Scene.GetField("_pitchInput", Instance)!.SetValue(scene, pitch);
            int takeoff = 0;
            float startZ = 0;
            for (int tick = 1; tick <= 360; tick++)
            {
                float incoming = motor.State.Velocity.Length();
                Update.Invoke(scene, [settings.StepSeconds, Vector2.UnitY]);
                var state = motor.State;
                Check(state.Tick == tick, "Unexpected reset");
                if (takeoff == 0 && !state.Contact.HasValue) { takeoff = tick; startZ = state.Position.Z; }
                if (takeoff == 0 || !state.Contact.HasValue) continue;
                float time = (tick - takeoff) * settings.StepSeconds, distance = startZ - state.Position.Z, speed = -state.Velocity.Z;
                Console.WriteLine($"Pitch {pitch}: {time:F3}s, {distance:F2}m, {incoming:F2} -> {speed:F2}m/s");
                Check(MathF.Abs(speed - incoming) < 2f, "Landing lost speed");
                Check(time > lastTime && distance > lastDistance && speed < lastSpeed, "Air pitch response");
                (lastTime, lastDistance, lastSpeed) = (time, distance, speed);
                takeoff = -1;
                break;
            }
            Check(takeoff == -1, "No landing");
        }
    }

    /// <summary>円の外側で通常速度なら着地し、連続加速後は引力圏を抜けて復帰することを確認します。</summary>
    internal static void OrbitRing()
    {
        foreach (var (fast, bypass) in new[] { (false, false), (true, false), (true, true) })
        {
            var (scene, motor) = Start(6);
            var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
            var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
            var ramp = track.Layout.Floors.Single(f => f.Id == "jump-center");
            Check(track.TrySampleRoadSurface(ramp.From - 5, bypass ? .72f : .5f, settings.RideHeight, out var pose), "No ring approach");
            Check(Vector3.Dot(pose.Right, Vector3.Up) > .99f && Vector3.Dot(pose.Up, Vector3.Normalize(pose.Position)) > .99f, $"Ring axes {pose}");
            if (!fast || bypass)
            {
                motor.Reset(pose.Position, Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, pose.Forward, pose.Up)),
                    pose.Forward * (fast ? 500f / 3.6f : 75f), pose.FaceId);
                ((CourseEventTracker3D)Scene.GetField("_tracker", Instance)!.GetValue(scene)!).Reset(pose.Position);
            }
            if (bypass)
            {
                // 高速で台の右を通り過ぎても、速度だけを理由に離脱しないことを確認します。
                for (int tick = 1; tick <= 120; tick++)
                {
                    Update.Invoke(scene, [settings.StepSeconds, Vector2.UnitY]);
                    Check(motor.State.Tick == tick && motor.State.Contact.HasValue, "Ring bypass lost contact");
                }
                var contact = motor.State.Contact!.Value;
                Check(track.TryLocate(contact.FaceId, contact.Point, out var location) && location.Distance > ramp.To + 100, "Ring bypass stopped");
                continue;
            }
            bool jumped = false, recovered = false, landed = false;
            float peak = 0;
            for (int i = 1; i <= 1800; i++)
            {
                var old = motor.State;
                Update.Invoke(scene, [settings.StepSeconds, Vector2.UnitY]);
                var s = motor.State;
                if (s.Tick < i) { recovered = true; break; }
                if (!jumped && !s.Contact.HasValue)
                {
                    float speed = old.Velocity.Length() * 3.6f;
                    Console.WriteLine($"Orbit takeoff {speed:F1} km/h at {old.Position}");
                    Check(MathF.Abs(speed - (fast ? 500 : 270)) < 5 && Scene.GetField("_lastRelease", Instance)!.GetValue(scene)!.Equals(HoverRelease3D.Jump), "Unexpected ring launch");
                    jumped = true;
                }
                if (!jumped) continue;
                peak = MathF.Max(peak, new Vector2(s.Position.X, s.Position.Z).Length() - pose.Position.Length());
                if (s.Contact.HasValue) { landed = true; break; }
            }
            Console.WriteLine($"Orbit peak {peak:F1}m, landed={landed}, recovered={recovered}");
            Check(jumped && (fast ? recovered && peak > settings.CourseGravityRange : landed), "Ring flight");
        }
    }

    /// <summary>直線でプレートの加速終了後に超過分だけが減衰することを確認します。</summary>
    internal static void DashDecay()
    {
        var (scene, motor) = Start(4);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
        Check(track.TrySampleRoadSurface(108, .5f, settings.RideHeight, out var pose), "No straight");
        motor.Reset(pose.Position, Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, pose.Forward, pose.Up)),
            pose.Forward * 88f, pose.FaceId);
        ((CourseEventTracker3D)Scene.GetField("_tracker", Instance)!.GetValue(scene)!).Reset(pose.Position);
        Scene.GetField("_boost", Instance)!.SetValue(scene, .2f);
        for (int i = 0; i < 24; i++) Update.Invoke(scene, [settings.StepSeconds, Vector2.UnitY]);
        float boosted = -motor.State.Velocity.Z;
        for (int i = 0; i < 120; i++) Update.Invoke(scene, [settings.StepSeconds, Vector2.UnitY]);
        float after = -motor.State.Velocity.Z;
        Console.WriteLine($"Dash: {boosted:F2} -> {after:F2}m/s");
        Check(MathF.Abs(boosted - 90) < .1f && MathF.Abs(after - 85.5f) < .1f, "Dash speed or decay");
    }

    /// <summary>各レーンから実走で踏み切り、横の隙間・空中通過を誤発火しないことを確認します。</summary>
    internal static void CircuitJumpPads()
    {
        foreach (var (lane, id, airborne, manual) in new (float Lane, string? Id, bool Airborne, bool Manual)[]
        {
            (.18f, "jump-left", false, false), (.50f, "jump-center", false, false), (.82f, "jump-right", false, false),
            (.34f, null, false, false), (.66f, null, false, false), (.50f, null, true, false),
            (.50f, null, false, true)
        })
        {
            var (scene, motor) = Start(4);
            var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
            var settings = (HoverSettings3D)Scene.GetField("_settings", Instance)!.GetValue(scene)!;
            var tracker = (CourseEventTracker3D)Scene.GetField("_tracker", Instance)!.GetValue(scene)!;
            var stepField = Scene.GetField("_step", Instance)!;
            var display = Scene.GetField("_lastRaceEvent", Instance)!;
            Check(track.TrySampleRoadSurface(manual ? 108f : 86f, lane, settings.RideHeight + (airborne ? 3 : 0), out var pose),
                $"No jump test spawn at width {lane:F2}");
            motor.Reset(pose.Position,
                Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, pose.Forward, pose.Up)),
                pose.Forward * 73f, airborne ? null : pose.FaceId);
            tracker.Reset(pose.Position);
            int launches = 0, takeoff = 0, touchdown = 0;
            float liftStart = 0f, peakUp = 0f;
            if (manual) Scene.GetField("_jumpPending", Instance)!.SetValue(scene, true);
            for (int tick = 1; tick <= 540; tick++)
            {
                float priorY = motor.State.Position.Y;
                Update.Invoke(scene, [1f / 120f, Vector2.UnitY]);
                var s = motor.State;
                var step = (HoverStep3D)stepField.GetValue(scene)!;
                Check(s.Tick == tick, $"Ramp route reset at {lane:F2}, tick {tick}");
                if (step.Release == HoverRelease3D.Jump)
                {
                    launches++;
                    takeoff = tick;
                    liftStart = priorY;
                    Check((manual && tick == 1) || (id != null && (string)display.GetValue(scene)! == id + " Enter"),
                        $"Unexpected launch at {lane:F2}: {display.GetValue(scene)}");
                    Check(!s.Contact.HasValue && Vector3.Dot(s.Velocity, pose.Up) > 2.5f,
                        "Expected upward takeoff");
                }
                if (takeoff > 0 && touchdown == 0)
                {
                    peakUp = MathF.Max(peakUp, s.Position.Y - liftStart);
                    if (s.Contact.HasValue) touchdown = tick;
                }
            }
            Check(launches == (id != null || manual ? 1 : 0), $"Ramp {id ?? "gap/air"} fired {launches} times");
            if (id != null || manual)
            {
                Check(touchdown > takeoff, $"{id} failed safe landing ({takeoff}→{touchdown}), peak {peakUp:F2}m, position {motor.State.Position}");
                int airborneTicks = touchdown - takeoff;
                float flightSeconds = airborneTicks * settings.StepSeconds;
                if (manual) Check(airborneTicks is >= 30 and <= 160, "Unexpected manual jump duration.");
                else
                {
                    // 離陸地点からの上昇量と、着地までの滞空時間を確認します。
                    Check(peakUp is >= 9f and <= 9.7f, $"{id} unexpected jump height: {peakUp:F2}m");
                    Check(flightSeconds is >= .95f and <= 1.05f, $"{id} unexpected flight time: {flightSeconds:F3}s");
                }
                Console.WriteLine($"{id ?? "manual jump"}: successful takeoff, {airborneTicks} airborne ticks ({flightSeconds:F3}s), {peakUp:F2}m peak rise.");
            }
        }
    }
    /// <summary>生成したチェックポイント面を順逆に横切り、復帰時の通過捏造と向きを調べる。</summary>
    internal static void GeneratedRecovery()
    {
        var (scene, motor) = Start(4);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        var tracker = (CourseEventTracker3D)Scene.GetField("_tracker", Instance)!.GetValue(scene)!;
        var tick = Scene.GetMethod("RaceTick", Instance)!;
        var laps = Scene.GetField("_laps", Instance)!;
        var checkpoint = Scene.GetField("_checkpoint", Instance)!;
        void Pass(string id, bool reverse = false)
        {
            foreach (var gate in track.Fixtures)
            {
                if (gate.Id != id) continue;
                var step = gate.Pose.Forward * (reverse ? -2 : 2);
                tracker.Reset(gate.Pose.Position - step);
                motor.Reset(gate.Pose.Position + step, Quaternion.Identity);
                tick.Invoke(scene, null);
                return;
            }
            throw new InvalidOperationException("Missing crossing " + id);
        }
        Pass("cp2");
        Check((int)checkpoint.GetValue(scene)! == 0, "Skipped first checkpoint");
        Pass("cp1");
        Check((int)checkpoint.GetValue(scene)! == 1 && track.TryGetAnchor("respawn1", out _), "First gate");
        motor.Reset(motor.State.Position + Vector3.Down * 500, Quaternion.Identity);
        for (int i = 0; i < 20 && !motor.State.Contact.HasValue; i++)
            Update.Invoke(scene, [0.1f, Vector2.Zero]);
        Check(track.TryGetAnchor("respawn1", out var a) && Vector3.Distance(motor.State.Position, a.Position) < 0.01f &&
            Vector3.Dot(Vector3.Transform(Vector3.Forward, motor.State.Orientation), a.Forward) > 0.99f, "Wrong anchor or heading");
        tick.Invoke(scene, null);
        Check((int)checkpoint.GetValue(scene)! == 1 && (int)laps.GetValue(scene)! == 0, "Respawn generated gate");
        Pass("cp2");
        Pass("finish", true);
        Check((int)laps.GetValue(scene)! == 0 && (int)checkpoint.GetValue(scene)! == 2, "Reverse counted as lap");
        Pass("finish");
        Check((int)laps.GetValue(scene)! == 1 && (int)checkpoint.GetValue(scene)! == 0, "Forward lap not counted");
    }
    /// <summary>上下階の交差点を含む外周パイプを入力のみで一周する。</summary>
    internal static void WindingPipe()
    {
        var (scene, motor) = Start(5);
        var clearance = new HullClearance(scene);
        var track = (GeneratedCourse3D)Scene.GetField("_track", Instance)!.GetValue(scene)!;
        Vector3 top = track.Sample(0).Position, bottom = track.Sample(track.Length / 2).Position;
        Check(MathF.Abs(top.Y - bottom.Y) > 100, "Missing vertical separation");
        float previous = 0, max = 0, traveled = 0;
        bool crossedSeam = false;
        for (int tick = 1; tick <= 18000; tick++)
        {
            var s = motor.State;
            if (tick % 4 == 0) clearance.Sample(s.Position, s.Orientation);
            if (s.Contact is not { } c || !track.TryLocate(c.FaceId, c.Point, out var ground))
                throw new InvalidOperationException($"Pipe lost contact at {tick}: {previous}/{track.Length}");
            var d = ground.Distance;
            if (tick == 1) previous = d;
            float delta = MathF.IEEERemainder(d - previous, track.Length);
            Check(MathF.Abs(delta) < 3, $"Pipe segment skipped at {tick}: {previous} to {d}");
            traveled += delta;
            crossedSeam |= previous > track.Length - 5 && d < 5 && delta > 0;
            if (crossedSeam && traveled >= track.Length)
            {
                clearance.Verify("Pipe");
                Console.WriteLine($"Generated pipe complete in {tick} ticks, distance {track.Length:F2}m, elevation {top.Y-bottom.Y:F1}m.");
                return;
            }
            max = MathF.Max(max, d);
            var ahead = track.Sample(d + 12).Forward;
            float turn = Math.Clamp(Vector3.Dot(Vector3.Transform(Vector3.Right, s.Orientation), ahead) * 3, -1, 1);
            turn = Math.Clamp(turn + 0.025f * MathF.Sin(tick * 0.03f), -1f, 1f);
            float throttle = 1;
            Update.Invoke(scene, [1f / 120f, new Vector2(turn, throttle)]);
            Check(motor.State.Tick == tick, $"Pipe reset at {tick}");
            previous = d;
        }
        throw new InvalidOperationException($"Pipe lap incomplete: {max}/{track.Length}");
    }
}
