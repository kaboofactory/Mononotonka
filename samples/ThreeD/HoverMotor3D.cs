#nullable enable
using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Mononotonka;

namespace Mononotonka.Samples.ThreeD;

/// <summary>ホバー走行例の機体設定。数値は試作用で、路面のグリップと吸着上限はコースから取得する。</summary>
public sealed class HoverSettings3D
{
    /// <summary>着地時に路面への衝突で失う速度成分を前進方向へ振り替えます。</summary>
    public bool CarryLandingSpeed { get; init; }

    /// <summary>物理1 tick の秒数。正の有限値。初期値は1/120秒。</summary>
    public float StepSeconds { get; init; } = 1f / 120f;

    /// <summary>世界座標の重力加速度（m/s²）。空中で全量を使用。試験ではゼロも指定できる。</summary>
    public Vector3 Gravity { get; init; } = new Vector3(0, -9.81f, 0);

    /// <summary>吸着中の世界重力倍率。0～1。世界重力を常に同じ強さで使う場合は1。</summary>
    public float AttachedGravityScale { get; init; } = 0.2f;

    /// <summary>ホバー目標高での路面引力（m/s²）。0なら無効。支持面を離れた後にも作用する。</summary>
    public float CourseGravity { get; init; }

    /// <summary>ホバー目標高から外側へ引力が届く距離（m）。端まで滑らかに0へ減衰する。</summary>
    public float CourseGravityRange { get; init; } = 7f;

    /// <summary>目標高より車体が浮いたとき、路面へ引き戻す加速度の倍率。既定は1。正の有限値。</summary>
    public float AdhesionPullScale { get; init; } = 1f;

    /// <summary>機体中心から路面までの目標高（m）。機体半径以上、離脱高未満。</summary>
    public float RideHeight { get; init; } = 1f;

    /// <summary>機体中心がこの高さ（m）を超えると吸着を解除する。</summary>
    public float ReleaseHeight { get; init; } = 1.5f;

    /// <summary>壁・着地の掃引に使う球の半径（m）。正の有限値。</summary>
    public float Radius { get; init; } = 0.9f;

    /// <summary>再吸着時だけ材質の吸着上限に掛ける係数。0より大きく1未満。</summary>
    public float ReattachRatio { get; init; } = 0.95f;
}

/// <summary>1 tick の操作。ボタン割当や推力曲線はゲーム側で決める。既定値はすべてゼロ。</summary>
public readonly struct HoverInput3D
{
    /// <summary>推進・制動・空中操作による世界座標の加速度（m/s²）。重力と接触応答を含めない。</summary>
    public Vector3 DriveAcceleration { get; init; }

    /// <summary>操舵角速度（rad/s）。接地時は追従用法線、空中は機体上方向を軸に右手系の正回転。</summary>
    public float TurnRate { get; init; }

    /// <summary>ジャンプ開始時に法線方向へ加える速さ（m/s）。0なら要求なし。空中では無視。</summary>
    public float JumpSpeed { get; init; }

    /// <summary>空中の機首操作。正で急降下、負で引き起こし。範囲は -1～1 です。</summary>
    public float AirPitch { get; init; }
}

/// <summary>現在の支持面。壁との衝突とは区別する。法線は外周では管の外、内周では管の軸側を向く。</summary>
public readonly struct HoverContact3D
{
    /// <summary>読み込んだコース内の面番号。再出力をまたぐ保存用IDではない。</summary>
    public int FaceId { get; internal init; }

    /// <summary>立体交差や分岐での連続性を判断する区間ID。</summary>
    public string SegmentId { get; internal init; }

    /// <summary>横滑りと吸着上限を取得する材質ID。</summary>
    public string MaterialId { get; internal init; }

    /// <summary>支持点の世界座標（m）。</summary>
    public Vector3 Point { get; internal init; }

    /// <summary>姿勢・カメラ用の単位法線。機体側を向き、世界の上方向には合わせない。</summary>
    public Vector3 Normal { get; internal init; }

    /// <summary>機体中心と支持点の差を法線へ射影した距離（m）。</summary>
    public float Height { get; internal init; }
}

