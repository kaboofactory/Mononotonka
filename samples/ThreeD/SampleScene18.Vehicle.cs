#nullable enable
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

internal sealed partial class SampleScene18
{
    /// <summary>正面から見て逆三角形の車体を組み立てる。下面の稜線を車体中心に寄せ、前後端を高く絞る。描画形状のみで、当たり判定は変更しない。</summary>
    private static (VertexPositionNormalTexture[] Vertices, int[] Indices) BuildCarHull()
    {
        Vector3[][] sections =
        [
            [new(-.30f,.23f,-1.26f), new(.30f,.23f,-1.26f), new(0,.14f,-1.26f)],
            [new(-.675f,.28f,-.78f), new(.675f,.28f,-.78f), new(0,.02f,-.78f)],
            [new(-.675f,.28f,.68f), new(.675f,.28f,.68f), new(0,.02f,.68f)],
            [new(-.42f,.23f,1.12f), new(.42f,.23f,1.12f), new(0,.12f,1.12f)]
        ];
        var vertices = new List<VertexPositionNormalTexture>();
        var indices = new List<int>();
        AddFace(sections[0][0], sections[0][1], sections[0][2]);
        var tail = sections[^1];
        AddFace(tail[0], tail[2], tail[1]);
        for (int s = 0; s < sections.Length - 1; s++)
        {
            var front = sections[s];
            var back = sections[s + 1];
            for (int i = 0; i < front.Length; i++)
            {
                int j = (i + 1) % front.Length;
                AddFace(front[i], back[i], front[j]);
                AddFace(front[j], back[i], back[j]);
            }
        }
        return (vertices.ToArray(), indices.ToArray());

        // 面ごとに法線を分け、逆三角形の輪郭を光で読み取りやすくする。
        void AddFace(Vector3 a, Vector3 b, Vector3 c)
        {
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (var p in new[] { a, b, c })
            {
                indices.Add(vertices.Count);
                vertices.Add(new(p, normal, Vector2.Zero));
            }
        }
    }
}