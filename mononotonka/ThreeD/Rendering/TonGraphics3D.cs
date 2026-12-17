#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>Ton.G3D から使う3D描画サービス。GPU資源は初回使用時に確保する。</summary>
/// <remarks>描画スレッドで使用する。生成と終了処理はホストの責務で、利用側は直接生成しない。
/// 資源の作成・読込はパス外でのみ行う。2Dを併用しないホストでは現在の描画先をそのまま親とする。</remarks>
public sealed class TonGraphics3D : IDisposable
{
    internal TonGraphics3D(Game game, TonGraphics? adapter)
    {
        this.game = game;
        graphics = adapter;
        game.Exiting += OnExit;
        game.Disposed += OnExit;
    }

    /// <summary>既存の2D描画や Ton.Instance.Initialize を使わないホスト向けの3Dサービスを作ります。</summary>
    /// <param name="game">GraphicsDevice が作成済みの MonoGame ホスト。</param>
    /// <returns>呼び出し元が描画スレッドで破棄する独立した3Dサービス。</returns>
    /// <exception cref="ArgumentNullException">ゲームが未指定の場合。</exception>
    /// <exception cref="InvalidOperationException">グラフィックスデバイスが作成されていない場合。</exception>
    public static TonGraphics3D CreateStandalone(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        _ = game.GraphicsDevice;
        return new TonGraphics3D(game, null);
    }

    /// <summary>独立サービスの描画資源を解放します。Ton.G3D はホストが解放します。</summary>
    /// <exception cref="InvalidOperationException">描画スレッド外、またはパスが開いている間に呼び出した場合。</exception>
    public void Dispose()
    {
        if (closed) return;
        CheckIdle();
        Terminate();
    }

    private readonly Game game;
    private readonly TonGraphics? graphics;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private bool closed;
    internal RenderPass3D? Active;
    internal GraphicsDevice Device => game.GraphicsDevice;
    private RenderTarget2D? target;
    private RenderTarget2D? previousTarget;
    private BasicEffect? basic;
    private AlphaTestEffect? cutout;
    private SpriteBatch? composite;
    private Texture2D? white;
    private Mesh3D? quad;
    private ContentManager? content;
    private BlendState? glow;
    private RasterizerState? decal, reversedDecal;