/// <summary>物理更新後の読み取り専用状態。描画や追従カメラはこの値を読むだけでよい。</summary>
public readonly struct HoverState3D
{
    /// <summary>リセット後に完了した物理更新回数。休止中は増えない。</summary>
    public long Tick { get; internal init; }

    /// <summary>機体中心の世界座標（m）。</summary>
    public Vector3 Position { get; internal init; }

    /// <summary>実際の世界速度（m/s）。横滑り中は機首方向と一致しない。</summary>
    public Vector3 Velocity { get; internal init; }

    /// <summary>ローカルの前方−Z・上方向＋Yを世界へ移す単位回転。</summary>
    public Quaternion Orientation { get; internal init; }

    /// <summary>吸着中の支持面。空中では null。壁に接触しただけでは値を持たない。</summary>
    public HoverContact3D? Contact { get; internal init; }
}

/// <summary>今回の tick で起きた離脱の理由。</summary>
public enum HoverRelease3D
{
    /// <summary>新たな離脱なし。既に空中の場合も含む。</summary>
    None,
    /// <summary>ジャンプが指示された。</summary>
    Jump,
    /// <summary>支持面が途切れた。</summary>
    NoSurface,
    /// <summary>許容高を超えた。</summary>
    TooHigh,
    /// <summary>外周等で必要な吸着加速度が上限を超えた。面から押される場合は含まない。</summary>
    AdhesionLimit
}

/// <summary>1 tick の診断。接触と再吸着を同一視しない。継続する状態はモーターの State から読む。</summary>
public readonly struct HoverStep3D
{
    /// <summary>離脱イベント。複数の理由が重なるときはジャンプ、支持面なし、高さ、吸着不足の順。</summary>
    public HoverRelease3D Release { get; internal init; }

    /// <summary>空中から走行面への再吸着がこの tick で成立したか。</summary>
    public bool Landed { get; internal init; }

    /// <summary>維持または再吸着の判定に必要だった引力（m/s²）。判定なしは null。</summary>
    public float? RequiredAdhesion { get; internal init; }

    /// <summary>同じ判定に用いた上限（m/s²）。再吸着では係数適用後。判定なしは null。</summary>
    public float? AvailableAdhesion { get; internal init; }

    /// <summary>最初の実衝突の時刻。tick 開始からの秒数で、未衝突は null。センサーは除く。</summary>
    public float? FirstImpactSeconds { get; internal init; }

    /// <summary>この刻みで最初に触れた壁・固体の面ID。非接触の場合は null。</summary>
    public int? FirstWallFaceId { get; internal init; }

    /// <summary>多重衝突の反復上限に達し、安全な位置で移動を打ち切ったか。</summary>
    public bool IterationLimitReached { get; internal init; }
}

/// <summary>シーンが機体ごとに保持する走行例。汎用衝突判定にゲーム固有の磁力や順位処理を混ぜない。</summary>
public sealed class HoverMotor3D
{
    /// <summary>指定したコースの静的判定を借りる。初回更新前に Reset で開始姿勢を指定する。</summary>
    /// <param name="world">コースから構築済みの判定ワールド。複数機体で共有でき、モーターは破棄しない。</param>
    /// <param name="settings">生成時に固定する設定。省略時は試作用の既定値。</param>
    /// <exception cref="ArgumentNullException">world が null。</exception>
    /// <exception cref="ArgumentException">設定が非有限、範囲外、または半径と高さの関係が不正。</exception>
    public HoverMotor3D(CollisionWorld3D world, HoverSettings3D? settings = null)
    {
        this.world = world ?? throw new ArgumentNullException(nameof(world));
        cfg = settings ?? new();
        acceptProbe = AcceptProbe;
        acceptRoadOverlap = AcceptRoadOverlap;
        if (!(cfg.StepSeconds > 0 && float.IsFinite(cfg.StepSeconds) && Valid(cfg.Gravity)
            && cfg.AttachedGravityScale >= 0 && cfg.AttachedGravityScale <= 1 && cfg.Radius > 0
            && cfg.RideHeight >= cfg.Radius && cfg.ReleaseHeight > cfg.RideHeight && float.IsFinite(cfg.ReleaseHeight)
            && cfg.CourseGravity >= 0 && float.IsFinite(cfg.CourseGravity)
            && cfg.CourseGravityRange > 0 && float.IsFinite(cfg.RideHeight + cfg.CourseGravityRange)
            && cfg.AdhesionPullScale > 0 && float.IsFinite(cfg.AdhesionPullScale)
            && cfg.ReattachRatio > 0 && cfg.ReattachRatio < 1)) throw new ArgumentException(nameof(settings));
    }

