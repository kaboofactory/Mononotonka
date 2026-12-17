#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka.Samples.ThreeD;

/// <summary>路面と表示に同じ三角形を使う、サンプル専用の診断コースです。</summary>
internal static class HoverDiagnosticCourse
{
    private const int RingCount = 256;
    private const float RingSpacing = 3f;
    /// <summary>外周・内周で共有するパイプ中心線の縦ループ半径（m）。</summary>
    internal const float LoopRadius = RingCount * RingSpacing / MathHelper.TwoPi;

    /// <summary>外周、内周、低グリップの丘を生成し、走行開始点を返します。</summary>
    internal static (Course3D Course, Vector3 Start, Vector3 Up, Vector3 Forward, int FaceId) Create(int mode)
    {
        const int slices = 24;
        const float radius = 9f;
        bool flat = mode == 3;
        bool inside = mode == 2;
        string side = flat ? "flat" : inside ? "inside" : "outside";
        var vertices = new List<float[]>();
        var centers = new List<float[]>();
        var ups = new List<float[]>();
        var faces = new List<object>();
        int columns = flat ? 2 : slices;
        for (int row = 0; row < RingCount; row++)
        {
            float distance = row * RingSpacing;
            Vector3 center = GetCenter(distance, flat);
            Vector3 tangent = GetTangent(distance, flat);
            Vector3 right = flat ? Vector3.Normalize(Vector3.Cross(tangent, Vector3.Up)) : Vector3.Right;
            Vector3 up = Vector3.Cross(right, tangent);
            centers.Add([center.X, center.Y, center.Z]);
            ups.Add([up.X, up.Y, up.Z]);
            for (int column = 0; column < columns; column++)
            {
                float angle = (column + 0.5f) * MathHelper.TwoPi / slices;
                Vector3 point = flat
                    ? center + (column == 0 ? -18 : 18) * right
                    : center + radius * (MathF.Sin(angle) * right + MathF.Cos(angle) * up);
                vertices.Add([point.X, point.Y, point.Z]);
            }
        }
        // 中心線は始点を再掲し、路面そのものは最初の頂点を共有して閉じます。
        centers.Add(centers[0]);
        ups.Add(ups[0]);
        int startColumn = flat ? 0 : 11;
        int startFaceId = -1;
        int segmentsAcross = flat ? 1 : slices;
        for (int row = 0; row < RingCount; row++)
        for (int column = 0; column < segmentsAcross; column++)
        {
            int a = row * columns + column;
            int b = row * columns + (column + 1) % columns;
            int c = (a + columns) % vertices.Count;
            int d = (b + columns) % vertices.Count;
            if (row == 3 && column == startColumn) startFaceId = faces.Count;
            float distance = row * RingSpacing;
            // 横滑りを見せる帯と、高速で吸着が切れる丘は別の路面です。
            string material = !flat ? "road" : distance switch
            {
                >= 42f and < 84f => "hill",
                >= 120f and < 144f => "low-grip",
                _ => "road"
            };
            faces.Add(new { indices = inside ? new[] { a, c, b } : new[] { a, b, c }, segmentId = "track", materialId = material, layer = "road", side });
            faces.Add(new { indices = inside ? new[] { b, c, d } : new[] { b, d, c }, segmentId = "track", materialId = material, layer = "road", side });
        }

        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, id = "sample18",
            // パイプは全開加速でも周回できる強さにし、丘だけ離陸確認用の弱い吸着にします。
            materials = flat
                ? new[]
                {
                    new { id = "road", lateralGrip = 7f, adhesionMax = SampleScene18.SharedCourseAdhesion },
                    new { id = "hill", lateralGrip = 7f, adhesionMax = SampleScene18.SharedCourseAdhesion },
                    new { id = "low-grip", lateralGrip = 0.45f, adhesionMax = SampleScene18.SharedCourseAdhesion }
                }
                : new[] { new { id = "road", lateralGrip = 7f, adhesionMax = SampleScene18.SharedCourseAdhesion } },
            segments = new[] { new { id = "track", next = new[] { "track" }, center = centers, up = ups } },
            vertices, faces
        }));
        Course3D course = Course3D.Load(stream);
        var face = course.Faces[startFaceId];
        Vector3 start = (course.Vertices[face.Indices[0]] + course.Vertices[face.Indices[1]] + course.Vertices[face.Indices[2]]) / 3;
        start.X = 0;
        Vector3 tangentAtStart = GetTangent(3.5f * RingSpacing, flat);
        Vector3 forward = Vector3.Normalize(tangentAtStart - Vector3.Dot(tangentAtStart, face.Normal) * face.Normal);
        return (course, start + face.Normal, face.Normal, forward, startFaceId);
    }

    /// <summary>パイプは真上でも右軸が一定の縦ループ、丘は直線と半円をつないだ周回路です。</summary>
    private static Vector3 GetCenter(float distance, bool flat)
    {
        const float circumference = RingCount * RingSpacing;
        if (!flat)
        {
            float phase = distance * MathHelper.TwoPi / circumference;

            return new Vector3(0, LoopRadius * (1 - MathF.Cos(phase)), -LoopRadius * MathF.Sin(phase));
        }

        const float straight = 192f;
        const float arc = circumference / 2 - straight;
        const float bendRadius = arc / MathHelper.Pi;
        if (distance < straight)
        {
            // 全開で浮いても、下りの先で着地してからコーナーに入れる高さと位置にします。
            const float hillHeight = 2.5f, hillCenter = 60f, hillWidth = 18f;
            return new Vector3(0, hillHeight * MathF.Exp(-MathF.Pow((distance - hillCenter) / hillWidth, 2)), -distance);
        }
        distance -= straight;
        if (distance < arc)
        {
            float phase = distance / bendRadius;
            return new Vector3(bendRadius * (1 - MathF.Cos(phase)), 0, -straight - bendRadius * MathF.Sin(phase));
        }
        distance -= arc;
        if (distance < straight)
            return new Vector3(2 * bendRadius, 0, distance - straight);
        float turn = (distance - straight) / bendRadius;
        return new Vector3(bendRadius * (1 + MathF.Cos(turn)), 0, bendRadius * MathF.Sin(turn));
    }

    /// <summary>中心線を前後にサンプリングして進行方向を求めます。</summary>
    private static Vector3 GetTangent(float distance, bool flat) =>
        Vector3.Normalize(GetCenter(distance + 0.1f, flat) - GetCenter(distance - 0.1f, flat));
    /// <summary>路面を複数色の縞に分け、速度と曲がり具合を目視しやすくします。</summary>
    internal static Mesh3D CreateMesh(Course3D course, bool alternate, int mode)
    {
        var vertices = new List<VertexPositionNormalTexture>();
        int across = mode == 3 ? 1 : 24;
        for (int i = 0; i < course.Faces.Count; ++i)
        {
            int row = i / (across * 2);
            if ((row / 2 % 2 != 0) != alternate) continue;
            var face = course.Faces[i];
            foreach (int index in face.Indices)
                vertices.Add(new VertexPositionNormalTexture(course.Vertices[index], face.Normal, Vector2.Zero));
        }
        int[] indices = new int[vertices.Count];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        return Ton.G3D.CreateMesh(vertices.ToArray(), indices, alternate ? new Color(82, 150, 179) : new Color(38, 88, 118));
    }
}

