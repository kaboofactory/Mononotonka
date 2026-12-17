#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

internal sealed class RenderState3D
{
    // MonoGame 3.8.4.1 は SetVertexBuffers に対応する公開 getter がない。
    // この版固有の参照はここだけに限定し、互換性がない場合は描画先変更前に停止する。
    private static readonly System.Reflection.FieldInfo? Bindings = typeof(GraphicsDevice).GetField(
        "_vertexBuffers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.MethodInfo? Read = Bindings?.FieldType.GetMethod(
        "Get", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
        System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null);

    private readonly GraphicsDevice device;
    internal readonly Viewport View;
    private readonly RenderTargetBinding[] targets;
    private readonly VertexBufferBinding[] vertices;
    private readonly IndexBuffer indices;
    private readonly BlendState blend;
    private readonly Color factor;
    private readonly DepthStencilState depth;
    private readonly RasterizerState rasterizer;
    private readonly Rectangle scissor;
    private readonly SamplerState sampler;
    private readonly Texture texture;

    internal RenderState3D(GraphicsDevice d)
    {
        device = d;
        View = d.Viewport;
        targets = d.GetRenderTargets();
        vertices = Read?.Invoke(Bindings!.GetValue(d), null) as VertexBufferBinding[]
            ?? throw new NotSupportedException("MonoGame の頂点バッファを取得できません。");
        indices = d.Indices;
        blend = d.BlendState;
        factor = d.BlendFactor;
        depth = d.DepthStencilState;
        rasterizer = d.RasterizerState;
        scissor = d.ScissorRectangle;
        sampler = d.SamplerStates[0];
        texture = d.Textures[0];
    }

    internal void RestoreTarget()
    {
        device.SetRenderTargets(targets);
        device.Viewport = View;
        device.ScissorRectangle = scissor;
    }

    internal void RestoreBindings()
    {
        device.BlendState = blend;
        device.BlendFactor = factor;
        device.DepthStencilState = depth;
        device.RasterizerState = rasterizer;
        device.SamplerStates[0] = sampler;
        device.Textures[0] = texture;
        if (vertices.Length == 0) device.SetVertexBuffer(null);
        else device.SetVertexBuffers(vertices);
        device.Indices = indices;
    }
}