    /// <summary>最後の初期化または更新で確定した状態。</summary>
    /// <exception cref="InvalidOperationException">一度も Reset していない。</exception>
    public HoverState3D State => state ?? throw new InvalidOperationException("Call Reset first.");

    /// <summary>初期配置・再出走用。区間追跡と診断履歴を消し、tick を0にする。</summary>
    /// <param name="position">機体中心の世界座標（m）。吸着開始時は目標高に配置する。</param>
    /// <param name="orientation">初期の単位回転。逆さの開始位置では上を路面から機体側へ向ける。</param>
    /// <param name="velocity">世界速度（m/s）。省略時は静止。</param>
    /// <param name="faceId">支持面の番号。省略時は空中から開始。近いだけの別階層には移さない。</param>
    /// <exception cref="ArgumentException">姿勢・速度・座標が不正、または指定した面が開始位置を支持しない。</exception>
    public void Reset(Vector3 position, Quaternion orientation, Vector3 velocity = default, int? faceId = null)
    {
        if (!Valid(position) || !Valid(velocity) || !(Math.Abs(orientation.LengthSquared() - 1) <= .001f))
            throw new ArgumentException("Invalid initial pose");
        orientation = Quaternion.Normalize(orientation);
        HoverContact3D? contact = null;
        if (faceId is int id)
        {
            if ((uint)id >= (uint)world.Course.Faces.Count ||
                !Probe(position, Vector3.Transform(Vector3.Up, orientation), id, cfg.RideHeight, out var c, true)
                || c.Height > cfg.ReleaseHeight || c.Height <= 0) throw new ArgumentException(nameof(faceId));
            contact = c;
        }
        fieldGuide = contact;
        state = new() { Position = position, Velocity = velocity, Orientation = orientation, Contact = contact };
    }

    /// <summary>設定した固定刻みで1回進め、衝突と離脱を判定する。描画中・休止中には呼ばない。</summary>
    /// <param name="input">今回の入力。60 Hz更新で120 Hzの物理を2回進める場合、ジャンプ要求は初回だけ渡す。</param>
    /// <returns>今回だけの診断。確定した位置と速度は State を参照する。</returns>
    /// <remarks>
    /// 支持面と実進行方向から必要引力を求め、上限以下なら吸着を維持する。横速度だけを材質の lateralGrip で減衰する。
    /// 離脱時は接線速度を保持し、世界重力と、最後の支持面および前後の接続面からの距離で減衰する路面引力を加える。
    /// 表側から着地境界を横切り、衝突解決後に再吸着条件を満たした場合のみ支持面を確定する。
    /// 休止の経過時間は持ち越さない。
    /// </remarks>
    /// <exception cref="InvalidOperationException">一度も Reset していない。</exception>
    /// <exception cref="ArgumentException">入力に非有限値がある、またはジャンプ速度が負。</exception>
    public HoverStep3D Step(HoverInput3D input) => Advance(input);

    private readonly CollisionWorld3D world;
    private readonly HoverSettings3D cfg;
    private readonly RayHit3D[] hits = new RayHit3D[16];

    // 同期クエリの間だけ設定し、毎 tick のデリゲート割り当てを避ける。
    private readonly Predicate<SurfaceContact3D> acceptProbe;
    private readonly Predicate<SurfaceContact3D> acceptRoadOverlap;
    private int queryFaceId;
    private Vector3 queryPosition, queryUp;
    private bool queryExact;

    /// <summary>現在の支持面と同じ区間か、前後につながる区間かを調べる。</summary>
    private bool IsConnectedSurface(SurfaceContact3D surface, bool allowFlatTransition)
    {
        var source = world.Course.Faces[queryFaceId];
        var target = world.Course.Faces[surface.FaceId];
        if (source.Side != target.Side &&
            (!allowFlatTransition || source.Side != RoadSide3D.Flat && target.Side != RoadSide3D.Flat))
            return false;
        if (source.SegmentId == target.SegmentId) return true;
        var segment = world.Course.Segments[source.SegmentId];
        return segment.NextIds.Contains(target.SegmentId) || segment.PreviousIds.Contains(target.SegmentId);
    }