    /// <summary>カリングの向きを保ちつつ、上描き用の深度バイアスを設定する。</summary>
    internal RasterizerState DecalState(bool reverse)
    {
        ref var slot = ref (reverse ? ref reversedDecal : ref decal);
        return slot ??= new RasterizerState
        {
            CullMode = reverse ? CullMode.CullCounterClockwiseFace : CullMode.CullClockwiseFace,
            DepthBias = -0.000001f, SlopeScaleDepthBias = -1f
        };
    }
    internal BasicEffect Basic => basic ??= new BasicEffect(Device);
    internal AlphaTestEffect Cutout => cutout ??= new AlphaTestEffect(Device);
    internal Mesh3D Quad => quad!;
    internal BlendState Glow => glow ??= new BlendState
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One
    };
    internal Texture2D White
    {
        get
        {
            if (white == null)
            {
                var pixel = new Texture2D(Device, 1, 1);
                try { pixel.SetData(new[] { Color.White }); }
                catch { pixel.Dispose(); throw; }
                white = pixel;
            }
            return white;
        }
    }

    private void OnExit(object? sender, EventArgs args) => Terminate();

    internal void Terminate()
    {
        if (closed) return;
        game.Exiting -= OnExit;
        game.Disposed -= OnExit;
        closed = true;
        content?.Dispose();
        target?.Dispose();
        previousTarget?.Dispose();
        composite?.Dispose();
        basic?.Dispose();
        cutout?.Dispose();
        white?.Dispose();
        glow?.Dispose();
        decal?.Dispose();
        reversedDecal?.Dispose();
        quad?.Dispose();
    }

    private void CheckIdle()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (Environment.CurrentManagedThreadId != thread || Active != null)
            throw new InvalidOperationException("Ton.G3D の初期化・読込・Begin は描画スレッドで前のパスを閉じた後に実行してください。");
    }

    private RenderTarget2D DepthTarget(int width, int height)
    {
        // Keep the two most recent sizes for alternating main and inset passes.
        if (previousTarget != null && (previousTarget.IsDisposed || previousTarget.GraphicsDevice != Device))
        {
            previousTarget.Dispose();
            previousTarget = null;
        }
        if (target == null || target.IsDisposed || target.GraphicsDevice != Device)
        {
            target?.Dispose();
            target = previousTarget;
            previousTarget = null;
        }
        if (target != null && target.Width == width && target.Height == height) return target;
        if (previousTarget != null && previousTarget.Width == width && previousTarget.Height == height)
        {
            (target, previousTarget) = (previousTarget, target);
            return target;
        }

        RenderTarget2D Create(DepthFormat format)
        {
            var result = new RenderTarget2D(Device, width, height, false, SurfaceFormat.Color, format);
            if (result.DepthStencilFormat != DepthFormat.None) return result;
            result.Dispose();
            throw new NotSupportedException("3D描画には深度バッファが必要です。");
        }

        RenderTarget2D next;
        try { next = Create(DepthFormat.Depth24); }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            try { next = Create(DepthFormat.Depth16); }
            catch (Exception error) { throw new NotSupportedException("Depth24/16 を確保できません。", error); }
        }
        previousTarget?.Dispose();
        previousTarget = target;
        return target = next;
    }

    private T Load<T>(string name) where T : class
    {
        CheckIdle();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains(':') || name.Contains('\\') || System.IO.Path.HasExtension(name) ||
            Array.Exists(name.Split('/'), s => string.IsNullOrWhiteSpace(s) || s.Trim() != s || s is "." or ".."))
            throw new ArgumentException("Content 基準の拡張子なし相対名を指定してください。", nameof(name));
        content ??= new ContentManager(game.Services, game.Content.RootDirectory);
        return content.Load<T>(name);
    }

    internal void Finish(bool draw)
    {
        var pass = Active!;
        try
        {
            pass.State.RestoreTarget();
            if (draw)
            {
                composite ??= new SpriteBatch(Device);
                var v = pass.State.View;
                var offset = pass.Resume ? graphics!.CompositeOffset : Vector2.Zero;
                composite.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
                    transformMatrix: Matrix.CreateTranslation(offset.X, offset.Y, 0));
                try { composite.Draw(target!, new Rectangle(0, 0, v.Width, v.Height), Color.White); }
                finally { composite.End(); }
            }
        }
        finally
        {
            try { pass.State.RestoreBindings(); }
            finally
            {
                Active = null;
                if (graphics != null) graphics.In3DPass = false;
                if (pass.Resume) graphics!.ResumeBatch();
            }
        }
    }

    /// <summary>新しい深度付き描画パスを開き、指定時点のカメラと現在の描画先の実寸を採用する。</summary>
    /// <param name="camera">有効な視点。呼び出し後の変更は次のパスから反映する。</param>
    /// <param name="settings">照明、背景色、フォグ。省略時は既定の描画設定を使う。</param>
    /// <returns>同じフレームで using ブロックを閉じると、親の描画先へ合成されるパス。</returns>
    /// <exception cref="ArgumentNullException">カメラが未指定。</exception>
    /// <exception cref="ArgumentException">クリップ範囲や描画設定が不正。</exception>
    /// <exception cref="InvalidOperationException">別のパスが開いている、または初期化前。</exception>
    /// <exception cref="NotSupportedException">深度24ビットと16ビットのどちらも使用できない。</exception>
    /// <remarks>初期化に失敗した場合も元の描画状態へ戻す。2DのHUDはパスを閉じてから描く。</remarks>
    public RenderPass3D Begin(Camera3D camera, RenderSettings3D? settings = null)
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(camera);
        settings ??= new();
        if (!Geometry3D.Unit(settings.LightDirection) ||
            settings.FogRange is Vector2 f && !(f.X >= 0 && f.Y > f.X && float.IsFinite(f.Y)))
            throw new ArgumentException("単位光源方向とフォグ範囲を確認してください。", nameof(settings));
        var resume = graphics?.BatchActive == true;
        var lights = PointLight3D.Snapshot(settings.PointLights);
        var pointLighting = lights.Length == 0 ? null : Load<Effect>("shader/point_light");
        var pass = new RenderPass3D(this, camera, settings, resume, pointLighting, lights);
        var v = pass.State.View;
        var surface = DepthTarget(v.Width, v.Height);
        quad ??= Geometry3D.Quad(this, Vector3.Right, Vector3.Up, Color.White);
        if (resume) graphics!.SuspendBatch();
        if (graphics != null) graphics.In3DPass = true;
        Active = pass;
        try
        {
            Device.SetRenderTarget(surface);
            Device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, settings.ClearColor, 1f, 0);
            return pass;
        }
        catch { Finish(false); throw; }
    }

    /// <summary>ローカル原点を中心とする箱を作る。衝突形状は作らない。</summary>
    /// <param name="size">X・Y・Z各軸の全長（m）。各成分は有限かつ正。</param>
    /// <param name="color">基本色。既定の描画は不透明。</param>
    /// <returns>呼び出し元が解放する箱のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">寸法が不正。</exception>
    public Mesh3D CreateBox(Vector3 size, Color color)
    {
        CheckIdle();
        return Geometry3D.Box(this, size, color);
    }

    /// <summary>原点中心で上面が +Y を向く平面を作る。</summary>
    /// <param name="size">X方向の幅とZ方向の奥行き（m）。両方とも有限かつ正。</param>
    /// <param name="color">基本色。</param>
    /// <returns>呼び出し元が解放する平面のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">寸法が不正。</exception>
    public Mesh3D CreatePlane(Vector2 size, Color color)
    {
        CheckIdle();
        Geometry3D.Size(size);
        return Geometry3D.Quad(this, Vector3.Right * size.X, Vector3.Forward * size.Y, color);
    }

    /// <summary>ローカル原点を中心とする球を作る。</summary>
    /// <param name="radius">半径（m）。有限かつ正。</param>
    /// <param name="color">基本色。</param>
    /// <param name="segments">赤道の分割数。4以上の偶数。緯度方向の分割数はその半分。</param>
    /// <returns>呼び出し元が解放する球のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">半径または分割数が不正。</exception>
    public Mesh3D CreateSphere(float radius, Color color, int segments = 16)
    {
        CheckIdle();
        return Geometry3D.Sphere(this, radius, segments, color);
    }

    /// <summary>原点中心、Y 軸方向の両端を閉じた円柱を作る。</summary>
    /// <param name="radius">底面半径（m）。正の有限値。</param>
    /// <param name="height">全高（m）。正の有限値。</param>
    /// <param name="color">基本色。</param>
    /// <param name="segments">円周分割数。3～65536。</param>
    /// <returns>呼び出し元が解放する静的メッシュ。</returns>
    public Mesh3D CreateCylinder(float radius, float height, Color color, int segments = 16)
    {
        CheckIdle();
        var data = Geometry3D.RoundSolid(radius, height, segments, false);
        return CreateMesh(data.Vertices, data.Indices, color);
    }

    /// <summary>原点中心、Y 軸方向の底面付き円錐（頂点は +Y）を作る。</summary>
    /// <param name="radius">底面半径（m）。正の有限値。</param>
    /// <param name="height">全高（m）。正の有限値。</param>
    /// <param name="color">基本色。</param>
    /// <param name="segments">円周分割数。3～65536。</param>
    /// <returns>呼び出し元が解放する静的メッシュ。</returns>
    public Mesh3D CreateCone(float radius, float height, Color color, int segments = 16)
    {
        CheckIdle();
        var data = Geometry3D.RoundSolid(radius, height, segments, true);
        return CreateMesh(data.Vertices, data.Indices, color);
    }

    /// <summary>初期化時に作成した画素を、3D 用の専有テクスチャに転送する。</summary>
    /// <param name="width">画像の横幅（画素）。</param>
    /// <param name="height">画像の高さ（画素）。</param>
    /// <param name="pixels">左上から行優先に並べた乗算済みアルファの画素。</param>
    /// <returns>呼び出し元が描画パス外で解放する画像。</returns>
    public Texture3D CreateTexture(int width, int height, ReadOnlySpan<Color> pixels)
    {
        CheckIdle();
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
        if (pixels.Length != (long)width * height)
            throw new ArgumentException("画像サイズと画素数が一致しません。", nameof(pixels));
        var texture = new Texture2D(Device, width, height);
        try
        {
            texture.SetData(pixels.ToArray());
            return new Texture3D(this, texture, ownsImage: true);
        }
        catch { texture.Dispose(); throw; }
    }

    /// <summary>任意の三角形リストを静的メッシュに変換する。Reach用の分割は内部で行う。</summary>
    /// <param name="vertices">ローカル位置（m）、単位法線、UV。呼び出し中に内容をコピーする。</param>
    /// <param name="indices">0始まりの頂点番号。3個で1面。外積 (b−a)×(c−a) の向きを表とする。</param>
    /// <param name="color">乗算する基本色。省略時は白。</param>
    /// <returns>呼び出し元が解放するメッシュ。単一三角形にも使用できる。</returns>
    /// <exception cref="ArgumentException">頂点・面が空、値が非有限、法線・添字・頂点順の組が不正、または縮退面を含む。</exception>
    public Mesh3D CreateMesh(ReadOnlySpan<VertexPositionNormalTexture> vertices,
        ReadOnlySpan<int> indices, Color? color = null)
    {
        CheckIdle();
        return new Mesh3D(this, vertices, indices, color ?? Color.White);
    }

    /// <summary>コンテンツパイプラインで変換した静的モデルを借りる。</summary>
    /// <param name="assetName">Content基準の拡張子なし論理名。例：3d/courses/ridge/visual。</param>
    /// <returns>この呼び出し専用の借用ハンドル。利用終了時に解放する。</returns>
    /// <exception cref="ArgumentException">空文字列・絶対パス・親階層参照などの不正な論理名。</exception>
    /// <exception cref="ContentLoadException">指定資産が存在しない、またはモデルとして読めない。</exception>
    public Model3D LoadModel(string assetName) => new(this, Load<Model>(assetName));

    /// <summary>メッシュやビルボードに貼る2次元画像を借りる。</summary>
    /// <param name="assetName">Content基準の拡張子なし論理名。</param>
    /// <returns>利用終了時に解放する借用ハンドル。MonoGameのボリュームテクスチャとは別の型。</returns>
    /// <exception cref="ArgumentException">空文字列・絶対パス・親階層参照などの不正な論理名。</exception>
    /// <exception cref="ContentLoadException">指定資産が存在しない、または画像として読めない。</exception>
    public Texture3D LoadTexture(string assetName) => new(this, Load<Texture2D>(assetName));
}
