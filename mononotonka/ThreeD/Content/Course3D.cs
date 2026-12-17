#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>描画モデルから独立した、検証済みの読み取り専用コースデータです。</summary>
/// <remarks>座標は右手系、上は +Y、初期前方は −Z、距離は m。ID は種別内で一意で、大文字と小文字を区別します。</remarks>
public sealed class Course3D
{
    /// <summary>読み込み専用のデータを保持し、外部には変更できない形で公開します。</summary>
    internal Course3D(string id,
        Dictionary<string, RoadMaterial3D> materials,
        Dictionary<string, CourseSegment3D> segments,
        Vector3[] vertices,
        CourseFace3D[] faces)
    {
        Id = id;
        Materials = materials.AsReadOnly();
        Segments = segments.AsReadOnly();
        Vertices = Array.AsReadOnly(vertices);
        Faces = Array.AsReadOnly(faces);
    }

    /// <summary>読み込んだ形式のバージョンです。初版は 1 です。</summary>
    public int Version => 1;

    /// <summary>コースを識別する空でない文字列です。</summary>
    public string Id { get; }

    /// <summary>材質 ID から横滑りと吸着の設定を参照します。</summary>
    public IReadOnlyDictionary<string, RoadMaterial3D> Materials { get; }

    /// <summary>区間 ID から中心線と進行上の接続先を参照します。</summary>
    public IReadOnlyDictionary<string, CourseSegment3D> Segments { get; }

    /// <summary>判定用のワールド座標配列です。配列内の添字を頂点番号とします。</summary>
    public IReadOnlyList<Vector3> Vertices { get; }

    /// <summary>判定面の一覧です。面 ID は元の faces 配列の 0 始まりの添字で、再出力後の同一性は保証しません。</summary>
    public IReadOnlyList<CourseFace3D> Faces { get; }

    /// <summary>course.json を読み、全参照・面の向き・数値範囲を検証し、逆接続と面の隣接情報を構築します。</summary>
    /// <param name="json">現在位置から末尾まで UTF-8 JSON を含む読み取り可能なストリーム。成功・失敗を問わず呼び出し側が閉じます。</param>
    /// <returns>検証に成功した新しいコース。元のストリームや描画デバイスへの参照を保持しません。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> が null です。</exception>
    /// <exception cref="ArgumentException">ストリームを読み取れません。</exception>
    /// <exception cref="IOException">読み取り中に入出力エラーが起きました。</exception>
    /// <exception cref="InvalidDataException">JSON が不正、版が未対応、または重複 ID、参照切れ、非有限値、縮退面などがあります。診断に判明したコース ID と該当箇所を含めます。</exception>
    public static Course3D Load(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (!json.CanRead) throw new ArgumentException("読み取り可能なストリームが必要です。", nameof(json));
        string id = "course.json";
        string path = "$";
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            id = ReadId(root.GetProperty("id"));
            path = "version";
            if (root.GetProperty(path).GetInt32() != 1) throw new FormatException("未対応のバージョンです。");

            var materials = new Dictionary<string, RoadMaterial3D>(StringComparer.Ordinal);
            path = "materials";
            foreach (var item in root.GetProperty(path).EnumerateArray())
            {
                path = $"materials[{materials.Count}]";
                var key = ReadId(item.GetProperty("id"));
                float grip = Number(item.GetProperty("lateralGrip"));
                float adhesion = Number(item.GetProperty("adhesionMax"));
                if (grip < 0 || adhesion < 0) throw new FormatException("材質の係数は 0 以上にしてください。");
                if (!materials.TryAdd(key, new RoadMaterial3D(key, grip, adhesion)))
                    throw new FormatException($"材質 ID {key} が重複しています。");
            }

            var segments = new Dictionary<string, CourseSegment3D>(StringComparer.Ordinal);
            var previous = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            path = "segments";
            foreach (var item in root.GetProperty(path).EnumerateArray())
            {
                path = $"segments[{segments.Count}]";
                var key = ReadId(item.GetProperty("id"));
                if (!previous.TryAdd(key, new List<string>())) throw new FormatException($"区間 ID {key} が重複しています。");
                Vector3[] center = Vectors(item.GetProperty("center"));
                Vector3[] up = Vectors(item.GetProperty("up"));
                CheckFrame(center, up);
                var next = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var link in item.GetProperty("next").EnumerateArray())
                {
                    string target = ReadId(link);
                    if (!seen.Add(target)) throw new FormatException($"next の {target} が重複しています。");
                    next.Add(target);
                }
                segments.Add(key, new CourseSegment3D(key, center, up, next.ToArray(), previous[key]));
            }