    /// <summary>裏面や別の周回の路面を、接地候補から除く。</summary>
    private bool AcceptProbe(SurfaceContact3D surface) =>
        (!queryExact || surface.FaceId == queryFaceId) &&
        Vector3.Dot(surface.GeometricNormal, queryUp) > .15f &&
        Vector3.Dot(surface.SurfaceNormal, queryUp) > .15f &&
        Vector3.Dot(queryPosition - surface.Point, surface.SurfaceNormal) > 0 &&
        IsConnectedSurface(surface, allowFlatTransition: true);

    /// <summary>吸着中の重なりは、つながった表側の走行面だけを解消する。</summary>
    private bool AcceptRoadOverlap(SurfaceContact3D surface)
    {
        if (Vector3.Dot(surface.GeometricNormal, queryUp) <= .15f ||
            !IsConnectedSurface(surface, allowFlatTransition: false)) return false;
        var offset = queryPosition - surface.Point;
        // 中心と最近点が一致する場合は、OverlapSphere と同じく面法線を使う。
        float distance = offset.Length();
        return distance == 0 || Vector3.Dot(offset, surface.GeometricNormal) > .5f * distance;
    }
    private HoverState3D? state;
    private HoverContact3D? fieldGuide;
    private const float Skin = 0.0005f;

    private static bool Valid(Vector3 v) => float.IsFinite(v.LengthSquared());
    private static Vector3 Tangent(Vector3 v, Vector3 n) => v - Vector3.Dot(v, n) * n;
    private static Vector3 Heading(Vector3 v, Vector3 n)
    {
        var t = Tangent(v, n);
        if (t.LengthSquared() < 1e-8f)
            t = Tangent(Math.Abs(n.Y) < .9f ? Vector3.Up : Vector3.Forward, n);
        return Vector3.Normalize(t);
    }

