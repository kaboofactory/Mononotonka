#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>対象ごとに追従履歴を管理します。シーン初期化時に一度だけ生成し、複数視点で共有しません。</summary>
    public sealed class FollowCamera3D
    {
        /// <summary>設定と履歴はプリセットごとに独立して確保します。</summary>
        private FollowCamera3D()
        {
        }

        private readonly Camera3D camera = new();
        private readonly OverlapHit3D[] deepest = new OverlapHit3D[1];
        private bool ready, travel;
        private Vector3 orbit, heading, lastNormal, manual, offset;
        private float yaw, pitch, idle, airborne;
        private const float EpsilonSquared = 1e-10f;

        /// <summary>用途に合わせて追従位置、視線、画面上の初期設定を選びます。</summary>
        /// <param name="preset">人型はCharacter、パイプ内外の走行はPipe。</param>
        /// <returns>独立した履歴と設定を持つ追従カメラ。</returns>
        /// <exception cref="ArgumentOutOfRangeException">未定義のプリセットです。</exception>
        public static FollowCamera3D Create(CameraPreset preset)
        {
            if (!Enum.IsDefined(preset)) throw new ArgumentOutOfRangeException(nameof(preset));
            var follow = new FollowCamera3D();
            if (preset == CameraPreset.Pipe)
            {
                var o = follow.Options;
                o.PositionMode = PositionMode.BehindTravel;
                o.AimMode = AimMode.LookAhead;
                o.UpMode = UpMode.Surface;
                o.RecenterDelaySeconds = 1;
            }
            return follow;
        }

        /// <summary>このカメラ専用の設定。プリセットを起点に、必要な項目だけを変更できます。</summary>
        public FollowCameraOptions3D Options { get; } = new();

        /// <summary>直近の更新で進行基準を選んだときのみtrue。低速の機首基準と区別する診断用です。</summary>
        public bool UsesTravelDirection
            => travel && (Options.PositionMode == PositionMode.BehindTravel || Options.AimMode == AimMode.LookAhead);

        /// <summary>ワープや再出走時に見回し、低速判定、遮蔽と補間の履歴を消し、新しい対象へ即時に配置します。</summary>
        /// <param name="target">移動後の対象。しきい値の中間から開始する場合は機首基準。</param>
        /// <param name="collisionWorld">遮蔽の照会先。nullなら遮蔽補正のみ省略。</param>
        /// <returns>初期配置した描画用カメラ。このコントローラーが所有します。</returns>
        /// <exception cref="ArgumentException">対象の姿勢または座標が無効です。</exception>
        /// <exception cref="InvalidOperationException">設定の範囲や上下限の関係が不正です。</exception>
        public Camera3D Reset(FollowTarget3D target, CollisionWorld3D? collisionWorld = null)
        {
            ready = false;
            return Update(target, default, 1, collisionWorld);
        }

        /// <summary>物理更新後に位置・視線・画面上を更新します。描画のたびには呼びません。</summary>
        /// <param name="target">物理更新が完了した時点の対象。</param>
        /// <param name="input">今回分の角度差と復帰イベント。サブステップへ同じ角度差を重複適用しません。</param>
        /// <param name="dt">前回からの正の有限秒数。休止中は呼ばず、休止時間を含めません。</param>
        /// <param name="collisionWorld">注視基準点から視点まで球を掃引する照会先。nullなら遮蔽補正のみ省略。</param>
        /// <returns>このコントローラーが所有し、次回も更新する描画用カメラ。履歴の保存には姿勢の値をコピーします。</returns>
        /// <remarks>
        /// 初回は対象へ即時に配置します。Pipeでは接地中の接線速度、空中では実速度を使い、
        /// 横滑りや逆走でも移動先を映します。停止付近では機首へ切り替え、中間域では基準を保持します。
        /// 真上・真下では直前の右方向を利用し、停止や反転でもゼロベクトルを正規化しません。
        /// 遮蔽時は自身・センサーを除外して即座に距離を縮め、解消後にだけ緩やかに戻します。
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">経過秒が範囲外です。</exception>
        /// <exception cref="ArgumentException">対象が無効、または入力に非有限値があります。</exception>
        /// <exception cref="InvalidOperationException">設定の範囲や上下限の関係が不正です。</exception>
        public Camera3D Update(FollowTarget3D target, FollowInput3D input, float dt, CollisionWorld3D? collisionWorld = null)
        {
            if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
            Options.Validate();
            if (!float.IsFinite(target.Position.LengthSquared()) || !float.IsFinite(target.Velocity.LengthSquared()) ||
                !Camera3D.IsUnit(target.Forward) || !Camera3D.IsUnit(target.Up) ||
                MathF.Abs(Vector3.Dot(target.Forward, target.Up)) > 0.001f ||
                (target.SurfaceNormal is Vector3 normal && !Camera3D.IsUnit(normal)) ||
                !float.IsFinite(input.YawDelta) || !float.IsFinite(input.PitchDelta))
                throw new ArgumentException("追従対象の位置・姿勢・速度または見回し入力が不正です。");

            var o = Options;
            if (!ready)
            {
                idle = yaw = pitch = airborne = 0;
                lastNormal = Vector3.Up;
                orbit = Horizontal(target.Forward, Vector3.Forward);
                heading = manual = target.Forward;
                travel = false;
            }

            Vector3 velocity = target.Velocity;
            Vector3 body = target.Forward;
            if (target.SurfaceNormal is Vector3 surface)
            {
                lastNormal = Vector3.Normalize(surface);
                airborne = 0;
                velocity = Project(velocity, lastNormal);
                body = Unit(Project(body, lastNormal), Unit(Project(heading, lastNormal), Perpendicular(lastNormal)));
            }
            else airborne += dt;

            float speed = velocity.Length();
            if (speed <= o.BodySpeed || speed * speed < EpsilonSquared) travel = false;
            else if (speed >= o.TravelSpeed) travel = true;
            heading = travel ? velocity / speed : body;
            Vector3 up = o.UpMode switch
            {
                UpMode.Body => target.Up,
                UpMode.Surface when airborne <= o.AirUpHoldSeconds => lastNormal,
                _ => Vector3.Up
            };
            Vector3 previousRight = ready ? Vector3.Cross(camera.Forward, camera.Up) : Vector3.Cross(target.Forward, target.Up);

            bool moved = input.YawDelta != 0 || input.PitchDelta != 0;
            idle = moved ? 0 : idle + dt;
            bool center = input.Recenter || (!moved && o.RecenterDelaySeconds is float delay && idle >= delay);
            if (center)
            {
                orbit = Horizontal(target.Forward, orbit);
                yaw = pitch = 0;
            }
            else
            {
                yaw = MathF.IEEERemainder(yaw + input.YawDelta, MathF.Tau);
                pitch = Math.Clamp(pitch + input.PitchDelta, -MathF.PI / 2, MathF.PI / 2);
            }

            if (o.PositionMode == PositionMode.BehindYaw) orbit = Horizontal(target.Forward, orbit);
            Vector3 basis = o.PositionMode switch
            {
                PositionMode.Orbit => orbit,
                PositionMode.BehindYaw => orbit,
                PositionMode.BehindBody => target.Forward,
                _ => heading
            };
            Vector3 direction = Turn(basis, up, previousRight, yaw, pitch);
            Vector3 desired = -direction * o.Distance + OrthogonalUp(direction, up, previousRight) * o.Height;
            // 高速で移動しても機体を置き去りにせず、機体からの相対位置を補間します。
            float posAlpha = Alpha(dt, o.PositionHalfLife);
            if (ready)
            {
                float distance = MathHelper.Lerp(offset.Length(), desired.Length(), posAlpha);
                offset = RotateTowards(Unit(offset, -direction), Vector3.Normalize(desired), up, posAlpha) * distance;
            }
            else offset = desired;

            Vector3 position = target.Position + offset;
            if (collisionWorld != null)
            {
                position = Avoid(collisionWorld, target.Position, position);
                offset = position - target.Position;
            }

            Vector3 aim = target.Position - position;
            if (o.AimMode == AimMode.LookAhead)
                aim += heading * Math.Min(speed * o.LookAheadSeconds, o.MaxLookAheadDistance);
            if (o.AimMode == AimMode.Manual)
            {
                if (center) manual = basis;
                else manual = Turn(manual, up, previousRight, input.YawDelta, input.PitchDelta);
                aim = manual;
            }
            else manual = Unit(aim, direction);

            Vector3 forward = Unit(aim, ready ? camera.Forward : direction);
            if (ready) forward = RotateTowards(camera.Forward, forward, camera.Up, Alpha(dt, o.AimHalfLife));
            Vector3 screenUp = OrthogonalUp(forward, up, previousRight);
            if (ready)
            {
                // 前フレームの上を新しい視線へ運び、視線まわりの回転だけを制限します。
                Vector3 oldUp = OrthogonalUp(forward, camera.Up, previousRight);
                screenUp = RotateTowards(oldUp, screenUp, forward, Alpha(dt, o.RollHalfLife), o.MaxRollRate * dt);
            }
            camera.SetPose(position, forward, screenUp);
            ready = true;
            return camera;
        }

        /// <summary>初期のめり込みを最深面から解消し、最初の接触まで距離を短縮します。</summary>
        private Vector3 Avoid(CollisionWorld3D world, Vector3 from, Vector3 to)
        {
            const float margin = 0.001f;
            const int maxCorrections = 8;
            float radius = Options.ObstacleRadius;
            for (int i = 0; i < maxCorrections; i++)
            {
                if (world.OverlapSphere(from, radius, CollisionMask3D.Solid, deepest) == 0) break;
                from += deepest[0].Normal * (deepest[0].Depth + margin);
            }
            if (!world.TrySweepSphere(from, to, radius, CollisionMask3D.Solid, out var hit)) return to;
            return from + Unit(to - from, Vector3.Zero) * Math.Max(0, hit.Distance - margin);
        }

        /// <summary>初回と半減期ゼロは即時に配置します。</summary>
        private float Alpha(float dt, float halfLife) => !ready || halfLife == 0 ? 1 : 1 - MathF.Pow(2, -dt / halfLife);

        /// <summary>単位法線に垂直な平面に射影します。</summary>
        private static Vector3 Project(Vector3 v, Vector3 n) => v - n * Vector3.Dot(v, n);

        /// <summary>鉛直を向いたときは指定方位を保持します。</summary>
        private static Vector3 Horizontal(Vector3 v, Vector3 fallback) => Unit(Project(v, Vector3.Up), fallback);

        /// <summary>長さがほぼゼロのときは正規化しません。</summary>
        private static Vector3 Unit(Vector3 v, Vector3 fallback)
            => v.LengthSquared() > EpsilonSquared ? Vector3.Normalize(v) : fallback;

        /// <summary>最も平行でない軸から垂直方向を選びます。</summary>
        private static Vector3 Perpendicular(Vector3 v)
        {
            float x = Math.Abs(v.X), y = Math.Abs(v.Y), z = Math.Abs(v.Z);
            var axis = x <= y && x <= z ? Vector3.Right : y <= z ? Vector3.Up : Vector3.Forward;
            return Vector3.Normalize(Vector3.Cross(v, axis));
        }

        /// <summary>鉛直時は直前の右方向から画面上を復元します。</summary>
        private static Vector3 OrthogonalUp(Vector3 f, Vector3 up, Vector3 right)
            => Unit(Vector3.Cross(Vector3.Cross(f, up), f), Unit(Vector3.Cross(right, f), Perpendicular(f)));

        /// <summary>右向きが正の水平旋回と上向きが正の仰角を適用します。</summary>
        private static Vector3 Turn(Vector3 f, Vector3 up, Vector3 right, float yaw, float pitch)
        {
            f = Rotate(f, up, -yaw);
            return Rotate(f, Unit(Vector3.Cross(f, up), Unit(Project(right, f), Perpendicular(f))), pitch);
        }

        /// <summary>最短方向に補間し、正反対なら指定された安定軸を優先します。</summary>
        private static Vector3 RotateTowards(Vector3 a, Vector3 b, Vector3 stable, float alpha, float limit = float.PositiveInfinity)
        {
            Vector3 axis = Vector3.Cross(a, b);
            float angle = MathF.Atan2(axis.Length(), Vector3.Dot(a, b));
            if (angle <= limit && alpha >= 1) return b;
            axis = Unit(axis, Unit(Project(stable, a), Perpendicular(a)));
            return Rotate(a, axis, Math.Min(angle * alpha, limit));
        }

        /// <summary>単位クォータニオンで方向を回転し、丸め誤差を取り除きます。</summary>
        private static Vector3 Rotate(Vector3 v, Vector3 axis, float angle)
            => Vector3.Normalize(Vector3.Transform(v, Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, angle))));
    }
}