            // 全区間が揃ってから逆引きを埋めるので、前方参照・分岐・周回を区別せずに扱えます。
            foreach (var segment in segments.Values)
            {
                path = $"segments[{segment.Id}].next";
                foreach (string target in segment.NextIds)
                {
                    if (!previous.TryGetValue(target, out var links)) throw new FormatException($"区間 {target} がありません。");
                    links.Add(segment.Id);
                }
            }

            path = "vertices";
            Vector3[] vertices = Vectors(root.GetProperty(path));
            path = "faces";
            var source = root.GetProperty(path);
            var faces = new CourseFace3D[source.GetArrayLength()];
            var neighbors = new List<int>[faces.Length];
            var edges = new Dictionary<(int, int), List<(int Id, bool Forward)>>();
            int faceIndex = 0;
            foreach (var item in source.EnumerateArray())
            {
                int i = faceIndex++;
                path = $"faces[{i}]";
                string segmentId = ReadId(item.GetProperty("segmentId"));
                string materialId = ReadId(item.GetProperty("materialId"));
                if (!segments.TryGetValue(segmentId, out var segment)) throw new FormatException($"segmentId {segmentId} がありません。");
                if (!materials.ContainsKey(materialId)) throw new FormatException($"materialId {materialId} がありません。");
                CollisionMask3D layer = item.GetProperty("layer").GetString() switch
                {
                    "road" => CollisionMask3D.Road,
                    "wall" => CollisionMask3D.Wall,
                    "sensor" => CollisionMask3D.None,
                    _ => throw new FormatException("layer は road / wall / sensor のみです。")
                };
                RoadSide3D? side = null;
                if (layer == CollisionMask3D.Road)
                    side = item.GetProperty("side").GetString() switch
                    {
                        "flat" => RoadSide3D.Flat,
                        "outside" => RoadSide3D.Outside,
                        "inside" => RoadSide3D.Inside,
                        _ => throw new FormatException("side は flat / outside / inside のみです。")
                    };
                else if (item.TryGetProperty("side", out _)) throw new FormatException("路面以外では side を省略してください。");

                var indices = item.GetProperty("indices");
                if (indices.GetArrayLength() != 3) throw new FormatException("indices は 3 個必要です。");
                var ix = new int[3];
                for (int j = 0; j < 3; j++)
                {
                    ix[j] = indices[j].GetInt32();
                    if ((uint)ix[j] >= (uint)vertices.Length) throw new FormatException($"indices[{j}] が範囲外です。");
                }
                var a = vertices[ix[0]];
                var b = vertices[ix[1]];
                var c = vertices[ix[2]];
                var normal = Vector3.Cross(b - a, c - a);
                float length = normal.Length();
                if (length <= 0 || !float.IsFinite(length)) throw new FormatException("縮退面または計算範囲外です。");
                normal /= length;
                if (side is RoadSide3D.Outside or RoadSide3D.Inside)
                    CheckPipe(segment.Center, (a + b + c) / 3f, normal, side.Value);

                neighbors[i] = new List<int>();
                faces[i] = new CourseFace3D(ix, segmentId, materialId, layer, side, normal, neighbors[i]);
                for (int j = 0; j < 3; j++)
                {
                    int u = ix[j], v = ix[(j + 1) % 3];
                    var edge = u < v ? (u, v) : (v, u);
                    if (!edges.TryGetValue(edge, out var shared)) edges[edge] = shared = new();
                    foreach (var other in shared)
                    {
                        if (side != null && faces[other.Id].Side == side && other.Forward == (u < v))
                            throw new FormatException($"faces[{other.Id}] と共有する路面の辺の向きが不整合です。");
                        if (neighbors[i].Contains(other.Id)) continue;
                        neighbors[i].Add(other.Id);
                        neighbors[other.Id].Add(i);
                    }
                    shared.Add((i, u < v));
                }
            }
            return new Course3D(id, materials, segments, vertices, faces);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"{id}: {path} — {ex.Message}", ex);
        }
    }

    /// <summary>空白だけの ID も無効とします。前後の空白の自動補正はしません。</summary>
    private static string ReadId(JsonElement item)
    {
        var value = item.GetString();
        return string.IsNullOrWhiteSpace(value) ? throw new FormatException("空の ID は使えません。") : value;
    }

    /// <summary>単精度に変換後も有限な値のみを受け付けます。</summary>
    private static float Number(JsonElement item)
    {
        var value = item.GetSingle();
        return float.IsFinite(value) ? value : throw new FormatException("有限の数値が必要です。");
    }

    /// <summary>3 成分のベクトル列を JSON からコピーします。</summary>
    private static Vector3[] Vectors(JsonElement array)
    {
        var result = new Vector3[array.GetArrayLength()];
        int i = 0;
        foreach (var p in array.EnumerateArray())
        {
            if (p.GetArrayLength() != 3) throw new FormatException($"[{i}] の成分数は 3 にしてください。");
            result[i++] = new Vector3(Number(p[0]), Number(p[1]), Number(p[2]));
        }
        return result;
    }

    /// <summary>中心線の各線分に対して両端の上方向から断面を定義できるか検査します。</summary>
    internal static void CheckFrame(Vector3[] center, Vector3[] up)
    {
        const float unitTolerance = 1e-4f;
        if (center.Length < 2 || center.Length != up.Length) throw new FormatException("center と up は同数で 2 点以上必要です。");
        for (int i = 0; i < center.Length; i++)
        {
            if (MathF.Abs(up[i].Length() - 1) > unitTolerance) throw new FormatException($"up[{i}] は単位ベクトルにしてください。");
            if (i == 0) continue;
            var delta = center[i] - center[i - 1];
            float length = delta.Length();
            if (length <= 0 || !float.IsFinite(length)) throw new FormatException($"center[{i}] の線分長が不正です。");
            var tangent = delta / length;
            for (int j = i - 1; j <= i; j++)
                if (Vector3.Cross(tangent, up[j]).LengthSquared() < 1e-12f)
                    throw new FormatException($"up[{j}] が中心線と平行です。");
        }
    }

    /// <summary>面の重心から最も近い管軸上の点を基準に、軸方向ではなく半径方向で表裏を判定します。</summary>
    private static void CheckPipe(IReadOnlyList<Vector3> axis, Vector3 point, Vector3 normal, RoadSide3D side)
    {
        float best = float.PositiveInfinity, sign = 0;
        for (int i = 1; i < axis.Count; i++)
        {
            var delta = axis[i] - axis[i - 1];
            var offset = point - axis[i - 1];
            float t = Math.Clamp(Vector3.Dot(offset, delta) / delta.LengthSquared(), 0f, 1f);
            var radial = offset - delta * t;
            float distance = radial.LengthSquared();
            if (distance >= best) continue;
            best = distance;
            sign = Vector3.Dot(normal, radial);
        }
        if (!float.IsFinite(sign) || (side == RoadSide3D.Outside ? sign <= 0 : sign >= 0))
            throw new FormatException("パイプの side と面の頂点順が一致しません。");
    }

    /// <summary>シーンの開始時にこのコースの静的な判定面から空間検索用の索引を構築します。</summary>
    /// <returns>シーンが保持して繰り返し照会する判定ワールド。画面外でも判定可能です。</returns>
    public CollisionWorld3D CreateCollisionWorld() => new(this);
}

