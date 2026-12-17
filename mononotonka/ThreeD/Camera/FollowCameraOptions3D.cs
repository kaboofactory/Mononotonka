#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>生成時の追従設定。生成後に変更した個別の設定は、更新時に上書きしません。</summary>
    public enum CameraPreset
    {
        /// <summary>人型向け。自由旋回・対象注視・世界上を使い、手を離しても見回した方位を保ちます。</summary>
        Character,
        /// <summary>立体走行向け。進行方向の背後・進行先注視・路面上を使い、無操作時は見回しを解除します。</summary>
        Pipe
    }

    /// <summary>追従する視点位置の決め方。視線・画面上とは独立に指定できます。</summary>
    public enum PositionMode
    {
        /// <summary>対象の移動のみを追い、旋回角は手動で決定します。</summary>
        Orbit,
        /// <summary>世界の水平面に射影した対象の背後。人物の上下の傾きを継承しません。</summary>
        BehindYaw,
        /// <summary>上下を含めた対象の前方を基準に、背後へ配置します。</summary>
        BehindBody,
        /// <summary>実際の移動方向の背後。停止付近だけ機体の前方を基準にします。</summary>
        BehindTravel
    }

    /// <summary>視点からどこを見るかを選びます。</summary>
    public enum AimMode
    {
        /// <summary>胸や頭など、対象の注視基準点を見ます。</summary>
        LookAtTarget,
        /// <summary>移動速度に応じて進行先を見ます。位置と共通の低速判定を使います。</summary>
        LookAhead,
        /// <summary>対象の向きに追従せず、入力で決めた視線を保ちます。</summary>
        Manual
    }

    /// <summary>画面の上方向を決める基準。</summary>
    public enum UpMode
    {
        /// <summary>ワールドの+Yを上とします。</summary>
        World,
        /// <summary>接地時は内周・外周とも路面から機体へ向く方向。離陸直後だけこれを維持し、徐々に世界上へ戻します。</summary>
        Surface,
        /// <summary>対象自身の上方向に追従します。</summary>
        Body
    }

    /// <summary>ある時点の追従対象。2Dキャラクターや車両固有のクラスは不要です。</summary>
    /// <param name="Position">胸や機体中心など、注視基準点のワールド座標（m）。</param>
    /// <param name="Velocity">ワールド速度（m/s）。停止時はゼロ。</param>
    /// <param name="Forward">対象の単位前方。水平を向く人型はY成分を0にできます。</param>
    /// <param name="Up">対象の単位上方向。前方と直交させます。</param>
    /// <param name="SurfaceNormal">接地時の追従用単位法線。路面から機体へ向け、空中ならnull。</param>
    public readonly record struct FollowTarget3D(
        Vector3 Position, Vector3 Velocity, Vector3 Forward, Vector3 Up, Vector3? SurfaceNormal = null);

    /// <summary>今回の更新で一度だけ使う見回し入力。入力なしの場合はdefaultを渡します。</summary>
    /// <param name="YawDelta">右を正とする水平角の変化量（rad）。スティック角速度には秒を掛け、マウス移動量には感度だけを掛けます。</param>
    /// <param name="PitchDelta">上を正とする仰角の変化量（rad）。</param>
    /// <param name="Recenter">背後へ滑らかに戻す押下イベント。人型では水平背後、走行では現在の進行基準へ戻します。</param>
    public readonly record struct FollowInput3D(float YawDelta, float PitchDelta, bool Recenter = false);

    /// <summary>カメラごとの調整値。変更は次の更新またはリセットで検証・適用します。</summary>
    public sealed class FollowCameraOptions3D
    {
        /// <summary>人物用の基準値。走行用は生成時に差分を設定します。</summary>
        internal FollowCameraOptions3D()
        {
            Distance = 6;
            Height = 2;
            LookAheadSeconds = 0.18f;
            MaxLookAheadDistance = 15;
            BodySpeed = 1;
            TravelSpeed = 3;
            PositionHalfLife = 0.09f;
            AimHalfLife = 0.06f;
            RollHalfLife = 0.2f;
            MaxRollRate = MathF.PI;
            AirUpHoldSeconds = 0.15f;
            ObstacleRadius = 0.2f;
        }

        /// <summary>補間や衝突照会の前に、変更された設定をまとめて検証します。</summary>
        internal void Validate()
        {
            if (!Enum.IsDefined(PositionMode) || !Enum.IsDefined(AimMode) || !Enum.IsDefined(UpMode) ||
                !Positive(Distance) || !float.IsFinite(Height) || !Positive(MaxRollRate) || !Positive(ObstacleRadius) ||
                !NonNegative(BodySpeed) || !Positive(TravelSpeed) || TravelSpeed <= BodySpeed ||
                !NonNegative(LookAheadSeconds) || !NonNegative(MaxLookAheadDistance) ||
                !NonNegative(PositionHalfLife) || !NonNegative(AimHalfLife) || !NonNegative(RollHalfLife) ||
                !NonNegative(AirUpHoldSeconds) || !NonNegative(RecenterDelaySeconds ?? 0))
                throw new InvalidOperationException("追従カメラのモード、距離、速度または時間設定が不正です。");
        }

        /// <summary>正の有限値だけを許可します。</summary>
        private static bool Positive(float x) => x > 0 && float.IsFinite(x);

        /// <summary>ゼロを含む非負の有限値を許可します。</summary>
        private static bool NonNegative(float x) => x >= 0 && float.IsFinite(x);

        /// <summary>位置の追従方法。</summary>
        public PositionMode PositionMode { get; set; }
        /// <summary>視線の追従方法。</summary>
        public AimMode AimMode { get; set; }
        /// <summary>画面上の基準。</summary>
        public UpMode UpMode { get; set; }
        /// <summary>対象からの後方距離（m）。正の値。</summary>
        public float Distance { get; set; }
        /// <summary>位置に加える上方向のオフセット（m）。負なら下方。</summary>
        public float Height { get; set; }
        /// <summary>進行先を注視する時間（秒）。0以上。</summary>
        public float LookAheadSeconds { get; set; }
        /// <summary>速度に基づく先読み距離の上限（m）。0以上。</summary>
        public float MaxLookAheadDistance { get; set; }
        /// <summary>この速度以下で機首基準へ戻る下限（m/s）。初期案1。0以上、上限未満。</summary>
        public float BodySpeed { get; set; }
        /// <summary>この速度以上で進行基準へ移る上限（m/s）。初期案3。中間では前の基準を保ちます。</summary>
        public float TravelSpeed { get; set; }
        /// <summary>位置の追従誤差が半分になる時間（秒）。0で即時、負不可。</summary>
        public float PositionHalfLife { get; set; }
        /// <summary>視線の追従誤差が半分になる時間（秒）。0で即時、負不可。</summary>
        public float AimHalfLife { get; set; }
        /// <summary>ロールの追従誤差が半分になる時間（秒）。0で即時、負不可。角速度制限を優先します。</summary>
        public float RollHalfLife { get; set; }
        /// <summary>ロール変化の上限角速度（rad/s）。正の値。</summary>
        public float MaxRollRate { get; set; }
        /// <summary>離陸時の上方向を維持する時間（秒）。初期案0.15。0以上。着地で打ち切ります。</summary>
        public float AirUpHoldSeconds { get; set; }
        /// <summary>見回し無操作から自動復帰を開始するまでの秒数。0以上。nullで手動復帰のみ。</summary>
        public float? RecenterDelaySeconds { get; set; }
        /// <summary>壁とカメラの接触を調べる球の半径（m）。正の値。</summary>
        public float ObstacleRadius { get; set; }
    }

}
