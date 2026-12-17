#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>1視点・1描画先の描画指示を蓄え、終了時に描画して状態を復元する。</summary>
/// <remarks>描画対象はパスを閉じるまで破棄しない。描画中は親の描画先を変更せず、別のパスや2D描画を開始しない。</remarks>
public sealed class RenderPass3D : IDisposable
{
    /// <summary>カメラと描画設定を保持し、このパスの照明を準備する。</summary>
    internal RenderPass3D(TonGraphics3D owner, Camera3D camera, RenderSettings3D settings, bool resume,
        Effect? pointLighting, PointLight3D[] lights)
    {
        this.owner = owner;
        this.settings = settings;
        State = new(owner.Device);
        Resume = resume;
        view = camera.View;
        projection = camera.GetProjection(State.View.Width / (float)State.View.Height);
        cameraWorld = Matrix.Invert(view);
        this.pointLighting = pointLighting;
        if (pointLighting == null) return;
        var positions = new Vector4[RenderSettings3D.MaxPointLights];
        var colors = new Vector4[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            if (i < lights.Length)
            {
                positions[i] = new(lights[i].Position, lights[i].Range);
                colors[i] = new(lights[i].Color.ToVector3(), lights[i].Intensity);
            }
            else
            {
                positions[i].W = 1f; // 未使用スロットもシェーダー内で除算を行う。
            }
        }
        pointLighting.Parameters["PointPositionRange"].SetValue(positions);
        pointLighting.Parameters["PointRgbIntensity"].SetValue(colors);
        pointLighting.Parameters["View"].SetValue(view);
        pointLighting.Parameters["AmbientColor"].SetValue(settings.AmbientColor.ToVector3());
        pointLighting.Parameters["DirectionalDirection"].SetValue(settings.LightDirection);
        pointLighting.Parameters["DirectionalColor"].SetValue(settings.LightColor.ToVector3());
        pointLighting.Parameters["FogRangeAndEnabled"].SetValue(settings.FogRange is Vector2 fog
            ? new Vector4(fog.X, 1f / (fog.Y - fog.X), 1f, 0f) : Vector4.Zero);
        pointLighting.Parameters["FogColor"].SetValue(settings.FogColor.ToVector3());
    }

    private readonly TonGraphics3D owner;
    private readonly Effect? pointLighting;
    private readonly RenderSettings3D settings;
    private readonly Matrix view, projection, cameraWorld;
    internal readonly RenderState3D State;
    internal readonly bool Resume;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly HashSet<object> borrowed = [];
    private readonly List<(int Layer, float Depth, int Order, Action Draw)> commands = [];
    private bool ended;
    private static readonly Material3D Default = new();
    internal bool References(object item) => borrowed.Contains(item);

    private void Check()
    {
        ObjectDisposedException.ThrowIf(ended, this);
        if (Environment.CurrentManagedThreadId != thread)
            throw new InvalidOperationException("RenderPass3D は Begin と同じスレッドで操作してください。");
    }

    private void Validate(Matrix world, Material3D material)
    {
        if (!float.IsFinite(world.Determinant()) || world.Determinant() == 0 ||
            !Geometry3D.Finite(world.Translation) || !Enum.IsDefined(material.Blend))
            throw new ArgumentException("変換行列または透過方式が不正です。");
        if (material.Texture is { } texture)
        {
            ObjectDisposedException.ThrowIf(texture.Closed, texture);
            if (texture.Owner != owner) throw new ArgumentException("画像の所有者が異なります。");
            borrowed.Add(texture);
        }
    }

    private void Queue(BlendMode3D mode, Vector3 center, Action draw)
    {
        int layer = mode == BlendMode3D.Alpha ? 1 : mode == BlendMode3D.Additive ? 2 : 0;
        commands.Add((layer, layer == 0 ? 0 : Vector3.Transform(center, view).Z, commands.Count, draw));
    }

