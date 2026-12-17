using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mononotonka;

internal static class PrimitiveChecks
{
    /// <summary>生成に使う CPU データを取り出し、GPU なしで形状・向き・入力検証を確認する。</summary>
    internal static void Run()
    {
        var build = typeof(TonGraphics3D).Assembly.GetType("Mononotonka.Geometry3D", true)!
            .GetMethod("RoundSolid", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<float, float, int, bool, (VertexPositionNormalTexture[], int[])>>();
        foreach (bool cone in new[] { false, true })
        {
            foreach (int n in new[] { 3, 5, 16, 257 })
            {
                var (vertices, indices) = build(2, 6, n, cone);
                if (indices.Length != (cone ? 6 : 12) * n ||
                    vertices[0].Position != vertices[2*n].Position ||
                    vertices[0].TextureCoordinate.X != 0 || vertices[2*n].TextureCoordinate.X != 1)
                    throw new Exception("Triangle count or UV seam.");
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = vertices[indices[i]].Position;
                    var cross = Vector3.Cross(vertices[indices[i+1]].Position - a, vertices[indices[i+2]].Position - a);
                    if (!(Vector3.Dot(cross, a) > 0)) throw new Exception("Inward or degenerate triangle.");
                    for (int j = i; j < i+3; j++)
                    {
                        var v = vertices[indices[j]];
                        var p = v.Position;
                        var r = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
                        if (MathF.Abs(p.Y) != 3 || (r != 0 && MathF.Abs(r - 2) > 1e-5f)
                            || !(Vector3.Dot(cross, v.Normal) > 0) || MathF.Abs(v.Normal.Length() - 1) > 1e-5f
                            || !(v.TextureCoordinate.X is >= 0 and <= 1 && v.TextureCoordinate.Y is >= 0 and <= 1))
                            throw new Exception("Dimension, normal or texture mismatch.");
                    }
                }
            }
            foreach (var (r,h,n) in new[] { (0f,1f,3), (1f,float.NaN,4), (float.PositiveInfinity,2f,3), (1f,1f,2), (1f,1f,int.MaxValue) })
            {
                try { build(r,h,n,cone); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new Exception("Invalid solid accepted.");
            }
        }
    }
}
