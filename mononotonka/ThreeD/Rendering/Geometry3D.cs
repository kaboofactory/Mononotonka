#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

internal static class Geometry3D
{
    internal static bool Unit(Vector3 v) => MathF.Abs(v.LengthSquared() - 1f) < 0.0001f;
    internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    internal static void Size(Vector2 size)
    {
        if (!(size.X > 0 && size.Y > 0 && float.IsFinite(size.X) && float.IsFinite(size.Y)))
            throw new ArgumentOutOfRangeException(nameof(size));
    }

    private static void Face(List<VertexPositionNormalTexture> points, List<int> indices,
        Vector3 center, Vector3 right, Vector3 up)
    {
        int i = points.Count;
        var normal = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(right), Vector3.Normalize(up)));
        var x = right * 0.5f;
        var y = up * 0.5f;
        points.Add(new(center - x - y, normal, new(0, 1)));
        points.Add(new(center + x - y, normal, new(1, 1)));
        points.Add(new(center + x + y, normal, new(1, 0)));
        points.Add(new(center - x + y, normal, new(0, 0)));
        indices.AddRange([i, i+1, i+2, i, i+2, i+3]);
    }

    internal static Mesh3D Quad(TonGraphics3D owner, Vector3 right, Vector3 up, Color color)
    {
        List<VertexPositionNormalTexture> points = [];
        List<int> indices = [];
        Face(points, indices, Vector3.Zero, right, up);
        return owner.CreateMesh(points.ToArray(), indices.ToArray(), color);
    }

    internal static Mesh3D Box(TonGraphics3D owner, Vector3 size, Color color)
    {
        if (!Finite(size) || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        List<VertexPositionNormalTexture> points = [];
        List<int> indices = [];
        Vector3 x = Vector3.UnitX * size.X, y = Vector3.UnitY * size.Y, z = Vector3.UnitZ * size.Z;
        foreach (int sign in new[]{1, -1})
        {
            Face(points, indices, z * (sign * 0.5f), x * sign, y);
            Face(points, indices, x * (sign * 0.5f), -z * sign, y);
            Face(points, indices, y * (sign * 0.5f), x * sign, -z);
        }
        return owner.CreateMesh(points.ToArray(), indices.ToArray(), color);
    }

    internal static Mesh3D Sphere(TonGraphics3D owner, float radius, int segments, Color color)
    {
        if (!(radius > 0 && float.IsFinite(radius))) throw new ArgumentOutOfRangeException(nameof(radius));
        if (segments < 4 || segments % 2 != 0 || (long)segments * (segments / 2 - 1) > Array.MaxLength / 6)
            throw new ArgumentOutOfRangeException(nameof(segments));
        int rings = segments / 2;
        var points = new VertexPositionNormalTexture[(rings + 1) * (segments + 1)];
        var indices = new int[6 * segments * (rings - 1)];
        int n = 0;
        for (int j = 0; j <= rings; j++)
        {
            float v = (float)j / rings;
            var (y, radial) = MathF.SinCos((0.5f - v) * MathF.PI);
            for (int i = 0; i <= segments; i++)
            {
                float u = (float)i / segments;
                var (z, x) = MathF.SinCos(i == segments ? 0 : u * MathF.Tau);
                var normal = j == 0 ? Vector3.Up : j == rings ? Vector3.Down : new Vector3(x * radial, y, z * radial);
                int a = j * (segments + 1) + i;
                points[a] = new(normal * radius, normal, new(u, v));
                if (i == segments || j == rings) continue;
                int b = a + segments + 1;
                if (j != 0) { indices[n++] = a; indices[n++] = a+1; indices[n++] = b; }
                if (j+1 != rings) { indices[n++] = a+1; indices[n++] = b+1; indices[n++] = b; }
            }
        }
        return owner.CreateMesh(points, indices, color);
    }

    /// <summary>Y 軸回りの円柱・円錐を、描画機器に触れず三角形に展開する。</summary>
    internal static (VertexPositionNormalTexture[] Vertices, int[] Indices) RoundSolid(
        float radius, float height, int segments, bool cone)
    {
        if (!(radius > 0 && float.IsFinite(radius))) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(height * 0.5f > 0 && float.IsFinite(height))) throw new ArgumentOutOfRangeException(nameof(height));
        if (segments < 3 || segments > 65536) throw new ArgumentOutOfRangeException(nameof(segments));

        // 側面の縫い目だけ U=0 と U=1 の同じ位置を用意。蓋の外周は別の法線を使う。
        int bottom = 2 * (segments + 1);
        int top = bottom + segments + 1;
        var points = new VertexPositionNormalTexture[cone ? top : top + segments + 1];
        var indices = new int[(cone ? 6 : 12) * segments];
        int n = 0;
        var offset = Vector3.Up * (height * 0.5f);
        points[bottom] = new(-offset, Vector3.Down, new(0.5f));
        if (!cone) points[top] = new(offset, Vector3.Up, new(0.5f));
        float scale = MathF.Max(radius, height);

        // 極端な寸法でも法線の二乗長があふれないようにする。
        Vector3 SideNormal(Vector3 radial) => cone
            ? Vector3.Normalize(radial * (height / scale) + Vector3.Up * (radius / scale))
            : radial;

        for (int i = 0; i <= segments; i++)
        {
            float u = (float)i / segments;
            var (z, x) = MathF.SinCos(i == segments ? 0 : u * MathF.Tau);
            var radial = new Vector3(x, 0, z);
            var low = radial * radius - offset;
            var high = radial * radius + offset;
            int a = 2 * i;
            points[a] = new(low, SideNormal(radial), new(u, 1));
            if (cone)
            {
                // 先端は面ごとの中間角を使う。最終列の先端は添字から参照しない。
                float mid = (Math.Min(i, segments - 1) + 0.5f) / segments;
                var (mz, mx) = MathF.SinCos(mid * MathF.Tau);
                points[a+1] = new(offset, SideNormal(new(mx, 0, mz)), new(mid, 0));
            }
            else points[a+1] = new(high, radial, new(u, 0));
            if (i == segments) break;

            int j = (i + 1) % segments;
            var uv = new Vector2(0.5f + 0.5f * x, 0.5f + 0.5f * z);
            points[bottom+1+i] = new(low, Vector3.Down, uv);
            indices[n++] = bottom; indices[n++] = bottom+1+i; indices[n++] = bottom+1+j;
            indices[n++] = a; indices[n++] = a+1; indices[n++] = a+2;
            if (cone) continue;
            points[top+1+i] = new(high, Vector3.Up, new(uv.X, 1 - uv.Y));
            indices[n++] = top; indices[n++] = top+1+j; indices[n++] = top+1+i;
            indices[n++] = a+2; indices[n++] = a+1; indices[n++] = a+3;
        }
        return (points, indices);
    }
}
