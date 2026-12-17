#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>固体との交差を調べる対象。センサーの通過は別の照会で取得する。</summary>
[Flags]
public enum CollisionMask3D
{
    /// <summary>何とも交差しない。</summary>
    None = 0,
    /// <summary>外周・内周・一般路面。</summary>
    Road = 1,
    /// <summary>壁などの障害物。</summary>
    Wall = 2,
    /// <summary>路面と壁の両方。カメラ遮蔽や車体の移動に使う。</summary>
    Solid = Road | Wall
}

/// <summary>交差した三角形と接触位置。照会に成功した場合だけ読む。</summary>
/// <remarks>座標・法線はワールド空間。面の向きは頂点順で決まり、視線や重力に合わせて反転しない。</remarks>
public readonly struct SurfaceContact3D
{
    /// <summary>コース内の面配列の添字。0始まり。再出力後の同一性は保証しない。</summary>
    public int FaceId { get; internal init; }
    /// <summary>区間ID。立体交差で以前の区間や隣接先との連続性を調べる。</summary>
    public string SegmentId { get; internal init; }
    /// <summary>材質ID。横グリップや吸着上限の取得に使う。</summary>
    public string MaterialId { get; internal init; }
    /// <summary>判定対象の種別。路面または壁のいずれか一方。</summary>
    public CollisionMask3D Layer { get; internal init; }
    /// <summary>三角形上の接触点（m）。球の中心ではない。</summary>
    public Vector3 Point { get; internal init; }
    /// <summary>面の表向きの単位法線。路面では走行可能側を指す。</summary>
    public Vector3 GeometricNormal { get; internal init; }
    /// <summary>追従用の単位法線。同じ側の連続した路面だけで補間する。壁では幾何法線に等しい。</summary>
    public Vector3 SurfaceNormal { get; internal init; }
}

/// <summary>レイと固体の交点。方向に沿って測った距離を持つ。</summary>
public readonly struct RayHit3D
{
    /// <summary>交差した面と接触点。</summary>
    public SurfaceContact3D Surface { get; internal init; }
    /// <summary>始点から接触点までの距離（m）。</summary>
    public float Distance { get; internal init; }
}

/// <summary>移動する球が最初に固体に触れた時点の情報。衝突応答は行わない。</summary>
public readonly struct SweepHit3D
{
    /// <summary>接触した面と接触点。</summary>
    public SurfaceContact3D Surface { get; internal init; }
    /// <summary>移動区間での接触割合。始点は0、終点は1。等速なら経過秒はこの値と刻み秒の積。</summary>
    public float Fraction { get; internal init; }
    /// <summary>始点から接触時の球中心までの移動距離（m）。</summary>
    public float Distance { get; internal init; }
    /// <summary>接触時の球中心（m）。</summary>
    public Vector3 Center { get; internal init; }
    /// <summary>接触点から中心へ向く単位法線。辺・頂点では面法線とは限らない。速度応答にはこちらを使う。</summary>
    public Vector3 Normal { get; internal init; }
}

/// <summary>球が三角形へ入り込んだ深さと、単一面からの押し戻し方向。</summary>
public readonly struct OverlapHit3D
{
    /// <summary>重なった面。接触点は球中心に最も近い三角形上の点。</summary>
    public SurfaceContact3D Surface { get; internal init; }
    /// <summary>押し戻す単位方向。中心と接触点が一致した場合は面の表向き。</summary>
    public Vector3 Normal { get; internal init; }
    /// <summary>この面単独に対する正の侵入深度（m）。多面接触では補正後に再照会する。</summary>
    public float Depth { get; internal init; }
}

/// <summary>車体の基準点がセンサー面を通り抜けた記録。物理的に押し戻さない。</summary>
public readonly struct SensorCrossing3D
{
    /// <summary>センサー面の添字。ゲートとしてまとめる場合はゲーム側で対応付ける。</summary>
    public int FaceId { get; internal init; }
    /// <summary>通過した区間ID。</summary>
    public string SegmentId { get; internal init; }
    /// <summary>交点のワールド座標（m）。</summary>
    public Vector3 Point { get; internal init; }
    /// <summary>始点を除外し、終点を含む通過割合。区間を連結しても境界を二重計上しない。</summary>
    public float Fraction { get; internal init; }
    /// <summary>面の法線に沿う通過なら真。頂点順を制作者が定義し、周回順はゲーム側で判断する。</summary>
    public bool IsForward { get; internal init; }
}

