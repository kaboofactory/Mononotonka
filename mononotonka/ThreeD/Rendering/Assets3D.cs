#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>作成者が所有する静的な頂点・インデックスバッファの組。</summary>
public sealed class Mesh3D : IDisposable
{
    internal Mesh3D(TonGraphics3D owner, ReadOnlySpan<VertexPositionNormalTexture> vertices, ReadOnlySpan<int> indices, Color color)
    {
        Owner = owner;
        Color = color;
        if (vertices.IsEmpty || indices.IsEmpty || indices.Length % 3 != 0)
            throw new ArgumentException("三角形リストを指定してください。");
        foreach (var v in vertices)
            if (!Geometry3D.Finite(v.Position) || !Geometry3D.Unit(v.Normal) ||
                !float.IsFinite(v.TextureCoordinate.X) || !float.IsFinite(v.TextureCoordinate.Y))
                throw new ArgumentException("位置・単位法線・UVを確認してください。", nameof(vertices));
        foreach (int i in indices)
            if ((uint)i >= vertices.Length) throw new ArgumentException("頂点番号が範囲外です。", nameof(indices));
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = vertices[indices[i]].Position;
            var ab = vertices[indices[i+1]].Position - a;
            var ac = vertices[indices[i+2]].Position - a;
            var cross = Vector3.Cross(ab, ac);
            if (!Geometry3D.Finite(cross) || cross == Vector3.Zero)
                throw new ArgumentException($"面 {i / 3} が不正です。", nameof(indices));
        }

        // Reachの16ビット制限。面の途中では分割せず、境界の頂点を複製する。
        var map = new Dictionary<int, ushort>();
        var points = new List<VertexPositionNormalTexture>();
        var order = new List<ushort>();
        void Flush()
        {
            var vb = new VertexBuffer(owner.Device, typeof(VertexPositionNormalTexture), points.Count, BufferUsage.WriteOnly);
            IndexBuffer? ib = null;
            try
            {
                ib = new IndexBuffer(owner.Device, IndexElementSize.SixteenBits, order.Count, BufferUsage.WriteOnly);
                vb.SetData(points.ToArray());
                ib.SetData(order.ToArray());
                Parts.Add((vb, ib));
            }
            catch { vb.Dispose(); ib?.Dispose(); throw; }
            map.Clear(); points.Clear(); order.Clear();
        }

        try
        {
            Vector3 min = vertices[indices[0]].Position, max = min;
            foreach (int i in indices)
            {
                if ((points.Count > 65532 || order.Count >= 65535) && order.Count % 3 == 0) Flush();
                if (!map.TryGetValue(i, out ushort id))
                {
                    map[i] = id = (ushort)points.Count;
                    points.Add(vertices[i]);
                    min = Vector3.Min(min, vertices[i].Position);
                    max = Vector3.Max(max, vertices[i].Position);
                }
                order.Add(id);
            }
            Center = min * 0.5f + max * 0.5f;
            Flush();
        }
        catch { Dispose(); throw; }
    }

    internal readonly List<(VertexBuffer Vertices, IndexBuffer Indices)> Parts = [];
    internal readonly Color Color;
    internal readonly Vector3 Center;
    internal readonly TonGraphics3D Owner;
    internal bool Closed;

    /// <summary>専有するバッファを解放する。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose()
    {
        if (Closed) return;
        if (Owner.Active?.References(this) == true)
            throw new InvalidOperationException("Dispose は RenderPass3D の using を閉じてから呼び出してください。");
        Closed = true;
        foreach (var part in Parts) { part.Vertices.Dispose(); part.Indices.Dispose(); }
        Parts.Clear();
    }
}

/// <summary>静的モデルの借用ハンドル。共有中のGPU資源はホストが管理する。</summary>
public sealed class Model3D : IDisposable
{
    internal Model3D(TonGraphics3D owner, Model value)
    {
        Owner = owner;
        Value = value;
        Bones = new Matrix[value.Bones.Count];
        value.CopyAbsoluteBoneTransformsTo(Bones);
    }
    internal readonly TonGraphics3D Owner;
    internal readonly Model Value;
    internal readonly Matrix[] Bones;
    internal bool Closed;

    /// <summary>自分の借用を終了する。他の借用には影響しない。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose()
    {
        if (Closed) return;
        if (Owner.Active?.References(this) == true)
            throw new InvalidOperationException("Dispose は RenderPass3D の using を閉じてから呼び出してください。");
        Closed = true;
    }
}

/// <summary>板や形状に貼る共有画像または動的生成画像のハンドル。Microsoft.Xna.Framework.Graphics.Texture3D とは異なる。</summary>
public sealed class Texture3D : IDisposable
{
    private readonly bool ownsImage;
    internal Texture3D(TonGraphics3D owner, Texture2D value, bool ownsImage = false)
    {
        this.ownsImage = ownsImage;
        Owner = owner;
        Value = value;
    }
    internal readonly TonGraphics3D Owner;
    internal readonly Texture2D Value;
    internal bool Closed;

    /// <summary>生成画像は GPU 資源ごと解放し、共有画像は借用のみ終了する。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose()
    {
        if (Closed) return;
        if (Owner.Active?.References(this) == true)
            throw new InvalidOperationException("Dispose は RenderPass3D の using を閉じてから呼び出してください。");
        Closed = true;
        if (ownsImage) Value.Dispose();
    }
}
