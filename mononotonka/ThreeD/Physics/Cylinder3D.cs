using System;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>上面中心と半径、高さをメートルで指定する、Y軸に平行な中身の詰まった円柱です。</summary>
public sealed class Cylinder3D
{
    private readonly Vector3 top;
    private readonly float radius, height;
    private const float Tolerance = .00001f;

    /// <summary>上面から下向きに高さの分だけ延びる円柱を作ります。</summary>
    public Cylinder3D(Vector3 top, float radius, float height)
    {
        if (!Geometry3D.Finite(top)) throw new ArgumentException(nameof(top));
        if (!(radius > 0 && float.IsFinite(radius))) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(height > 0 && float.IsFinite(height))) throw new ArgumentOutOfRangeException(nameof(height));
        this.top = top;
        this.radius = radius;
        this.height = height;
    }

    /// <summary>球を直線移動させ、最初に接触する移動割合（0～1）、外向き単位法線、開始時のめり込み深さを返します。
    /// 始点と終点を同じにすると、静止した球のめり込みだけを調べられます。</summary>
    public bool TrySweepSphere(Vector3 from, Vector3 to, float sphereRadius,
        out float fraction, out Vector3 normal, out float depth)
    {
        if (!Geometry3D.Finite(from) || !Geometry3D.Finite(to)) throw new ArgumentException("球の座標が不正です。");
        if (!(sphereRadius > 0 && float.IsFinite(sphereRadius))) throw new ArgumentOutOfRangeException(nameof(sphereRadius));
        fraction = depth = 0;
        normal = Vector3.Zero;
        var delta = to - from;
        // 円柱は凸なので、最近点の接平面まで進んでも接触を飛び越えません。
        for (int i = 0; i < 24; i++)
        {
            var p = from - top + delta * fraction;
            var horizontal = new Vector3(p.X, 0, p.Z);
            float distance = horizontal.Length();
            var radial = distance > 0 ? horizontal / distance : Vector3.Right;
            float side = distance - radius;
            float cap = MathF.Max(p.Y, -height - p.Y);
            var vertical = p.Y >= -height * .5f ? Vector3.Up : Vector3.Down;
            float gap = MathF.Max(side, cap);
            normal = side > cap ? radial : vertical;
            if (side > 0 && cap > 0)
            {
                // 縁では上下面と側面の両方から離れているので、縁から球中心への方向で反射します。
                var offset = radial * side + vertical * cap;
                gap = offset.Length();
                normal = offset / gap;
            }
            gap -= sphereRadius;
            if (i == 0 && gap < 0)
            {
                depth = -gap;
                return true;
            }
            float approach = -Vector3.Dot(delta, normal);
            if (approach <= 0) return false;
            if (gap <= Tolerance) return true;
            fraction += gap / approach;
            if (fraction > 1) return false;
        }
        return false;
    }
}