    /// <summary>上下に重なる非接続の道路を支持候補から除く。分岐では直前の高さに近い面を選ぶ。</summary>
    private bool Probe(Vector3 p, Vector3 up, int id, float height, out HoverContact3D result, bool exact = false,
        float? maxDistance = null)
    {
        result = default;
        queryFaceId = id;
        queryPosition = p;
        queryUp = up;
        queryExact = exact;
        int count = Math.Min(hits.Length,
            world.RaycastAll(p, -up, maxDistance ?? cfg.ReleaseHeight * 2, CollisionMask3D.Road, acceptProbe, hits));
        float best = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            var h = hits[i].Surface;
            float d = Vector3.Dot(p - h.Point, h.SurfaceNormal);
            float score = Math.Abs(d - height);
            if (score >= best) continue;
            result = new() { Point = h.Point, Normal = h.SurfaceNormal, Height = d,
                FaceId = h.FaceId, SegmentId = h.SegmentId, MaterialId = h.MaterialId };
            best = score;
        }
        return float.IsFinite(best);
    }

    /// <summary>進行方向に沿った法線の変化から、機体中心軌道の符号付き曲率を推定する。</summary>
    private float Curvature(HoverContact3D c, Vector3 p, Vector3 v)
    {
        if (v.LengthSquared() < 1e-8f) return 0;
        Vector3 t = Vector3.Normalize(v);
        float span = cfg.RideHeight;
        if (!Probe(p + t * span, c.Normal, c.FaceId, c.Height, out var a)) a = c;
        if (!Probe(p - t * span, c.Normal, c.FaceId, c.Height, out var b)) b = c;
        Vector3 dn = a.Normal - b.Normal;
        float length = Vector3.Dot(a.Point - b.Point + c.Height * dn, t);
        return length > 1e-5f ? -Vector3.Dot(dn, t) / length : 0;
    }

    /// <summary>路面法線方向の必要加速度から自由加速度を差し引く。内周の押し返しは吸着力を消費しない。</summary>
    private float Force(HoverContact3D c, Vector3 p, Vector3 v, Vector3 free)
    {
        Vector3 t = Tangent(v, c.Normal);
        float heightError = cfg.RideHeight - c.Height;
        // 路面に近過ぎたときの押し返しはそのままに、浮き過ぎたときの引き戻しだけを強める。
        float spring = 144 * heightError * (heightError < 0 ? cfg.AdhesionPullScale : 1f);
        return t.LengthSquared() * Curvature(c, p, t) + spring
            - 24 * Vector3.Dot(v, c.Normal) - Vector3.Dot(free, c.Normal);
    }

    /// <summary>最後の支持面とつながる表側だけを追い、別の層へ引き込まない。</summary>
    private Vector3 CoursePull(Vector3 position, HoverContact3D? contact, out bool withinField)
    {
        withinField = false;
        if (cfg.CourseGravity == 0) return Vector3.Zero;
        HoverContact3D surface;
        if (contact is { } support) surface = support;
        else if (fieldGuide is not { } guide ||
            !Probe(position, guide.Normal, guide.FaceId, guide.Height, out surface,
                maxDistance: cfg.RideHeight + cfg.CourseGravityRange))
            return Vector3.Zero;

        float ratio = (Vector3.Distance(position, surface.Point) - cfg.RideHeight) / cfg.CourseGravityRange;
        if (ratio >= 1) return Vector3.Zero;
        fieldGuide = surface;
        withinField = true;
        float t = Math.Clamp(ratio, 0, 1);
        float weight = 1 - t * t * (3 - 2 * t);
        return -surface.Normal * (cfg.CourseGravity * weight);
    }

    /// <summary>引力が届く間は、つながらない路面への再吸着だけを拒む。固体との衝突は残す。</summary>
    private bool CanAttachTo(SurfaceContact3D surface, bool withinField)
    {
        if (!withinField || fieldGuide is not { } guide) return true;
        queryFaceId = guide.FaceId;
        return IsConnectedSurface(surface, allowFlatTransition: true) &&
            Vector3.Dot(surface.SurfaceNormal, guide.Normal) > .15f;
    }

    /// <summary>世界重力、路面引力、支持面の応答を分けて固定刻みを進める。</summary>
    private HoverStep3D Advance(HoverInput3D input)
    {
        var s = State;
        if (!Valid(input.DriveAcceleration) || !float.IsFinite(input.TurnRate) ||
            !(input.AirPitch >= -1 && input.AirPitch <= 1) ||
            !(input.JumpSpeed >= 0 && float.IsFinite(input.JumpSpeed))) throw new ArgumentException(nameof(input));
        var p = s.Position;
        var v = s.Velocity;
        var contact = s.Contact;
        Vector3 up = contact?.Normal ?? Vector3.Transform(Vector3.Up, s.Orientation);
        float dt = cfg.StepSeconds;
        var f = Vector3.Transform(Vector3.Transform(Vector3.Forward, s.Orientation),
            Quaternion.CreateFromAxisAngle(up, input.TurnRate * dt));
        var release = HoverRelease3D.None;
        bool landed = false;
        int? wallFaceId = null;
        float? required = null, available = null, impact = null;
        var coursePull = CoursePull(p, contact, out bool withinField);
        var attachedBase = input.DriveAcceleration + cfg.Gravity * cfg.AttachedGravityScale;
        var free = attachedBase + coursePull;
        var accel = input.DriveAcceleration + cfg.Gravity + coursePull;
        if (contact is { } c)
        {
            if (input.JumpSpeed > 0)
            {
                release = HoverRelease3D.Jump;
                v += up * input.JumpSpeed;
            }
            else
            {
                var mat = world.Course.Materials[c.MaterialId];
                float force = Force(c, p, v, free);
                // 吸着上限は、路面引力とホバー応答を合算した法線方向の結果と比べる。
                required = Math.Max(0, -force - Vector3.Dot(coursePull, up));
                available = mat.AdhesionMax;
                if (required > available) release = HoverRelease3D.AdhesionLimit;
                else
                {
                    var right = Vector3.Cross(Heading(f, up), up);
                    v -= right * Vector3.Dot(right, v) * (1 - MathF.Exp(-mat.LateralGrip * dt));
                    accel = free + up * force;
                }
            }
            if (release != HoverRelease3D.None) contact = null;
        }

        if (contact == null && input.AirPitch != 0)
        {
            // 上昇中は補正を抑え、引力の届く範囲から飛び出しにくくします。
            var pull = cfg.Gravity + coursePull;
            bool rising = Vector3.Dot(v, pull) < 0;
            float gain = input.AirPitch > 0 ? (rising ? .35f : .8f) : (rising ? .13f : .5f);
            accel += pull * (input.AirPitch * gain);
        }

        // 球の初期めり込みは最深点から解消する。
        float left = dt;
        // 吸着中も路面を飛び越さないよう、移動全体を球で掃引する。
        v += accel * (dt * .5f);
        for (int step = 0; step < 8 && left > 0; step++)
        {
            if (world.TryGetSphereOverlap(p, cfg.Radius, CollisionMask3D.Wall, out var deep))
            {
                impact ??= dt - left;
                wallFaceId ??= deep.Surface.FaceId;
                var resolved = SphereSlide3D.Step(p, v, left, Skin, deep, null);
                (p, v, left) = (resolved.Position, resolved.Velocity, resolved.RemainingTime);
                continue;
            }
            // 掃引は開始時の重なりを返さないので、吸着している路面の表側だけを先に押し戻す。
            if (contact is { } support)
            {
                queryFaceId = support.FaceId;
                queryPosition = p;
                queryUp = support.Normal;
                if (world.TryGetSphereOverlap(p, cfg.Radius, CollisionMask3D.Road, acceptRoadOverlap, out var road))
                {
                    var resolved = SphereSlide3D.Step(p, v, left, Skin, road, null);
                    (p, v, left) = (resolved.Position, resolved.Velocity, resolved.RemainingTime);
                }
            }
            var end = p + v * left;
            if (end == p || !world.TrySweepSphere(p, end, cfg.Radius, CollisionMask3D.Solid, out var hit))
            {
                var resolved = SphereSlide3D.Step(p, v, left, Skin, null, null);
                (p, v, left) = (resolved.Position, resolved.Velocity, resolved.RemainingTime);
                break;
            }
            var h = hit.Surface;
            if (h.Layer == CollisionMask3D.Wall) wallFaceId ??= h.FaceId;
            var swept = SphereSlide3D.Step(p, v, left, Skin, null, hit);
            left = swept.RemainingTime;
            impact ??= dt - left;
            p = swept.Position;
            bool approach = Vector3.Dot(v, h.GeometricNormal) < 0 && Vector3.Dot(hit.Normal, h.GeometricNormal) > .5f;
            float incomingSpeedSquared = v.LengthSquared();
            v = swept.Velocity;
            if (contact == null && h.Layer == CollisionMask3D.Road && approach && release == HoverRelease3D.None &&
                CanAttachTo(h, withinField) &&
                Probe(p, h.SurfaceNormal, h.FaceId, cfg.Radius, out var land) && land.Height <= cfg.ReleaseHeight)
            {
                required = Math.Max(0, -Force(land, p, v, attachedBase));
                available = world.Course.Materials[land.MaterialId].AdhesionMax * cfg.ReattachRatio;
                if (required <= available)
                {
                    // 路面への再吸着が成立した瞬間だけ、横滑りを保って合成速度を復元します。
                    if (cfg.CarryLandingSpeed)
                    {
                        var forward = Heading(f, hit.Normal);
                        float along = Vector3.Dot(v, forward);
                        float lostSquared = MathF.Max(0, incomingSpeedSquared - v.LengthSquared());
                        if (along >= 0) v += forward * (MathF.Sqrt(along * along + lostSquared) - along);
                    }
                    landed = true;
                    contact = land;
                    accel = attachedBase;
                }
            }
        }
        v += accel * (dt * .5f);
        if (contact is { } prev)
        {
            if (!Probe(p, prev.Normal, prev.FaceId, prev.Height, out var cur))
                release = HoverRelease3D.NoSurface;
            else if (cur.Height > cfg.ReleaseHeight) release = HoverRelease3D.TooHigh;
            else
            {
                contact = cur;
                var axis = Vector3.Cross(up, cur.Normal);
                if (axis.LengthSquared() > 1e-10f)
                    f = Vector3.Transform(f, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),
                        MathF.Atan2(axis.Length(), Vector3.Dot(up, cur.Normal))));
                up = cur.Normal;
            }
            if (release != HoverRelease3D.None) contact = null;
        }
        if (contact is { } tracked) fieldGuide = tracked;
        state = new() { Tick = s.Tick + 1, Position = p, Velocity = v, Contact = contact,
            Orientation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, Heading(f, up), up))) };
        return new() { Release = release, Landed = landed, RequiredAdhesion = required, AvailableAdhesion = available,
            FirstImpactSeconds = impact, FirstWallFaceId = wallFaceId, IterationLimitReached = left > 0 };
    }
}