    private void Apply(Matrix world, Material3D material, Vector4 color, Texture2D? texture, bool imported = false)
    {
        var device = owner.Device;
        device.BlendState = material.Blend switch
        {
            BlendMode3D.Alpha => BlendState.AlphaBlend,
            BlendMode3D.Additive => owner.Glow,
            _ => BlendState.Opaque
        };
        device.DepthStencilState = material.Blend is BlendMode3D.Alpha or BlendMode3D.Additive
            ? DepthStencilState.DepthRead : DepthStencilState.Default;
        // MGCBのモデルは既定で時計回り、Raw形状は外積が表。
        bool reverse = imported ^ (world.Determinant() < 0);
        device.RasterizerState = material.Decal ? owner.DecalState(reverse) : reverse
            ? RasterizerState.CullCounterClockwise : RasterizerState.CullClockwise;
        device.SamplerStates[0] = material.Texture == null || material.WrapTexture ? SamplerState.LinearWrap : SamplerState.LinearClamp;

        color *= material.Tint.ToVector4();
        texture = material.Texture?.Value ?? texture;
        var diffuse = new Vector3(color.X, color.Y, color.Z);
        var fog = settings.FogRange;
        if (material.Blend == BlendMode3D.Cutout)
        {
            var test = owner.Cutout;
            test.World = world;
            test.View = view;
            test.Projection = projection;
            test.Texture = texture ?? owner.White;
            test.DiffuseColor = diffuse;
            test.Alpha = color.W;
            test.AlphaFunction = CompareFunction.GreaterEqual;
            test.ReferenceAlpha = material.AlphaCutoff;
            test.FogEnabled = fog.HasValue;
            if (fog is { } r) { test.FogStart = r.X; test.FogEnd = r.Y; test.FogColor = settings.FogColor.ToVector3(); }
            test.CurrentTechnique.Passes[0].Apply();
            return;
        }
        if (!material.Unlit && pointLighting != null)
        {
            ApplyPointLighting(pointLighting, world, color, texture, material.Blend);
            return;
        }
        var effect = owner.Basic;
        effect.World = world;
        effect.View = view;
        effect.Projection = projection;
        effect.VertexColorEnabled = false;
        effect.Texture = texture;
        effect.TextureEnabled = texture != null;
        effect.DiffuseColor = diffuse;
        effect.Alpha = material.Blend == BlendMode3D.Opaque ? 1f : color.W;
        effect.LightingEnabled = !material.Unlit;
        effect.AmbientLightColor = settings.AmbientColor.ToVector3();
        effect.DirectionalLight0.Enabled = settings.LightColor != Color.Black;
        effect.DirectionalLight0.Direction = settings.LightDirection;
        effect.DirectionalLight0.DiffuseColor = settings.LightColor.ToVector3();
        effect.SpecularColor = Vector3.Zero;
        effect.FogEnabled = fog.HasValue;
        if (fog is { } range) { effect.FogStart = range.X; effect.FogEnd = range.Y; effect.FogColor = settings.FogColor.ToVector3(); }
        effect.CurrentTechnique.Passes[0].Apply();
    }

    /// <summary>メッシュの材質とワールド変換を点光源用シェーダーへ渡す。</summary>
    private void ApplyPointLighting(Effect effect, Matrix world, Vector4 color, Texture2D? texture, BlendMode3D blend)
    {
        if (blend == BlendMode3D.Opaque) color.W = 1f;
        effect.Parameters["MaterialColor"].SetValue(color);
        effect.Parameters["World"].SetValue(world);
        effect.Parameters["WorldInverseTranspose"].SetValue(Matrix.Transpose(Matrix.Invert(world)));
        effect.Parameters["WorldViewProjection"].SetValue(world * view * projection);
        effect.CurrentTechnique = effect.Techniques[texture == null ? "Plain" : "Textured"];
        effect.Parameters["AlbedoTexture"].SetValue(texture ?? owner.White);
        effect.CurrentTechnique.Passes[0].Apply();
    }