/// <summary>路面の滑りやすさと、機体を引き付けられる強さを別々に表します。</summary>
public sealed class RoadMaterial3D
{
    /// <summary>読み込み専用のデータを保持し、外部には変更できない形で公開します。</summary>
    internal RoadMaterial3D(string id,
        float lateralGrip,
        float adhesionMax)
    {
        Id = id;
        LateralGrip = lateralGrip;
        AdhesionMax = adhesionMax;
    }

    /// <summary>materials で定義した材質 ID です。</summary>
    public string Id { get; }

    /// <summary>横速度の減衰係数（1/s、有限かつ 0 以上）。時間 dt 秒で横速度を exp(−LateralGrip × dt) 倍します。小さいほど滑ります。</summary>
    public float LateralGrip { get; }

    /// <summary>面に引き付ける加速度の上限（m/s²、有限かつ 0 以上）。面から押し返す力には適用しません。</summary>
    public float AdhesionMax { get; }
}

/// <summary>コース内の進行順と断面の基準を記録する区間です。立体交差では空間的な近さを接続とみなしません。</summary>
public sealed class CourseSegment3D
{
    /// <summary>読み込み専用のデータを保持し、外部には変更できない形で公開します。</summary>
    internal CourseSegment3D(string id,
        Vector3[] center,
        Vector3[] up,
        string[] nextIds,
        List<string> previousIds)
    {
        Id = id;
        Center = Array.AsReadOnly(center);
        Up = Array.AsReadOnly(up);
        NextIds = Array.AsReadOnly(nextIds);
        PreviousIds = previousIds.AsReadOnly();
    }