/// <summary>静的なコースへの衝突照会。コース読込後に一度作成し、描画や2Dキャラクターなしでも利用できる。</summary>
/// <remarks>
/// シーンが保持する読み取り専用の検索用データ。照会で機体を移動したり、効果を発動したりしない。
/// 座標と距離はワールド空間のm。固体は両面を検出し、着地する側の判定には幾何法線を使う。
/// 等距離なら小さい面IDを優先する。非ヒット時の out 値は既定値なので参照しない。
/// </remarks>
public sealed class CollisionWorld3D
{
    /// <summary>コースから静的な検索用データを構成する。</summary>
    /// <param name="course">検証済みのコース。</param>
    internal CollisionWorld3D(Course3D course)
    {
        this.course = course ?? throw new ArgumentNullException(nameof(course));
        triangles = new Triangle[course.Faces.Count];
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        for (int i = 0; i < triangles.Length; ++i)
        {
            var face = course.Faces[i];
            Vector3 Vertex(int j) => course.Vertices[face.Indices[j]];
            triangles[i] = new Triangle(i, Vertex(0), Vertex(1), Vertex(2),
                Smooth(i, 0), Smooth(i, 1), Smooth(i, 2));
        }
        if (triangles.Length > 0) Build(0, triangles.Length);

        // 同じ頂点を含む共有辺でつながった、同じ側・接続済みの面だけを面積加重。
        Vector3 Smooth(int id, int corner)
        {
            var face = course.Faces[id];
            if (face.Layer != CollisionMask3D.Road) return face.Normal;
            int vertex = face.Indices[corner];
            visited.Clear();
            visited.Add(id);
            stack.Push(id);
            Vector3 normal = Vector3.Zero;
            while (stack.TryPop(out var current))
            {
                var f = course.Faces[current];
                var vertices = course.Vertices;
                var a = vertices[f.Indices[0]];
                normal += Vector3.Cross(vertices[f.Indices[1]] - a, vertices[f.Indices[2]] - a);
                foreach (int j in f.AdjacentFaceIds)
                {
                    var other = course.Faces[j];
                    if (other.Side != face.Side || other.Layer != face.Layer ||
                        !other.Indices.Contains(vertex) || Vector3.Dot(f.Normal, other.Normal) <= 0) continue;
                    var segment = course.Segments[f.SegmentId];
                    if (other.SegmentId != f.SegmentId && !segment.NextIds.Contains(other.SegmentId) &&
                        !segment.PreviousIds.Contains(other.SegmentId)) continue;
                    if (visited.Add(j)) stack.Push(j);
                }
            }
            return UnitOr(normal, face.Normal);
        }
    }

