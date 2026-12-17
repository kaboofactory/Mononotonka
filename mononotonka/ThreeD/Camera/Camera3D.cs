#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>3D描画に渡す視点と透視投影の設定。追従対象、2D画面、描画デバイスを必要としません。</summary>
    public sealed class Camera3D
    {
        /// <summary>原点から−Zを向く視点を作ります。上は+Y、垂直画角はπ/3 rad、近面は0.1 m、遠面は1,000 mです。</summary>
        public Camera3D() { }

        /// <summary>視点のワールド座標（m）。</summary>
        public Vector3 Position { get; private set; }

        /// <summary>視線方向の単位ベクトル。機体の前方とは限りません。</summary>
        public Vector3 Forward { get; private set; } = Vector3.Forward;

        /// <summary>視線と直交する画面上方向の単位ベクトル。</summary>
        public Vector3 Up { get; private set; } = Vector3.Up;

        /// <summary>ワールド座標を視点座標へ変換する行列。</summary>
        public Matrix View => Matrix.CreateTranslation(-Position) * Matrix.CreateLookAt(Vector3.Zero, Forward, Up);

        /// <summary>指定点を見るように視点を配置し、視線に垂直になるよう上方向を補正します。</summary>
        /// <param name="position">視点のワールド座標（m）。</param>
        /// <param name="target">視点と異なる注視点のワールド座標（m）。</param>
        /// <param name="up">視線と平行でない上方向の単位ベクトル。通常は <see cref="Vector3.Up"/>。</param>
        /// <exception cref="ArgumentException">非有限値、同一点、無効な上方向などのため姿勢を決定できません。</exception>
        public void LookAt(Vector3 position, Vector3 target, Vector3 up)
        {
            var delta = target - position;
            if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(delta.LengthSquared()) ||
                delta.LengthSquared() == 0 || !IsUnit(up))
                throw new ArgumentException("座標または上方向が不正です。");
            SetPose(position, Vector3.Normalize(delta), up);
        }

        /// <summary>単位ベクトルの丸め誤差を許容します。</summary>
        internal static bool IsUnit(Vector3 value) => MathF.Abs(value.LengthSquared() - 1) < 0.001f;

        /// <summary>遠方でも注視点への足し戻しによる桁落ちを避け、方向から姿勢を決定します。</summary>
        internal void SetPose(Vector3 position, Vector3 forward, Vector3 up)
        {
            var right = Vector3.Cross(forward, up);
            if (!(right.LengthSquared() > 1e-12f) || !IsUnit(forward) || !float.IsFinite(position.LengthSquared()))
                throw new ArgumentException("カメラの視線と上方向から姿勢を決定できません。");
            Position = position;
            Forward = forward;
            Up = Vector3.Normalize(Vector3.Cross(right, forward));
        }

        /// <summary>画面上の入力方向を、指定した物体位置での地面（ワールド XZ 平面）上の移動方向に変換します。</summary>
        /// <param name="stick">画面右が X 正、画面下が Y 正の入力。長さは 1 を上限とします。</param>
        /// <param name="worldPosition">移動する物体の現在のワールド位置。高さ Y も変換に使います。</param>
        /// <param name="move">ワールド移動方向。Y は常に 0、長さは入力の長さ（最大 1）です。変換できない場合はゼロです。</param>
        /// <returns>変換できれば真。有効な位置でのゼロ入力は真を返します。非有限入力、近クリップ面以前、
        /// または地面がほぼ真横から見えて方向を安定して求められない場合は偽を返します。</returns>
        /// <remarks>通常の透視投影と正方画素を想定し、指定位置における局所的な画面上の移動を合わせます。
        /// 画面の外にある位置でも変換できます。速度や移動時間は呼び出し側が適用します。</remarks>
        public bool TryGetGroundMove(Vector2 stick, Vector3 worldPosition, out Vector3 move)
        {
            move = Vector3.Zero;
            if (!float.IsFinite(stick.X) || !float.IsFinite(stick.Y)
                || !float.IsFinite(worldPosition.X) || !float.IsFinite(worldPosition.Y) || !float.IsFinite(worldPosition.Z))
                return false;

            // 投影位置は (右成分 / 奥行き, -上成分 / 奥行き)。微分の分子を XZ に制限する。
            Vector3 right = Vector3.Cross(Forward, Up);
            double x = (double)worldPosition.X - Position.X;
            double y = (double)worldPosition.Y - Position.Y;
            double z = (double)worldPosition.Z - Position.Z;
            double depth = x * Forward.X + y * Forward.Y + z * Forward.Z;
            if (depth <= nearClip) return false;

            double horizontal = x * right.X + y * right.Y + z * right.Z;
            double vertical = x * Up.X + y * Up.Y + z * Up.Z;
            double a = depth * right.X - horizontal * Forward.X;
            double b = depth * right.Z - horizontal * Forward.Z;
            double c = vertical * Forward.X - depth * Up.X;
            double d = vertical * Forward.Z - depth * Up.Z;
            double determinant = a * d - b * c;
            // 行列の大きさを基準にし、遠さや単位で判定の厳しさが変わらないようにする。
            const double relativeConditionFloor = 1e-6;
            if (Math.Abs(determinant) <= relativeConditionFloor * (a * a + b * b + c * c + d * d))
                return false;

            if (stick == Vector2.Zero) return true;
            // 行列式で割る代わりに符号だけ保持し、求めた方向を入力の長さに合わせる。
            double dx = d * stick.X - b * stick.Y;
            double dz = a * stick.Y - c * stick.X;
            double magnitude = Math.Min(1, Math.Sqrt((double)stick.X * stick.X + (double)stick.Y * stick.Y));
            double scale = Math.CopySign(magnitude / Math.Sqrt(dx * dx + dz * dz), determinant);
            move = new Vector3((float)(dx * scale),0f,(float)(dz * scale));
            return true;
        }
        private float fov = MathF.PI / 3, nearClip = 0.1f, farClip = 1000;

        /// <summary>画角と表示距離を変更します。縦横比は描画先の実寸からパス開始時に決まります。</summary>
        /// <param name="verticalFov">垂直画角（rad）。0より大きくπ未満。</param>
        /// <param name="near">近クリップ面までの距離（m）。正の値。</param>
        /// <param name="far">遠クリップ面までの距離（m）。近面より大きい値。</param>
        /// <exception cref="ArgumentOutOfRangeException">値が非有限または範囲外です。</exception>
        public void SetPerspective(float verticalFov, float near, float far)
        {
            if (!(verticalFov > 0 && verticalFov < MathF.PI)) throw new ArgumentOutOfRangeException(nameof(verticalFov));
            if (!(near > 0)) throw new ArgumentOutOfRangeException(nameof(near));
            if (!(far > near && float.IsFinite(far))) throw new ArgumentOutOfRangeException(nameof(far));
            fov = verticalFov;
            nearClip = near;
            farClip = far;
        }

        /// <summary>指定した縦横比で透視投影行列を計算します。カメラの設定は変更しません。</summary>
        /// <param name="aspectRatio">描画先の幅を高さで割った正の有限値。</param>
        /// <returns>現在の画角・近面・遠面を反映した投影行列。</returns>
        /// <exception cref="ArgumentOutOfRangeException">縦横比が無効です。</exception>
        public Matrix GetProjection(float aspectRatio)
        {
            if (!(aspectRatio > 0 && float.IsFinite(aspectRatio))) throw new ArgumentOutOfRangeException(nameof(aspectRatio));
            return Matrix.CreatePerspectiveFieldOfView(fov, aspectRatio, nearClip, farClip);
        }
    }

}