    /// <summary>生成済みのメッシュを描画対象に追加する。</summary>
    /// <param name="mesh">同じホストで作成したメッシュ。</param>
    /// <param name="world">ローカルからワールドへの変換行列。</param>
    /// <param name="material">省略時は元の基本色に既定の材質を適用する。</param>
    /// <exception cref="ArgumentException">行列・資源・材質の指定が不正。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは資源が解放済み。</exception>
    public void Draw(Mesh3D mesh, Matrix world, Material3D? material = null)
    {
        Check();
        ArgumentNullException.ThrowIfNull(mesh);
        ObjectDisposedException.ThrowIf(mesh.Closed, mesh);
        if (mesh.Owner != owner) throw new ArgumentException("メッシュの所有者が異なります。");
        material ??= Default;
        Validate(world, material);
        borrowed.Add(mesh);
        Queue(material.Blend, Vector3.Transform(mesh.Center, world), () =>
        {
            Apply(world, material, mesh.Color.ToVector4(), null);
            var d = owner.Device;
            foreach (var part in mesh.Parts)
            {
                d.SetVertexBuffer(part.Vertices);
                d.Indices = part.Indices;
                d.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, part.Indices.IndexCount / 3);
            }
        });
    }

    /// <summary>静的モデルの各部品の絶対変換にワールド変換を合成して描く。</summary>
    /// <param name="model">読み込み済みのモデル。</param>
    /// <param name="world">モデル全体を配置するワールド変換行列。</param>
    /// <param name="material">省略時はモデル内の材質を使用する。</param>
    /// <exception cref="ArgumentException">行列・資源・材質の指定が不正。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは資源が解放済み。</exception>
    public void DrawModel(Model3D model, Matrix world, Material3D? material = null)
    {
        Check();
        ArgumentNullException.ThrowIfNull(model);
        ObjectDisposedException.ThrowIf(model.Closed, model);
        if (model.Owner != owner) throw new ArgumentException("モデルの所有者が異なります。");
        material ??= Default;
        Validate(world, material);
        borrowed.Add(model);
        foreach (var mesh in model.Value.Meshes)
        {
            var transform = model.Bones[mesh.ParentBone.Index] * world;
            Queue(material.Blend, Vector3.Transform(mesh.BoundingSphere.Center, transform), () =>
            {
                var d = owner.Device;
                foreach (var part in mesh.MeshParts)
                {
                    if (part.Effect is not BasicEffect source)
                        throw new NotSupportedException("静的な BasicEffect のモデルを使用してください。");
                    Apply(transform, material, new Vector4(source.DiffuseColor, source.Alpha),
                        source.TextureEnabled ? source.Texture : null, true);
                    d.SetVertexBuffer(part.VertexBuffer);
                    d.Indices = part.IndexBuffer;
                    d.DrawIndexedPrimitives(PrimitiveType.TriangleList, part.VertexOffset, part.StartIndex, part.PrimitiveCount);
                }
            });
        }
    }

    /// <summary>中央基準の看板や粒子を描く。軸と視線が平行なときはカメラの右・上の順に補う。</summary>
    /// <param name="texture">板に貼る2次元画像。</param>
    /// <param name="center">ワールド空間の中心（m）。</param>
    /// <param name="size">幅・高さ（m）。画面のピクセル数ではない。</param>
    /// <param name="axis">省略時は画面に正対。指定時はこの単位ベクトルを上として軸回りに回転する。</param>
    /// <param name="blend">深度・透過の方式。既定は半透明。</param>
    /// <param name="tint">乗算色。省略時は白。</param>
    /// <param name="alphaCutoff">切り抜き時だけ使うアルファ境界値（0～255）。</param>
    /// <exception cref="ArgumentException">中心・寸法・軸が不正、または寸法が正でない。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは画像が解放済み。</exception>
    public void DrawBillboard(Texture3D texture, Vector3 center, Vector2 size,
        Vector3? axis = null, BlendMode3D blend = BlendMode3D.Alpha, Color? tint = null,
        byte alphaCutoff = 128)
    {
        Check();
        ArgumentNullException.ThrowIfNull(texture);
        Geometry3D.Size(size);
        if (!Geometry3D.Finite(center) || axis.HasValue && !Geometry3D.Unit(axis.Value))
            throw new ArgumentException("中心または単位軸が不正です。");
        var up = axis ?? cameraWorld.Up;
        var right = cameraWorld.Right;
        if (axis.HasValue)
        {
            right = Vector3.Cross(up, cameraWorld.Translation - center);
            if (right.LengthSquared() < 1e-10f)
                right = cameraWorld.Right - up * Vector3.Dot(cameraWorld.Right, up);
            if (right.LengthSquared() < 1e-10f)
                right = cameraWorld.Up - up * Vector3.Dot(cameraWorld.Up, up);
            if (!float.IsFinite(right.LengthSquared()) || right == Vector3.Zero)
                throw new ArgumentException("ビルボードを正規化できません。");
            right.Normalize();
        }
        var world = Matrix.Identity;
        world.Right = right * size.X;
        world.Up = up * size.Y;
        world.Backward = Vector3.Cross(right, up);
        world.Translation = center;
        Draw(owner.Quad, world, new Material3D
        {
            Texture = texture, Blend = blend, Tint = tint ?? Color.White, AlphaCutoff = alphaCutoff, Unlit = true
        });
    }

    /// <summary>軸や接地法線の確認用に、深度を参照する線分を描く。</summary>
    /// <param name="from">始点のワールド座標（m）。</param>
    /// <param name="to">終点のワールド座標（m）。</param>
    /// <param name="color">線の色。</param>
    /// <exception cref="ArgumentException">端点に非有限値を含む。</exception>
    /// <exception cref="ObjectDisposedException">パスが終了済み。</exception>
    public void DrawLine(Vector3 from, Vector3 to, Color color)
    {
        Check();
        if (!Geometry3D.Finite(from) || !Geometry3D.Finite(to)) throw new ArgumentException("端点が不正です。");
        Queue(BlendMode3D.Alpha, (from + to) * 0.5f, () =>
        {
            var effect = owner.Basic;
            var d = owner.Device;
            d.DepthStencilState = DepthStencilState.DepthRead;
            d.BlendState = BlendState.AlphaBlend;
            effect.World = Matrix.Identity;
            effect.View = view;
            effect.Projection = projection;
            effect.VertexColorEnabled = true;
            effect.TextureEnabled = effect.LightingEnabled = effect.FogEnabled = false;
            effect.Alpha = 1;
            effect.DiffuseColor = Vector3.One;
            effect.CurrentTechnique.Passes[0].Apply();
            d.DrawUserPrimitives(PrimitiveType.LineList, new VertexPositionColor[] { new(from, color), new(to, color) }, 0, 1);
        });
    }

    /// <summary>このパスのカメラで世界座標を描画先に射影する。遮蔽物の有無は検査しない。</summary>
    /// <param name="worldPosition">調べる点のワールド座標（m）。</param>
    /// <param name="screenPixels">成功時は描画先の左上を原点とするピクセル座標（下が正）。失敗時はゼロ。</param>
    /// <param name="depth">成功時は近面0から遠面1の深度。失敗時はゼロ。</param>
    /// <returns>視錐台内なら真。背面・範囲外なら偽。</returns>
    /// <exception cref="ArgumentException">座標に非有限値を含む。</exception>
    /// <exception cref="ObjectDisposedException">パスが終了済み。</exception>
    public bool TryProject(Vector3 worldPosition, out Vector2 screenPixels, out float depth)
    {
        Check();
        if (!Geometry3D.Finite(worldPosition)) throw new ArgumentException("座標が不正です。");
        var p = Vector4.Transform(new Vector4(worldPosition, 1), view * projection);
        screenPixels = Vector2.Zero;
        depth = 0;
        if (!(p.W > 0 && float.IsFinite(p.W) && MathF.Abs(p.X) <= p.W && MathF.Abs(p.Y) <= p.W &&
            p.Z >= 0 && p.Z <= p.W)) return false;
        screenPixels = new((1 + p.X / p.W) * State.View.Width * 0.5f, (1 - p.Y / p.W) * State.View.Height * 0.5f);
        depth = p.Z / p.W;
        return true;
    }

    /// <summary>不透明・切り抜き、次いで透過物を描き、成功・失敗を問わず親の描画状態を復元する。再度の解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開始時と違うスレッドから終了しようとした。</exception>
    public void Dispose()
    {
        if (ended) return;
        Check();
        ended = true;
        bool draw = false;
        try
        {
            commands.Sort(static (a, b) =>
            {
                int c = a.Layer.CompareTo(b.Layer);
                if (c == 0) c = a.Depth.CompareTo(b.Depth);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });
            foreach (var command in commands) command.Draw();
            draw = true;
        }
        finally
        {
            commands.Clear();
            borrowed.Clear();
            owner.Finish(draw);
        }
    }
}