    /// <summary>指定した距離までの最も近い交点を求める。上下に複数の道がある場合は全候補の照会を使う。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">レイの向き。長さ1のベクトル。</param>
    /// <param name="maxDistance">最大距離（m）。0以上。終点を含む。</param>
    /// <param name="mask">対象となる固体。Noneなら常に非ヒット。</param>
    /// <param name="hit">成功時の交点。失敗時は既定値。</param>
    /// <returns>対象に交差すれば真。</returns>
    /// <exception cref="ArgumentException">座標が非有限、方向が単位長でない、またはマスクに未知のビットがある。</exception>
    /// <exception cref="ArgumentOutOfRangeException">最大距離が負または非有限。</exception>
    public bool TryRaycast(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask, out RayHit3D hit)
    {
        RayHit3D result = default;
        bool found = RaycastAll(origin, direction, maxDistance, mask,
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref result, 1)) > 0;
        hit = result;
        return found;
    }

    /// <summary>レイに交差する全候補を距離、面IDの順で取得する。接続区間の選別は呼び出し側で行う。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">単位方向。</param>
    /// <param name="maxDistance">終点を含む非負の最大距離（m）。</param>
    /// <param name="mask">対象となる固体。</param>
    /// <param name="results">先頭から格納する呼び出し側の領域。空の場合は件数だけを求める。</param>
    /// <returns>格納前の総件数。領域長を超えたら領域を広げて再照会する。実際の格納数は総件数と領域長の小さい方。</returns>
    /// <exception cref="ArgumentException">座標・方向・マスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">最大距離が負または非有限。</exception>
    public int RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask, Span<RayHit3D> results)
        => RaycastAllCore(origin, direction, maxDistance, mask, null, results);


    /// <summary>条件に合う面の中から、レイに最も近い交差を取得します。同距離では最小の面 ID を選びます。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">単位方向。</param>
    /// <param name="maxDistance">終点を含む最大距離（m）。</param>
    /// <param name="mask">対象となる衝突レイヤー。</param>
    /// <param name="accept">採用する接触面を true で返す条件。</param>
    /// <param name="hit">最も近い交差。失敗時は既定値。</param>
    /// <returns>条件に合う面と交差したら true。</returns>
    /// <remarks>条件は実際に交差した対象面だけに適用します。条件が投げた例外はそのまま伝播します。</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="accept"/> が null。</exception>
    public bool TryRaycast(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask,
        Predicate<SurfaceContact3D> accept, out RayHit3D hit)
    {
        RayHit3D result = default;
        bool found = RaycastAll(origin, direction, maxDistance, mask, accept,
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref result, 1)) > 0;
        hit = result;
        return found;
    }

    /// <summary>条件に合う面だけを距離、面 ID の順で取得します。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">単位方向。</param>
    /// <param name="maxDistance">終点を含む最大距離（m）。</param>
    /// <param name="mask">対象となる衝突レイヤー。</param>
    /// <param name="accept">採用する接触面を true で返す条件。評価順は未定義。</param>
    /// <param name="results">格納先。空の場合は件数のみ返します。</param>
    /// <returns>格納先の長さによらず、条件に合った全件数。</returns>
    /// <remarks>条件は狭域判定で実際に接触した対象面だけに適用します。条件が投げた例外はそのまま伝播します。</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="accept"/> が null。</exception>
    public int RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask,
        Predicate<SurfaceContact3D> accept, Span<RayHit3D> results)
    {
        ArgumentNullException.ThrowIfNull(accept);
        return RaycastAllCore(origin, direction, maxDistance, mask, accept, results);
    }

    private int RaycastAllCore(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask,
        Predicate<SurfaceContact3D>? accept, Span<RayHit3D> results)
    {
        Validate(origin, mask);
        Validate(direction, mask);
        if (MathF.Abs(direction.LengthSquared() - 1) > 0.0001f) throw new ArgumentException("単位方向が必要です。", nameof(direction));
        if (!(maxDistance >= 0 && float.IsFinite(maxDistance))) throw new ArgumentOutOfRangeException(nameof(maxDistance));
        var query = new Query(this, origin, origin + direction * maxDistance, 0);
        int count = 0;
        while (query.Next(out var t))
        {
            var f = course.Faces[t.Id];
            if ((mask & f.Layer) == 0 || !Intersect(t, f.Normal, origin, direction, maxDistance, out float d)) continue;
            var item = new RayHit3D { Surface = Contact(t, origin + direction * d), Distance = d };
            if (accept != null && !accept(item.Surface)) continue;
            Insert(results, count++, item, static (a,b) => Less(a.Distance, a.Surface.FaceId, b.Distance, b.Surface.FaceId));
        }
        return count;
    }

    /// <summary>球を直線移動させ、面・辺・頂点のうち最も早い接触を求める。</summary>
    /// <remarks>初期のめり込みは先に OverlapSphere で解消する。移動ゼロは非ヒット。開始時の接触は進入方向だけ検出する。</remarks>
    /// <param name="from">始点の球中心（m）。</param>
    /// <param name="to">移動先の球中心（m）。終点を含む。</param>
    /// <param name="radius">正の球半径（m）。</param>
    /// <param name="mask">対象となる固体。センサーは含まない。</param>
    /// <param name="hit">成功時の最初の接触。失敗時は既定値。</param>
    /// <returns>移動中に対象と接触すれば真。</returns>
    /// <exception cref="ArgumentException">座標が非有限、またはマスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">半径が正の有限値でない。</exception>
    public bool TrySweepSphere(Vector3 from, Vector3 to, float radius, CollisionMask3D mask, out SweepHit3D hit)
        => TrySweepSphereCore(from, to, radius, mask, null, out hit);

    /// <summary>対象面を選別し、通過中の最初の有効な接触を返します。開始時の深い重なりは別途調べてください。</summary>
    /// <param name="from">開始時の球中心。</param>
    /// <param name="to">移動先の球中心。</param>
    /// <param name="radius">球の半径。</param>
    /// <param name="mask">対象レイヤー。</param>
    /// <param name="accept">採用する面の判定。除外された面は後方の候補を遮りません。</param>
    /// <param name="hit">最初の有効な接触。</param>
    /// <returns>有効な接触があれば真。</returns>
    public bool TrySweepSphere(Vector3 from, Vector3 to, float radius, CollisionMask3D mask,
        Predicate<SurfaceContact3D> accept, out SweepHit3D hit)
    {
        ArgumentNullException.ThrowIfNull(accept);
        return TrySweepSphereCore(from, to, radius, mask, accept, out hit);
    }

    private bool TrySweepSphereCore(Vector3 from, Vector3 to, float radius, CollisionMask3D mask,
        Predicate<SurfaceContact3D>? accept, out SweepHit3D hit)
    {
        Validate(from, mask);
        Validate(to, mask);
        Radius(radius);
        hit = default;
        if (to == from) return false;
        var query = new Query(this, from, to, radius);
        Vector3 v = to - from;
        float best = float.PositiveInfinity;
        while (query.Next(out var t))
        {
            var face = course.Faces[t.Id];
            if ((mask & face.Layer) == 0) continue;
            if (!Sweep(t, face.Normal, from, v, radius, out var time, out var point)) continue;
            if (!Less(time, t.Id, best, hit.Surface.FaceId)) continue;
            var surface = Contact(t, point);
            if (accept != null && !accept(surface)) continue;
            best = time;
            Vector3 center = from + v * time;
            hit = new SweepHit3D { Surface = surface, Center = center, Fraction = time,
                Distance = time * v.Length(), Normal = UnitOr(center - point, face.Normal) };
        }
        return float.IsFinite(best);
    }

    /// <summary>静止した球にめり込む面を侵入深度の降順、同値なら面IDの昇順で取得する。接するだけなら含めない。</summary>
    /// <param name="center">球の中心（m）。</param>
    /// <param name="radius">正の球半径（m）。</param>
    /// <param name="mask">対象となる固体。</param>
    /// <param name="results">先頭から格納する領域。空の場合は件数だけを求める。</param>
    /// <returns>全件数。領域長を超えたら領域を広げて再照会する。実際の格納数は総件数と領域長の小さい方。</returns>
    /// <exception cref="ArgumentException">座標が非有限、またはマスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">半径が正の有限値でない。</exception>
    public int OverlapSphere(Vector3 center, float radius, CollisionMask3D mask, Span<OverlapHit3D> results)
        => OverlapSphereCore(center, radius, mask, null, results);

    /// <summary>条件に合う重なりを深い順、同じ深さでは面 ID 順で取得します。接するだけの面は含みません。</summary>
    /// <param name="center">球の中心（m）。</param>
    /// <param name="radius">球の半径（m）。</param>
    /// <param name="mask">対象となる衝突レイヤー。</param>
    /// <param name="accept">採用する接触面を true で返す条件。評価順は未定義。</param>
    /// <param name="results">格納先。空の場合は件数のみ返します。</param>
    /// <returns>格納先の長さによらず、条件に合った全件数。</returns>
    /// <remarks>条件は狭域判定で実際に接触した対象面だけに適用します。条件が投げた例外はそのまま伝播します。</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="accept"/> が null。</exception>
    public int OverlapSphere(Vector3 center, float radius, CollisionMask3D mask, Predicate<SurfaceContact3D> accept,
        Span<OverlapHit3D> results)
    {
        ArgumentNullException.ThrowIfNull(accept);
        return OverlapSphereCore(center, radius, mask, accept, results);
    }

    /// <summary>球と最も深く重なる面を取得します。同じ深さでは面 ID が最小の面を選びます。</summary>
    /// <param name="center">球の中心（m）。</param>
    /// <param name="radius">球の半径（m）。</param>
    /// <param name="mask">対象となる衝突レイヤー。</param>
    /// <param name="hit">最も深い重なり。失敗時は既定値。</param>
    /// <returns>接するだけでなく重なる面があれば true。</returns>
    public bool TryGetSphereOverlap(Vector3 center, float radius, CollisionMask3D mask, out OverlapHit3D hit)
        => TryGetSphereOverlapCore(center, radius, mask, null, out hit);

    /// <summary>条件に合う面の中から、球と最も深く重なる面を取得します。</summary>
    /// <param name="center">球の中心（m）。</param>
    /// <param name="radius">球の半径（m）。</param>
    /// <param name="mask">対象となる衝突レイヤー。</param>
    /// <param name="accept">採用する接触面を true で返す条件。</param>
    /// <param name="hit">最も深い重なり。同じ深さでは最小の面 ID。失敗時は既定値。</param>
    /// <returns>接するだけでなく重なる面があれば true。</returns>
    /// <remarks>条件は狭域判定で実際に接触した対象面だけに適用します。条件が投げた例外はそのまま伝播します。</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="accept"/> が null。</exception>
    public bool TryGetSphereOverlap(Vector3 center, float radius, CollisionMask3D mask,
        Predicate<SurfaceContact3D> accept, out OverlapHit3D hit)
    {
        ArgumentNullException.ThrowIfNull(accept);
        return TryGetSphereOverlapCore(center, radius, mask, accept, out hit);
    }

    private bool TryGetSphereOverlapCore(Vector3 center, float radius, CollisionMask3D mask,
        Predicate<SurfaceContact3D>? accept, out OverlapHit3D hit)
    {
        OverlapHit3D result = default;
        bool found = OverlapSphereCore(center, radius, mask, accept,
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref result, 1)) > 0;
        hit = result;
        return found;
    }

    /// <summary>球と重なる面があれば、最初の一致で探索を終了します。接するだけの面は含みません。</summary>
    /// <param name="center">球の中心。</param>
    /// <param name="radius">球の半径。</param>
    /// <param name="mask">対象レイヤー。</param>
    /// <returns>重なる面があれば真。</returns>
    public bool AnyOverlapSphere(Vector3 center, float radius, CollisionMask3D mask)
        => OverlapSphereCore(center, radius, mask, null, Span<OverlapHit3D>.Empty, stopAtFirst: true) != 0;

    private int OverlapSphereCore(Vector3 center, float radius, CollisionMask3D mask,
        Predicate<SurfaceContact3D>? accept, Span<OverlapHit3D> results, bool stopAtFirst = false)
    {
        Validate(center, mask);
        Radius(radius);
        var query = new Query(this, center, center, radius);
        int count = 0;
        while (query.Next(out var t))
        {
            var face = course.Faces[t.Id];
            if ((mask & face.Layer) == 0) continue;
            var point = Closest(t, face.Normal, center);
            var delta = center - point;
            float depth = radius - delta.Length();
            if (depth <= 0) continue;
            if (stopAtFirst) return 1;
            var item = new OverlapHit3D { Surface = Contact(t, point), Depth = depth, Normal = UnitOr(delta, face.Normal) };
            if (accept != null && !accept(item.Surface)) continue;
            Insert(results, count++, item, static (a,b) => Less(-a.Depth, a.Surface.FaceId, -b.Depth, b.Surface.FaceId));
        }
        return count;
    }

    /// <summary>実際に進んだ線分を横切るセンサー面を通過順、同時なら面ID順で列挙する。面上に沿う移動は含めない。</summary>
    /// <param name="from">線分の始点（m）。始点は含めない。</param>
    /// <param name="to">線分の終点（m）。終点は含める。</param>
    /// <param name="results">先頭から格納する領域。空の場合は件数だけを求める。</param>
    /// <returns>全通過面数。実際の格納数は総件数と領域長の小さい方。不足時は領域を広げて再照会する。</returns>
    /// <exception cref="ArgumentException">いずれかの座標が非有限。</exception>
    public int QuerySensors(Vector3 from, Vector3 to, Span<SensorCrossing3D> results)
    {
        Validate(from, CollisionMask3D.None);
        Validate(to, CollisionMask3D.None);
        var query = new Query(this, from, to, 0);
        int count = 0;
        while (query.Next(out var t))
        {
            var f = course.Faces[t.Id];
            if (f.Layer != CollisionMask3D.None || !Intersect(t, f.Normal, from, to - from, 1, out var d) || d <= 0) continue;
            var item = new SensorCrossing3D { FaceId = t.Id, SegmentId = f.SegmentId, Fraction = d,
                Point = from + (to - from) * d, IsForward = Vector3.Dot(to - from, f.Normal) > 0 };
            Insert(results, count++, item, static (a,b) => Less(a.Fraction, a.FaceId, b.Fraction, b.FaceId));
        }
        return count;
    }

    private readonly Course3D course;
    internal Course3D Course => course;
    private readonly Triangle[] triangles;
    private readonly List<Node> nodes = new();
    private readonly record struct Triangle(int Id, Vector3 A, Vector3 B, Vector3 C, Vector3 NA, Vector3 NB, Vector3 NC);
    private readonly record struct Node(BoundingBox Box, int Skip, int First, int End);

    // 深さ優先順に格納。非交差なら Skip で子孫全体を飛ばす。
    private void Build(int first, int end)
    {
        int index = nodes.Count;
        nodes.Add(default);
        var min = triangles[first].A;
        var max = min;
        for (int i = first; i < end; i++)
        {
            var t = triangles[i];
            min = Vector3.Min(min, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            max = Vector3.Max(max, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        }
        int count = end - first;
        if (count > 6)
        {
            var size = max - min;
            Vector3 axis = size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX :
                size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;
            float Key(Triangle t) => Vector3.Dot(t.A + t.B + t.C, axis);
            Array.Sort(triangles, first, count, Comparer<Triangle>.Create((a,b) => Key(a).CompareTo(Key(b))));
            Build(first, first + count / 2);
            Build(first + count / 2, end);
        }
        nodes[index] = new Node(new BoundingBox(min, max), nodes.Count, first, count > 6 ? first : end);
    }

    private struct Query
    {
        private readonly CollisionWorld3D world;
        private readonly BoundingBox box;
        private int node, next, end;

        public Query(CollisionWorld3D world, Vector3 from, Vector3 to, float radius)
        {
            this.world = world;
            var padding = new Vector3(radius + 1e-5f);
            box = new BoundingBox(Vector3.Min(from, to) - padding, Vector3.Max(from, to) + padding);
            node = next = end = 0;
        }

        public bool Next(out Triangle triangle)
        {
            while (next >= end)
            {
                if (node >= world.nodes.Count) { triangle = default; return false; }
                var n = world.nodes[node++];
                if (!box.Intersects(n.Box)) { node = n.Skip; continue; }
                next = n.First;
                end = n.End;
            }
            triangle = world.triangles[next++];
            return true;
        }
    }

    private static void Validate(Vector3 p, CollisionMask3D mask)
    {
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
            throw new ArgumentException("有限の座標が必要です。");
        if ((mask & ~CollisionMask3D.Solid) != 0) throw new ArgumentException("不明な判定層です。", nameof(mask));
    }

    private static void Radius(float radius)
    {
        if (radius <= 0 || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
    }

    private static Vector3 UnitOr(Vector3 value, Vector3 fallback)
        => value.LengthSquared() > 0 ? Vector3.Normalize(value) : fallback;

    private static bool Less(float x, int i, float y, int j) => x < y || (x == y && i < j);

    // 格納領域が小さい場合にも、先頭から順に入る分だけ残す。
    private static void Insert<T>(Span<T> results, int count, T item, Func<T,T,bool> before)
    {
        int i = Math.Min(count, results.Length);
        while (i > 0 && before(item, results[i - 1]))
        {
            if (i < results.Length) results[i] = results[i - 1];
            --i;
        }
        if (i < results.Length) results[i] = item;
    }

    private SurfaceContact3D Contact(Triangle t, Vector3 p)
    {
        var f = course.Faces[t.Id];
        var n = f.Normal;
        var smooth = n;
        if (f.Layer == CollisionMask3D.Road)
        {
            float wa = Vector3.Dot(Vector3.Cross(t.B - p, t.C - p), n);
            float wb = Vector3.Dot(Vector3.Cross(t.C - p, t.A - p), n);
            float wc = Vector3.Dot(Vector3.Cross(t.A - p, t.B - p), n);
            smooth = UnitOr(wa * t.NA + wb * t.NB + wc * t.NC, n);
        }
        return new SurfaceContact3D { FaceId = t.Id, Layer = f.Layer, SegmentId = f.SegmentId,
            MaterialId = f.MaterialId, Point = p, GeometricNormal = n, SurfaceNormal = smooth };
    }

    private static bool Inside(Triangle t, Vector3 n, Vector3 p)
        => Vector3.Dot(Vector3.Cross(t.B - t.A, p - t.A), n) >= 0 &&
           Vector3.Dot(Vector3.Cross(t.C - t.B, p - t.B), n) >= 0 &&
           Vector3.Dot(Vector3.Cross(t.A - t.C, p - t.C), n) >= 0;

    private static bool Intersect(Triangle t, Vector3 n, Vector3 p, Vector3 v, float max, out float d)
    {
        float dot = Vector3.Dot(v, n);
        d = dot == 0 ? -1 : Vector3.Dot(t.A - p, n) / dot;
        return d >= 0 && d <= max && Inside(t, n, p + v * d);
    }

    private static Vector3 Closest(Triangle t, Vector3 n, Vector3 p)
    {
        var foot = p - n * Vector3.Dot(p - t.A, n);
        if (Inside(t, n, foot)) return foot;
        var a = OnEdge(t.A, t.B, p);
        var b = OnEdge(t.B, t.C, p);
        var c = OnEdge(t.C, t.A, p);
        if (Vector3.DistanceSquared(p, b) < Vector3.DistanceSquared(p, a)) a = b;
        return Vector3.DistanceSquared(p, c) < Vector3.DistanceSquared(p, a) ? c : a;

        static Vector3 OnEdge(Vector3 a, Vector3 b, Vector3 p)
        {
            var e = b - a;
            return a + e * Math.Clamp(Vector3.Dot(p - a, e) / e.LengthSquared(), 0, 1);
        }
    }

    // 三角形を半径 r で膨らませ、両側の平面・辺の円柱・頂点球との進入時刻を比較。
    private static bool Sweep(Triangle t, Vector3 n, Vector3 p, Vector3 v, float r, out float time, out Vector3 point)
    {
        time = float.PositiveInfinity;
        point = Closest(t, n, p);
        var delta = p - point;
        float distance = delta.Length();
        if (distance <= r)
        {
            if (distance < r - r * 1e-6f || Vector3.Dot(delta, v) >= 0) return false;
            time = 0;
            return true;
        }
        float speed = Vector3.Dot(v, n);
        if (speed != 0)
        {
            float offset = speed < 0 ? r : -r;
            float d = (offset - Vector3.Dot(p - t.A, n)) / speed;
            if (d >= 0 && d <= 1)
            {
                var q = p + d * v - offset * n;
                if (Inside(t, n, q)) { time = d; point = q; return true; }
            }
        }

        float best = float.PositiveInfinity;
        var result = Vector3.Zero;
        Edge(t.A, t.B);
        Edge(t.B, t.C);
        Edge(t.C, t.A);
        time = best;
        point = result;
        return best <= 1;

        void Edge(Vector3 a, Vector3 b)
        {
            var u = p - a;
            var e = b - a;
            float d = Entry(u, v, r);
            if (d < best) { best = d; result = a; }
            float s = Vector3.Dot(u, e) / e.LengthSquared();
            float rate = Vector3.Dot(v, e) / e.LengthSquared();
            d = Entry(u - s * e, v - rate * e, r);
            if (d >= best) return;
            float along = s + rate * d;
            if (along >= 0 && along <= 1) { best = d; result = a + along * e; }
        }
    }

    private static float Entry(Vector3 u, Vector3 v, float radius)
    {
        static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
        double a = Dot(v, v), b = Dot(u, v), c = Dot(u, u) - (double)radius * radius;
        double disc = b * b - a * c;
        if (b >= 0 || c < 0 || disc < 0) return float.PositiveInfinity;
        return (float)(c / (Math.Sqrt(disc) - b));
    }
}