    /// <summary>segments で定義した区間 ID です。</summary>
    public string Id { get; }

    /// <summary>進行順に並ぶ 2 点以上の中心線（ワールド座標、m）。パイプでは管の軸であり、走行位置ではありません。</summary>
    public IReadOnlyList<Vector3> Center { get; }

    /// <summary>中心線の各点に対応する断面の上方向。接線と平行でない単位ベクトルで、機体の接地法線とは異なります。</summary>
    public IReadOnlyList<Vector3> Up { get; }

    /// <summary>順方向に接続する区間 ID の一覧。終端は空、分岐では複数になります。</summary>
    public IReadOnlyList<string> NextIds { get; }

    /// <summary>全区間の next から読み込み時に逆引きした、逆走時の接続先一覧です。</summary>
    public IReadOnlyList<string> PreviousIds { get; }
}

/// <summary>接続と材質を持つ判定用三角形です。面 ID には <see cref="Course3D.Faces"/> の添字を使います。</summary>
public sealed class CourseFace3D
{
    /// <summary>読み込み専用のデータを保持し、外部には変更できない形で公開します。</summary>
    internal CourseFace3D(int[] indices,
        string segmentId,
        string materialId,
        CollisionMask3D layer,
        RoadSide3D? side,
        Vector3 normal,
        List<int> adjacentFaceIds)
    {
        Indices = Array.AsReadOnly(indices);
        SegmentId = segmentId;
        MaterialId = materialId;
        Layer = layer;
        Side = side;
        Normal = normal;
        AdjacentFaceIds = adjacentFaceIds.AsReadOnly();
    }

    /// <summary>表面の頂点順で並べた 3 個の異なる頂点番号。<see cref="Course3D.Vertices"/> を参照します。</summary>
    public IReadOnlyList<int> Indices { get; }

    /// <summary>面が所属する区間の ID です。</summary>
    public string SegmentId { get; }

    /// <summary>面が参照する材質の ID です。</summary>
    public string MaterialId { get; }

    /// <summary>路面・壁・センサーのうち 1 種類だけを示す判定層です。センサーは CollisionMask3D.None で、反力は受けません。</summary>
    public CollisionMask3D Layer { get; }

    /// <summary>路面の種別です。壁とセンサーでは null です。</summary>
    public RoadSide3D? Side { get; }

    /// <summary>頂点列 a, b, c から normalize(cross(b−a, c−a)) で求めた幾何法線。路面では走行可能な側を向きます。</summary>
    public Vector3 Normal { get; }

    /// <summary>頂点番号の組で同じ辺を共有する面 ID の一覧。走行可能な区間接続とは区別します。</summary>
    public IReadOnlyList<int> AdjacentFaceIds { get; }
}

/// <summary>判定面の side に対応する走行面の区別です。重力の向きでは判定しません。</summary>
public enum RoadSide3D
{
    /// <summary>一般路面（flat）。傾斜、起伏、管の内外の接続部を含みます。</summary>
    Flat,
    /// <summary>パイプの外周（outside）。法線は管軸から外へ向きます。</summary>
    Outside,
    /// <summary>パイプの内周（inside）。法線は管軸の側へ向きます。</summary>
    Inside
}
