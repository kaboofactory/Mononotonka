using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace Mononotonka
{
    /// <summary>
    /// グラフィックス管理クラスです。
    /// テクスチャの読み込み、描画(SpriteBatch)、画面効果(シェイク、フィルター)などを担当します。
    /// </summary>
    public class TonGraphics
    {
        private Game _game;
        private GraphicsDeviceManager _graphics;
        private SpriteBatch _spriteBatch;
        internal bool BatchActive { get; private set; }
        internal bool In3DPass { get; set; }
        internal Vector2 CompositeOffset => _currentTargetName == null ? _shakeOffset : Vector2.Zero;

        private void Require2D()
        {
            if (In3DPass)
                throw new InvalidOperationException("Ton.Gra は Ton.G3D.Begin の using を閉じた後に使用してください。");
        }
        private SpriteFont _defaultFont;
        private string _defaultFontId = "default";
        private Dictionary<string, bool> _targetUseAA = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private TonBlendState _currentBlendState;

        // リソース管理クラス
        private class ResourceInfo
        {
            public Texture2D Texture;
            public string AssetPath; // エラー時の代替画像にも元のパスを保持します。
            public string ContentId; // 所属するContentGroup ID
            public long Size; // バイト数
            public bool IsManual; // 手動生成リソースかどうか（ContentManager管理外）
        }

        // コンテンツグループ管理クラス
        private class ContentGroup
        {
            public ContentManager Manager;
            public double LastUsed;
            public List<string> ResourceNames = new List<string>(); // このグループに属するリソース名のリスト

            public ContentGroup(IServiceProvider serviceProvider, string rootDirectory)
            {
                Manager = new ContentManager(serviceProvider, rootDirectory);
            }
        }

        // メモリ使用量（推定）
        private long _totalTextureMemory = 0;
        private long _maxTextureMemory = 0;
        private int _cachedMaxTextureSize = 0;

        /// <summary>
        /// 現在のテクスチャメモリ使用量（バイト）を取得します。
        /// </summary>
        public long TotalTextureMemory => _totalTextureMemory;

        /// <summary>
        /// 最大テクスチャメモリ使用量（バイト）を取得します。
        /// </summary>
        public long MaxTextureMemory => _maxTextureMemory;

        /// <summary>
        /// 現在のトータル推定VRAM使用量（バイト）を取得します。
        /// </summary>
        /// <returns>現在のトータル推定VRAM使用量（バイト）</returns>
        public long GetTotalTextureMemory()
        {
            return _totalTextureMemory;
        }

        /// <summary>
        /// 現在の最大推定VRAM使用量（バイト）を取得します。
        /// </summary>
        /// <returns>現在の最大推定VRAM使用量（バイト）</returns>
        public long GetMaxTextureMemory()
        {
            return _maxTextureMemory;
        }

        /// <summary>
        /// 指定したコンテンツグループ（contentId）、またはすべてのコンテンツグループとフォントの使用テクスチャ容量をログに出力します。
        /// </summary>
        /// <param name="contentId">対象のコンテンツグループID。nullまたは空文字の場合は全グループおよびフォントの容量を出力します。</param>
        public void LogContentGroupMemory(string contentId = null)
        {
            if (!string.IsNullOrEmpty(contentId))
            {
                LogSingleContentGroupMemory(contentId);
            }
            else
            {
                Ton.Log.Info("[MEM] --- ContentGroup Memory Usage Start ---");
                foreach (var gid in _contentGroups.Keys)
                {
                    LogSingleContentGroupMemory(gid);
                }

                // フォントの合計サイズ計算
                long fontsTotalSize = 0;
                int fontCount = 0;
                foreach (var font in _fonts.Values)
                {
                    if (font.Texture != null)
                    {
                        fontsTotalSize += GetTextureSize(font.Texture);
                        fontCount++;
                    }
                }
                Ton.Log.Info($"[MEM] Fonts (Total): Size: {FormatBytesMBAndMiB(fontsTotalSize)} (Count: {fontCount})");
                Ton.Log.Info("[MEM] --- ContentGroup Memory Usage End ---");
            }
        }

        /// <summary>
        /// 指定した単一のコンテンツグループのテクスチャ使用容量をログ出力します。
        /// </summary>
        /// <param name="contentId">コンテンツグループID</param>
        private void LogSingleContentGroupMemory(string contentId)
        {
            if (!_contentGroups.TryGetValue(contentId, out var group))
            {
                Ton.Log.Info($"[MEM] ContentGroup '{contentId}': (Not Found/Unloaded)");
                return;
            }

            long groupTotalSize = 0;
            int resourceCount = 0;
            foreach (var resName in group.ResourceNames)
            {
                if (_resources.TryGetValue(resName, out var res))
                {
                    groupTotalSize += res.Size;
                    resourceCount++;
                }
            }

            Ton.Log.Info($"[MEM] ContentGroup '{contentId}': Size: {FormatBytesMBAndMiB(groupTotalSize)} (Count: {resourceCount})");
        }

        private long GetTextureSize(Texture2D tex)
        {
             if (tex == null) return 0;
             // 簡易計算: 幅 * 高さ * 4バイト (RGBA32相当)
             return (long)tex.Width * tex.Height * 4;
        }

        private string FormatBytes(long bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            return $"{mb:F2} MB";
        }

        /// <summary>
        /// バイト数をMB（1000^2換算）とMiB（1024^2換算）の表記にフォーマットします。
        /// </summary>
        /// <param name="bytes">バイト数</param>
        /// <returns>フォーマットされた文字列（例: "1.05 MB / 1.00 MiB"）</returns>
        private string FormatBytesMBAndMiB(long bytes)
        {
            double mb = bytes / (1000.0 * 1000.0);
            double mib = bytes / (1024.0 * 1024.0);
            return $"{mb:F2} MB / {mib:F2} MiB";
        }

        /// <summary>
        /// メモリ管理用のログメッセージを生成します。
        /// </summary>
        /// <param name="action">アクション名（Loaded, Released など）</param>
        /// <param name="resourceName">リソース名</param>
        /// <param name="size">対象リソースのサイズ（バイト）</param>
        /// <param name="groupName">所属するコンテンツグループ名（省略可能）</param>
        /// <returns>生成されたログメッセージ文字列</returns>
        private string CreateMemoryLogMessage(string action, string resourceName, long size, string groupName = "")
        {
            string groupStr = string.IsNullOrEmpty(groupName) ? "" : $" [Group: {groupName}]";
            return $"[MEM] {action}: {resourceName} (Size: {FormatBytesMBAndMiB(size)}). Total: {FormatBytesMBAndMiB(_totalTextureMemory)} (Max: {FormatBytesMBAndMiB(_maxTextureMemory)}){groupStr}";
        }

        // リソースキャッシュ
        // リソースキャッシュ
        private Dictionary<string, ResourceInfo> _resources = new Dictionary<string, ResourceInfo>(StringComparer.OrdinalIgnoreCase);
        
        // コンテンツグループ管理
        private Dictionary<string, ContentGroup> _contentGroups = new Dictionary<string, ContentGroup>(StringComparer.OrdinalIgnoreCase);

        private double _cacheTimeout = 300.0; // 秒（未使用リソースの破棄基準）

        // レンダーターゲット（仮想画面など）
        private RenderTarget2D _virtualScreen;
        private RenderTarget2D _tempScreen; // multiple filter ping-pong buff
        private Dictionary<string, RenderTarget2D> _renderTargets = new Dictionary<string, RenderTarget2D>(StringComparer.OrdinalIgnoreCase);
        private string _currentTargetName = null;
        /// <summary>描画中の仮想画面名。主画面は null。</summary>
        public string CurrentTargetName => _currentTargetName;

        /// <summary>描画中の仮想画面の幅。実ウィンドウの幅ではありません。</summary>
        public int CurrentTargetWidth => _currentTargetName == null ? Ton.Game.VirtualWidth : _renderTargets[_currentTargetName].Width;

        /// <summary>描画中の仮想画面の高さ。</summary>
        public int CurrentTargetHeight => _currentTargetName == null ? Ton.Game.VirtualHeight : _renderTargets[_currentTargetName].Height;

        /// <summary>描画先を切り替えずに仮想画面の大きさを取得します。null は主画面、未登録なら false。</summary>
        public bool TryGetRenderTargetSize(string targetName, out Point size)
        {
            if (targetName == null)
            {
                size = new Point(Ton.Game.VirtualWidth, Ton.Game.VirtualHeight);
                return true;
            }
            size = Point.Zero;
            if (!_renderTargets.TryGetValue(targetName, out var target) || target.IsDisposed) return false;
            size = new Point(target.Width, target.Height);
            return true;
        }

        private string _pendingBackBufferBgName = null;
        private TonDrawParam _pendingBackBufferBgParam = null;

        private Effect _mainEffect;
        private List<TonFilterParam> _currentFilters = new List<TonFilterParam>();
        private Dictionary<string, List<TonFilterParam>> _targetFilters = new Dictionary<string, List<TonFilterParam>>(StringComparer.OrdinalIgnoreCase);

        // 画面シェイク
        private float _shakeTime = 0;
        private float _shakeRatioX = 0;
        private float _shakeRatioY = 0;
        private Vector2 _shakeOffset = Vector2.Zero;
        private float _shakeFrequency = 20.0f; // 振動周波数（回/秒）
        private float _shakeTimer = 0;         // 更新用タイマー

        // 塗りつぶし用白テクスチャ
        // 塗りつぶし用白テクスチャ
        private Texture2D _pixel;
        // フォールバック用テクスチャ（共有）
        private Texture2D _fallbackTexture;

        // 現在のフレーム時刻（リソース管理用）
        private double _currentFrameTime = 0;
        private double _lastCleanupTime = 0;

        /// <summary>
        /// 初期化処理です。
        /// </summary>
        /// <param name="game">Gameインスタンス</param>
        /// <param name="graphics">GraphicsDeviceManagerインスタンス</param>
        public void Initialize(Game game, GraphicsDeviceManager graphics)
        {
            _game = game;
            _graphics = graphics;
            _spriteBatch = new SpriteBatch(game.GraphicsDevice);

            // 塗りつぶし用ピクセルの生成
            _pixel = new Texture2D(game.GraphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });

            // 仮想画面の生成
            CreateVirtualRenderTargets(Ton.Game.VirtualWidth, Ton.Game.VirtualHeight);
            
            // "Default" グループの作成
            GetOrCreateContentGroup("Default");

            // シェーダーの読み込み（呼び出し側で用意されていると仮定）
            // コンテンツパイプライン経由で "shader/Filter" がある場合など

            // アンチエイリアスの初期設定（デフォルト有効）
            SetAntiAliasing(true, null);
        }

        /// <summary>
        /// 仮想画面用レンダーターゲットを再生成します。
        /// </summary>
        /// <param name="width">仮想画面幅</param>
        /// <param name="height">仮想画面高さ</param>
        private void CreateVirtualRenderTargets(int width, int height)
        {
            if (_game == null) return;

            // 既存ターゲットを明示的に解除してから破棄し、GPU参照不整合を防ぐ
            _game.GraphicsDevice.SetRenderTarget(null);

            _virtualScreen?.Dispose();
            _tempScreen?.Dispose();

            _virtualScreen = new RenderTarget2D(_game.GraphicsDevice, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _tempScreen = new RenderTarget2D(_game.GraphicsDevice, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }

        /// <summary>
        /// 仮想解像度変更時に、内部レンダーターゲットを新しいサイズへ再生成します。
        /// </summary>
        /// <param name="width">仮想画面幅</param>
        /// <param name="height">仮想画面高さ</param>
        public void OnVirtualResolutionChanged(int width, int height)
        {
            if (width <= 0 || height <= 0)
            {
                Ton.Log.Warning($"[Graphics] Invalid virtual resolution: {width}x{height}");
                return;
            }

            if (_game == null || _game.GraphicsDevice == null)
            {
                return;
            }

            CreateVirtualRenderTargets(width, height);
        }

        // ヘルパー: グループ取得・作成
        private ContentGroup GetOrCreateContentGroup(string contentId)
        {
            if (!_contentGroups.ContainsKey(contentId))
            {
                var group = new ContentGroup(_game.Services, "Content");
                group.LastUsed = 0; 
                _contentGroups[contentId] = group;
                Ton.Log.Info($"[Graphics] Created ContentGroup: {contentId}");
            }
            return _contentGroups[contentId];
        }

        /// <summary>
        /// 指定した画像グループ全体の自動アンロードまでの残り時間をリセットします。
        /// 画面でまだ使わない画像も、同じグループであれば保持されます。
        /// </summary>
        /// <param name="contentId">読み込み済みのコンテンツグループID</param>
        /// <returns>該当するグループが存在する場合は true</returns>
        public bool TouchContentGroup(string contentId)
        {
            if (contentId == null || !_contentGroups.TryGetValue(contentId, out var group))
                return false;

            group.LastUsed = _currentFrameTime;
            return true;
        }

        /// <summary>
        /// 終了処理。テクスチャなどのリソースを解放します。
        /// </summary>
        public void Terminate()
        {
            // グループごとの解放
            foreach (var group in _contentGroups.Values)
            {
                group.Manager.Unload();
                group.Manager.Dispose();
            }
            _contentGroups.Clear();

            // 手動管理リソースの解放
            foreach (var res in _resources.Values)
            {
                if (res.IsManual && res.Texture != null && !res.Texture.IsDisposed)
                {
                    res.Texture.Dispose();
                }
            }
            _resources.Clear();
            
            foreach (var rt in _renderTargets.Values) rt.Dispose();
            _renderTargets.Clear();
            
            _virtualScreen?.Dispose();
            _tempScreen?.Dispose();
            _pixel.Dispose();
            _fallbackTexture?.Dispose();
            _spriteBatch.Dispose();
        }

        /// <summary>
        /// 未使用リソースの破棄時間を設定します。
        /// デフォルトは300秒(5分)です。
        /// </summary>
        /// <param name="seconds">秒数</param>
        public void SetCacheTimeout(double seconds)
        {
            _cacheTimeout = seconds;
        }

        /// <summary>
        /// 更新処理。定期的なリソース管理（未使用テクスチャの解放など）やシェイク更新を行います。
        /// </summary>
        public void Update(GameTime gameTime)
        {
            double now = gameTime.TotalGameTime.TotalSeconds;
            _currentFrameTime = now;

            // 10秒ごとにチェック
            if (now - _lastCleanupTime >= 10.0) 
            {
               _lastCleanupTime = now;
               
               // グループごとのクリーンアップ
               List<string> removeGroups = new List<string>();
               foreach (var kvp in _contentGroups)
               {
                   if (string.Equals(kvp.Key, "Default", StringComparison.OrdinalIgnoreCase)) continue; // Defaultは除外
                   
                   if (now - kvp.Value.LastUsed > _cacheTimeout)
                   {
                       removeGroups.Add(kvp.Key);
                   }
               }
               
               foreach (string gid in removeGroups)
               {
                   Unload(gid);
                   Ton.Log.Info($"[Graphics] Auto-released ContentGroup: {gid}");
               }
            }

            // シェイク更新
            if (_shakeTime > 0)
            {
                float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
                _shakeTime -= dt;

                if (_shakeTime <= 0)
                {
                    _shakeTime = 0;
                    _shakeOffset = Vector2.Zero;
                }
                else
                {
                    _shakeTimer -= dt;
                    if (_shakeTimer <= 0)
                    {
                        // 次の更新までの時間をセット
                        float interval = 1.0f / Math.Max(_shakeFrequency, 1.0f); // 0除算防止
                        _shakeTimer += interval;

                        float ox = (Ton.Math.RandF(-1f, 1f)) * _shakeRatioX * Ton.Game.VirtualWidth;
                        float oy = (Ton.Math.RandF(-1f, 1f)) * _shakeRatioY * Ton.Game.VirtualHeight;
                        _shakeOffset = new Vector2(ox, oy);
                    }
                }
            }
        }

        /// <summary>
        /// テクスチャを読み込みます。同じ登録名・パス・グループの場合はキャッシュから返します。
        /// </summary>
        /// <param name="path">読み込む画像ファイルのパス</param>
        /// <param name="name">登録名（キー）</param>
        /// <param name="contentId">所属するコンテンツグループID</param>
        /// <returns>読み込んだテクスチャ</returns>
        /// <exception cref="InvalidOperationException">登録名が別の画像、グループまたは仮想画面と重複しています。</exception>
        public Texture2D LoadTexture(string path, string name, string contentId = "Default")
        {
            if (_renderTargets.ContainsKey(name))
                throw new InvalidOperationException($"[Graphics] '{name}' is already a render target.");

            if (_resources.TryGetValue(name, out var res))
            {
                // 誤った登録で既存グループの寿命を延長しないよう、使用時刻の更新前に確認します。
                if (!_contentGroups.Comparer.Equals(res.ContentId, contentId) ||
                    !string.Equals(res.AssetPath, path, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidOperationException($"[Graphics] Texture '{name}' already registered as '{res.AssetPath}' ({res.ContentId}), requested '{path}' ({contentId}).");

                TouchContentGroup(res.ContentId);
                return res.Texture;
            }

            var group = GetOrCreateContentGroup(contentId);

            // ContentManager経由で読み込み
            try
            {
                Texture2D tex = group.Manager.Load<Texture2D>(path);
                long size = GetTextureSize(tex);
                var info = new ResourceInfo
                {
                    Texture = tex,
                    AssetPath = path,
                    ContentId = contentId,
                    IsManual = false,
                    Size = size
                };
                _resources[name] = info;
                group.ResourceNames.Add(name);

                // Usage更新
                TouchContentGroup(contentId);
                
                _totalTextureMemory += size;
                if (_totalTextureMemory > _maxTextureMemory) _maxTextureMemory = _totalTextureMemory;
                Ton.Log.Info(CreateMemoryLogMessage("Loaded Texture", name, size, contentId));
                
                return tex;
            }
            catch(Exception ex)
            {
                Ton.Log.Error($"Failed to load texture {path}: {ex.Message}");

                // 共有テクスチャ本体ではなく登録名だけをグループの解放対象にします。
                EnsureFallbackTexture();
                _resources[name] = new ResourceInfo
                {
                    Texture = _fallbackTexture,
                    AssetPath = path,
                    ContentId = contentId
                };
                group.ResourceNames.Add(name);
                TouchContentGroup(contentId);

                return _fallbackTexture;
            }
        }

        /// <summary>
        /// 共用のエラーテクスチャを生成する
        /// </summary>
        private void EnsureFallbackTexture()
        {
            if (_fallbackTexture == null)
            {
                int w = 10;
                int h = 10;
                _fallbackTexture = new Texture2D(_game.GraphicsDevice, w, h);
                Color[] data = new Color[w * h];
                for (int i = 0; i < data.Length; ++i) data[i] = Color.Magenta;
                _fallbackTexture.SetData(data);
            }

        }

        /// <summary>
        /// 指定したテクスチャをメモリから解放します。
        /// </summary>
        /// <param name="name">登録名</param>
        /// <summary>
        /// 指定したコンテンツグループのリソースをすべて解放します。
        /// </summary>
        public void Unload(string contentId)
        {
            if (string.Equals(contentId, "Default", StringComparison.OrdinalIgnoreCase))
            {
                Ton.Log.Warning("Cannot unload 'Default' content group.");
                return;
            }

            if (_contentGroups.ContainsKey(contentId))
            {
                var group = _contentGroups[contentId];
                
                // リソース辞書からの削除
                foreach (var resName in group.ResourceNames)
                {
                    if (_resources.ContainsKey(resName))
                    {
                        var res = _resources[resName];
                        _totalTextureMemory -= res.Size;
                        Ton.Log.Info(CreateMemoryLogMessage("Released Texture", resName, res.Size, contentId));
                        
                        // IsManualなものは個別にDisposeが必要だが、通常のTextureはManagerとともに消える
                        // ただし、もしIsManualなものがグループに入っている場合はここでDispose
                        if (res.IsManual && res.Texture != null && !res.Texture.IsDisposed && res.Texture != _fallbackTexture)
                        {
                            res.Texture.Dispose();
                        }
                        
                        _resources.Remove(resName);
                    }
                }

                // ContentManagerのアンロードと破棄
                group.Manager.Unload();
                group.Manager.Dispose();
                
                _contentGroups.Remove(contentId);
                Ton.Log.Info($"[Graphics] Unloaded ContentGroup: {contentId}");
            }
        }
        
        /// <summary>
        /// アイコンの登録名を参照し、未登録の場合だけ同名のパスから読み込みます。
        /// </summary>
        internal Texture2D GetOrLoadTexture(string name)
        {
            return _resources.ContainsKey(name) || _renderTargets.ContainsKey(name)
                ? GetTexture(name) : LoadTexture(name, name);
        }

        // 内部ヘルパー：テクスチャを取得
        private Texture2D GetTexture(string name)
        {
            if (_resources.ContainsKey(name))
            {
                 var res = _resources[name];
                 TouchContentGroup(res.ContentId);
                 return res.Texture;
            }

            // レンダーターゲットも検索対象にする
            if (_renderTargets.ContainsKey(name))
            {
                return _renderTargets[name];
            }

            // 見つからない場合は共有のマゼンタテクスチャを返す
            EnsureFallbackTexture();

            return _fallbackTexture;
        }

        /// <summary>
        /// 指定した画像（またはレンダーターゲット）の幅を取得します。
        /// 見つからない場合は0を返します。
        /// </summary>
        public int GetTextureWidth(string name)
        {
            var tex = GetTexture(name);
            return tex?.Width ?? 0;
        }

        /// <summary>
        /// 指定した画像（またはレンダーターゲット）の高さを取得します。
        /// 見つからない場合は0を返します。
        /// </summary>
        public int GetTextureHeight(string name)
        {
            var tex = GetTexture(name);
            return tex?.Height ?? 0;
        }

        /// <summary>
        /// 現在のデバイスで利用可能な最大テクスチャサイズ（一辺のピクセル数）を取得します。
        /// 初回呼び出し時のみプローブを行い、以後はキャッシュ値を返します。
        /// </summary>
        /// <returns>最大テクスチャサイズ（一辺）</returns>
        public int GetMaxTextureSize()
        {
            if (_cachedMaxTextureSize > 0)
            {
                return _cachedMaxTextureSize;
            }

            _cachedMaxTextureSize = ProbeMaxTextureSize();
            Ton.Log.Info($"[Graphics] MaxTextureSize: {_cachedMaxTextureSize}");
            return _cachedMaxTextureSize;
        }

        /// <summary>
        /// DrawExと同じ座標変換ルールで、仮想座標が指しているテクスチャ座標を取得します。
        /// </summary>
        /// <param name="virtualPoint">仮想画面上の座標</param>
        /// <param name="toX">DrawExに渡す中心X</param>
        /// <param name="toY">DrawExに渡す中心Y</param>
        /// <param name="fromX">DrawExに渡す切り出し元X</param>
        /// <param name="fromY">DrawExに渡す切り出し元Y</param>
        /// <param name="w">DrawExに渡す切り出し幅</param>
        /// <param name="h">DrawExに渡す切り出し高さ</param>
        /// <param name="param">DrawExに渡す拡張パラメータ</param>
        /// <param name="texturePoint">取得したテクスチャ座標（成功時）</param>
        /// <returns>対象内ならtrue、対象外または計算不能ならfalse</returns>
        public bool TryGetTexturePointFromDrawEx(
            Vector2 virtualPoint,
            float toX,
            float toY,
            int fromX,
            int fromY,
            int w,
            int h,
            TonDrawParamEx param,
            out Point texturePoint)
        {
            texturePoint = Point.Zero;

            if (w <= 0 || h <= 0)
            {
                return false;
            }

            if (!TryBuildDrawExMatrix(toX, toY, w, h, param, out Matrix drawMatrix)) return false;

            Matrix inverseMatrix;
            Matrix.Invert(ref drawMatrix, out inverseMatrix);
            Vector2 localPoint = Vector2.Transform(virtualPoint, inverseMatrix);

            if (!float.IsFinite(localPoint.X) || !float.IsFinite(localPoint.Y) || localPoint.X < 0.0f || localPoint.Y < 0.0f || localPoint.X >= w || localPoint.Y >= h)
            {
                return false;
            }

            int srcX = fromX + (int)Math.Floor(localPoint.X);
            int srcY = fromY + (int)Math.Floor(localPoint.Y);
            texturePoint = new Point(srcX, srcY);
            return true;
        }

        /// <summary>切り出し範囲内のテクスチャ座標を DrawEx の描画先座標に変換します。画素中央は整数座標に 0.5 を加えて指定します。</summary>
        public bool TryGetDrawExPointFromTexture(Vector2 texturePoint, float toX, float toY,
            int fromX, int fromY, int w, int h, TonDrawParamEx param, out Vector2 virtualPoint)
        {
            virtualPoint = Vector2.Zero;
            Vector2 local = texturePoint - new Vector2(fromX, fromY);
            if (!(local.X >= 0 && local.Y >= 0 && local.X < w && local.Y < h)) return false;
            if (!TryBuildDrawExMatrix(toX, toY, w, h, param, out Matrix matrix)) return false;
            virtualPoint = Vector2.Transform(local, matrix);
            return true;
        }

        /// <summary>DrawEx と同じ中心、反転、拡縮、回転を使う正逆変換共通の行列を作ります。</summary>
        private static bool TryBuildDrawExMatrix(float toX, float toY, int w, int h, TonDrawParamEx param, out Matrix drawMatrix)
        {
            drawMatrix = Matrix.Identity;
            if (!float.IsFinite(toX) || !float.IsFinite(toY)) return false;
            TonDrawParamEx p = param ?? new TonDrawParamEx();

            float scaleX = p.ScaleX * (p.FlipH ? -1.0f : 1.0f);
            float scaleY = p.ScaleY * (p.FlipV ? -1.0f : 1.0f);
            if (Math.Abs(scaleX) <= 0.000001f || Math.Abs(scaleY) <= 0.000001f)
            {
                return false;
            }

            drawMatrix = Matrix.CreateTranslation(-w / 2.0f, -h / 2.0f, 0.0f)
                * Matrix.CreateScale(scaleX, scaleY, 1.0f)
                * Matrix.CreateRotationZ(p.Angle)
                * Matrix.CreateTranslation(toX, toY, 0.0f);

            // 逆行列が作れない（退化変換）ケースを弾く。
            float determinant = drawMatrix.Determinant();
            if (!float.IsFinite(determinant) || Math.Abs(determinant) <= 0.000001f)
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// GraphicsProfileに基づく保守的な最大テクスチャサイズを取得します。
        /// </summary>
        /// <returns>保守的な最大サイズ</returns>
        private int GetGraphicsProfileFallbackMaxTextureSize()
        {
            GraphicsProfile profile = _graphics?.GraphicsProfile ?? GraphicsProfile.Reach;
            return profile == GraphicsProfile.HiDef ? 4096 : 2048;
        }

        /// <summary>
        /// 指定サイズの正方テクスチャ作成可否を確認します。
        /// </summary>
        /// <param name="size">確認サイズ</param>
        /// <returns>作成できる場合true</returns>
        private bool TryCreateTextureForProbe(int size)
        {
            if (size <= 0 || _game?.GraphicsDevice == null)
            {
                return false;
            }

            Texture2D probeTexture = null;
            try
            {
                probeTexture = new Texture2D(_game.GraphicsDevice, size, size, false, SurfaceFormat.Color);
                return true;
            }
            catch (Exception ex)
            {
                Ton.Log.Warning($"[Graphics] MaxTexture probe failed at {size}px: {ex.Message}");
                return false;
            }
            finally
            {
                probeTexture?.Dispose();
            }
        }

        /// <summary>
        /// 現在のデバイスで利用可能な最大テクスチャサイズをプローブします。
        /// </summary>
        /// <returns>最大サイズ</returns>
        private int ProbeMaxTextureSize()
        {
            int fallback = GetGraphicsProfileFallbackMaxTextureSize();
            if (_game?.GraphicsDevice == null)
            {
                return fallback;
            }

            int knownGood;
            int knownBad = 0;

            if (TryCreateTextureForProbe(fallback))
            {
                knownGood = fallback;

                // まず倍々で上限側を探索し、上限失敗点（knownBad）を見つける。
                const int probeLimit = 16384;
                int probeSize = fallback;
                while (probeSize < probeLimit)
                {
                    int next = Math.Min(probeSize * 2, probeLimit);
                    if (next == probeSize)
                    {
                        break;
                    }

                    if (TryCreateTextureForProbe(next))
                    {
                        knownGood = next;
                        probeSize = next;
                        continue;
                    }

                    knownBad = next;
                    break;
                }
            }
            else
            {
                knownGood = 1;
                knownBad = fallback;
            }

            if (knownBad == 0)
            {
                return Math.Max(knownGood, 1);
            }

            // knownGood < answer < knownBad の範囲を二分探索する。
            int left = knownGood + 1;
            int right = knownBad - 1;
            while (left <= right)
            {
                int mid = left + ((right - left) / 2);
                if (TryCreateTextureForProbe(mid))
                {
                    knownGood = mid;
                    left = mid + 1;
                }
                else
                {
                    right = mid - 1;
                }
            }

            return Math.Max(knownGood, 1);
        }

        /// <summary>
        /// 描画先（レンダーターゲット）を設定します。
        /// </summary>
        /// <param name="targetName">ターゲット名（nullの場合は仮想画面）</param>
        public void SetRenderTarget(string targetName = null)
        {
            Require2D();
            if (targetName != null && !_renderTargets.ContainsKey(targetName))
            {
                Ton.Log.Error($"[Graphics] SetRenderTarget failed: target '{targetName}' not found.");
                return;
            }

            _spriteBatch.End(); // 前の描画をフラッシュ
            _currentTargetName = targetName;
            
            if (targetName == null)
            {
                _game.GraphicsDevice.SetRenderTarget(_virtualScreen);
            }
            else
            {
                _game.GraphicsDevice.SetRenderTarget(_renderTargets[targetName]);
            }
            
            Begin(); // 描画再開
        }

        /// <summary>
        /// 指定したレンダーターゲットが存在するかどうかを返します。
        /// </summary>
        /// <param name="targetName">登録名</param>
        /// <returns>存在する場合はtrue</returns>
        public bool HasRenderTarget(string targetName)
        {
            return _renderTargets.ContainsKey(targetName);
        }

        /// <summary>
        /// 新しいレンダーターゲットを作成します。
        /// </summary>
        /// <param name="targetName">登録名</param>
        /// <param name="width">幅</param>
        /// <param name="height">高さ</param>
        public void CreateRenderTarget(string targetName, int width, int height)
        {
             if (_resources.ContainsKey(targetName))
                 throw new InvalidOperationException($"[Graphics] '{targetName}' is already a texture.");

             var rt = new RenderTarget2D(_game.GraphicsDevice, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
             if (_renderTargets.ContainsKey(targetName)) ReleaseRenderTarget(targetName);
             _renderTargets[targetName] = rt;

             // レンダーターゲットもメモリとしてカウント（管理リストに入れないのでリーク注意だが、ここでは生成時のみログ）
             long size = GetTextureSize(rt);
             _totalTextureMemory += size;
             if (_totalTextureMemory > _maxTextureMemory) _maxTextureMemory = _totalTextureMemory;
             Ton.Log.Info(CreateMemoryLogMessage("Created RenderTarget", targetName, size));
        }

        /// <summary>
        /// 指定したレンダーターゲットを解放します。
        /// </summary>
        /// <param name="targetName">登録名</param>
        /// <summary>
        /// 指定したレンダーターゲットを解放します。
        /// </summary>
        /// <param name="targetName">登録名</param>
        public void ReleaseRenderTarget(string targetName)
        {
            if (_renderTargets.ContainsKey(targetName))
            {
                if (string.Equals(targetName, _currentTargetName, StringComparison.OrdinalIgnoreCase)) SetRenderTarget();
                var rt = _renderTargets[targetName];
                long size = GetTextureSize(rt);
                
                if (rt != null && !rt.IsDisposed)
                    rt.Dispose();
                
                _renderTargets.Remove(targetName);
                
                _totalTextureMemory -= size;
                Ton.Log.Info(CreateMemoryLogMessage("Released RenderTarget", targetName, size));
            }
        }

        /// <summary>
        /// 指定したレンダーターゲット（nullの場合はデフォルトの仮想画面）に対するアンチエイリアス（線形補間サンプラー）の使用切り替えを設定します。
        /// 次の Begin() 呼び出しから適用されます。
        /// </summary>
        /// <param name="enabled">trueなら有効、falseなら無効（ドット絵向け）</param>
        /// <param name="targetName">対象のレンダーターゲット名（nullの場合はデフォルトの仮想画面）</param>
        public void SetAntiAliasing(bool enabled, string targetName = null)
        {
            string key = targetName ?? "__virtual__";
            _targetUseAA[key] = enabled;
        }

        /// <summary>
        /// 指定したレンダーターゲット（nullの場合はデフォルトの仮想画面）のアンチエイリアス設定値を取得します。
        /// </summary>
        /// <param name="targetName">対象のレンダーターゲット名（nullの場合はデフォルトの仮想画面）</param>
        /// <returns>有効な場合true</returns>
        public bool GetAntiAliasing(string targetName = null)
        {
            string key = targetName ?? "__virtual__";
            if (_targetUseAA.TryGetValue(key, out bool enabled))
            {
                return enabled;
            }
            return false;
        }

        /// <summary>
        /// 現在設定されているブレンドステート（合成モード）を取得します。
        /// </summary>
        /// <returns>現在のブレンドステート</returns>
        public TonBlendState GetBlendState()
        {
            return _currentBlendState;
        }

        /// <summary>
        /// 画面を単色でクリアします。
        /// </summary>
        /// <param name="color">クリアする色（省略時は黒）</param>
        public void Clear(Color? color = null)
        {
            Require2D();
            _game.GraphicsDevice.Clear(color ?? Color.Black);
        }

        /// <summary>
        /// 描画の開始を行います。通常は Ton.Draw から呼び出されます。
        /// デフォルトで AlphaBlend が適用されます。
        /// </summary>
        public void Begin()
        {
            Require2D();
            // ターゲットが設定されていない（デフォルト）の場合、毎フレーム仮想画面をセットする必要がある
            // (End()でバックバッファに戻されているため)
            if (_currentTargetName == null)
            {
                 _game.GraphicsDevice.SetRenderTarget(_virtualScreen);
            }

            var sampler = GetAntiAliasing(_currentTargetName) ? SamplerState.LinearClamp : SamplerState.PointClamp;
            
            // 画面シェイク用の行列適用（メイン画面描画時のみ）
            Matrix transform = Matrix.Identity;
            if (_currentTargetName == null)
            {
                 transform = Matrix.CreateTranslation(_shakeOffset.X, _shakeOffset.Y, 0);
            }

            _currentBlendState = TonBlendState.AlphaBlend; // デフォルト設定
            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, sampler, null, null, null, transform);
            BatchActive = true;
        }

        /// <summary>
        /// ブレンドステート（合成モード）を変更します。
        /// 一度現在のバッチを終了(End)し、新しい設定で開始(Begin)します。
        /// </summary>
        /// <param name="blend">適用するブレンドステート</param>
        public void SetBlendState(TonBlendState blend)
        {
            Require2D();
            _spriteBatch.End();
            var sampler = GetAntiAliasing(_currentTargetName) ? SamplerState.LinearClamp : SamplerState.PointClamp;
            Matrix transform = Matrix.Identity;
            if (_currentTargetName == null)
            {
                 transform = Matrix.CreateTranslation(_shakeOffset.X, _shakeOffset.Y, 0);
            }
            
            _currentBlendState = blend;
            _spriteBatch.Begin(SpriteSortMode.Deferred, blend.State, sampler, null, null, null, transform);
        }

        /// <summary>
        /// 描画の終了を行います。
        /// 仮想画面への描画を行っていた場合、ここで実際の画面への転送とフィルター適用が行われます。
        /// </summary>

        public void End()
        {
            Require2D();
            _spriteBatch.End();
            BatchActive = false;
            
            // 仮想画面への描画が終わった場合、それをバックバッファ（実画面）へ描画する
            if (_currentTargetName == null)
            {
                // 最後のフィルターだけ実画面への転送時に適用します。
                RenderTarget2D source = _virtualScreen;
                if (_currentFilters.Count > 1)
                {
                    // パス1: VirtualScreen -> TempScreen (Filter 0)
                    _game.GraphicsDevice.SetRenderTarget(_tempScreen);
                    _game.GraphicsDevice.Clear(Color.Transparent);
                    Effect effect = PrepareFilterEffect(_currentFilters[0], Ton.Game.VirtualWidth, Ton.Game.VirtualHeight);
                    _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null, effect);
                    _spriteBatch.Draw(_virtualScreen, new Rectangle(0, 0, Ton.Game.VirtualWidth, Ton.Game.VirtualHeight), Color.White);
                    _spriteBatch.End();

                    source = _tempScreen;
                    RenderTarget2D dest = _virtualScreen;

                    // パス2以降: Source -> Dest (Filter i)
                    for (int i = 1; i < _currentFilters.Count - 1; i++)
                    {
                        // Ton.Log.Info($"[DEBUG] Pass {i} Start.");
                        
                        _game.GraphicsDevice.SetRenderTarget(dest);
                        _game.GraphicsDevice.Clear(Color.Transparent);
                        Effect e = PrepareFilterEffect(_currentFilters[i], Ton.Game.VirtualWidth, Ton.Game.VirtualHeight);
                        
                        _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null, e);
                        _spriteBatch.Draw(source, new Rectangle(0, 0, Ton.Game.VirtualWidth, Ton.Game.VirtualHeight), Color.White);
                        _spriteBatch.End();
                        
                        // Swap targets for next pass
                        var temp = source; source = dest; dest = temp;
                    }
                }

                // 中間パスで背景が消えないよう、実画面のクリアと背景描画は最後の一度だけ行います。
                _game.GraphicsDevice.SetRenderTarget(null);
                _game.GraphicsDevice.Clear(Color.Black);
                DrawPendingBackBufferBackground();
                Effect finalEffect = _currentFilters.Count == 0 ? null :
                    PrepareFilterEffect(_currentFilters[_currentFilters.Count - 1], Ton.Game.VirtualWidth, Ton.Game.VirtualHeight);
                var destRect = Ton.Game.GetScreenDestinationRect();
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null, finalEffect);
                _spriteBatch.Draw(source, destRect, Color.White);
                _spriteBatch.End();
                ClearPendingBackBufferBackground();
            }
            else
            {
            }
        }

        /// <summary>
        /// SpriteBatchを一時中断します。
        /// Primitive描画など、SpriteBatch以外で描画する前に呼び出します。
        /// End()と異なり、画面への転送やフィルター処理は行いません。
        /// </summary>
        public void SuspendBatch()
        {
            Require2D();
            _spriteBatch.End();
            BatchActive = false;
        }

        /// <summary>
        /// 中断したSpriteBatchを再開します。
        /// 直前のブレンドステートやTransformを維持して開始します。
        /// </summary>
        public void ResumeBatch()
        {
            Require2D();
            var sampler = GetAntiAliasing(_currentTargetName) ? SamplerState.LinearClamp : SamplerState.PointClamp;
            
            Matrix transform = Matrix.Identity;
            if (_currentTargetName == null)
            {
                 transform = Matrix.CreateTranslation(_shakeOffset.X, _shakeOffset.Y, 0);
            }

            // _currentBlendStateはSuspend前のものが残っている前提
            if (_currentBlendState == null) _currentBlendState = TonBlendState.AlphaBlend;

            _spriteBatch.Begin(SpriteSortMode.Deferred, _currentBlendState.State, sampler, null, null, null, transform);
            BatchActive = true;
        }

        /// <summary>
        /// フィルターエフェクトを準備し、適用するEffectを返します。
        /// </summary>
        private Effect PrepareFilterEffect(TonFilterParam filter, int width, int height)
        {
            if (filter == null || filter.Type == ScreenFilterType.None) return null;

            // エフェクトの遅延読み込み
            if (_mainEffect == null)
            {
                try { _mainEffect = _game.Content.Load<Effect>("shader/Filter"); } 
                catch (Exception ex)
                {
                    Ton.Log.Error($"Failed to load shader/Filter: {ex.Message}");
                    return null;
                }
            }

            if (_mainEffect != null)
            {
                _mainEffect.Parameters["FilterType"]?.SetValue((float)filter.Type);
                _mainEffect.Parameters["Amount"]?.SetValue(filter.Amount);
                _mainEffect.Parameters["Resolution"]?.SetValue(new Vector2(width, height));
                _mainEffect.Parameters["Time"]?.SetValue((float)Ton.Game.TotalGameTime.TotalSeconds);
                return _mainEffect;
            }

            return null;
        }

        /// <summary>
        /// 複数フィルタ適用のためのヘルパーメソッド。
        /// フィルタ処理を行い、最終描画に使用するテクスチャとエフェクトを返します。
        /// </summary>
        private Texture2D ApplyMultiPassFilters(Texture2D source, Rectangle sourceRect, List<TonFilterParam> filters, out List<RenderTarget2D> garbage, out Effect finalEffect)
        {
            garbage = new List<RenderTarget2D>();
            finalEffect = null;

            if (filters == null || filters.Count == 0) return source;

            int w = sourceRect.Width;
            int h = sourceRect.Height;

            // 1つだけの場合は、最終描画時にEffectを適用するため、ここでは何もしない
            if (filters.Count == 1)
            {
                finalEffect = PrepareFilterEffect(filters[0], w, h);
                return source;
            }

            // 複数パス処理
            // Pass 1: Source(sourceRect) -> TempRT(0,0,w,h)
            
            // 現在のレンダーターゲット保存
            var oldRenderTargets = _game.GraphicsDevice.GetRenderTargets();

            // Pass 1
            // 主画面より大きい場合の欠けや、小さい場合のフィルタの UV ずれを防止。
            var firstPass = _tempScreen;
            if (w != firstPass.Width || h != firstPass.Height)
            {
                firstPass = new RenderTarget2D(_game.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
                garbage.Add(firstPass);
            }
            _game.GraphicsDevice.SetRenderTarget(firstPass);
            _game.GraphicsDevice.Clear(Color.Transparent);
            Effect e0 = PrepareFilterEffect(filters[0], w, h);
            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null, e0);
            _spriteBatch.Draw(source, new Rectangle(0, 0, w, h), sourceRect, Color.White);
            _spriteBatch.End();

            RenderTarget2D currentIn = firstPass;

            // Pass 2..N-1
            for (int i = 1; i < filters.Count - 1; i++)
            {
                var newRt = new RenderTarget2D(_game.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
                garbage.Add(newRt);

                _game.GraphicsDevice.SetRenderTarget(newRt);
                _game.GraphicsDevice.Clear(Color.Transparent);
                Effect ei = PrepareFilterEffect(filters[i], w, h);

                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null, ei);
                _spriteBatch.Draw(currentIn, new Rectangle(0, 0, w, h), new Rectangle(0, 0, w, h), Color.White);
                _spriteBatch.End();

                currentIn = newRt;
            }

            // Restore original targets
            _game.GraphicsDevice.SetRenderTargets(oldRenderTargets);

            // Prepare final effect (Last filter)
            finalEffect = PrepareFilterEffect(filters[filters.Count - 1], w, h);
            
            return currentIn;
        }

        /// <summary>
        /// 指定された画像のフィルタ一覧を取得します。
        /// </summary>
        private List<TonFilterParam> GetTargetFilters(string imageName)
        {
            if (_targetFilters.TryGetValue(imageName, out var fList) && fList != null && fList.Count > 0)
            {
                return fList;
            }
            return null;
        }

        /// <summary>
        /// フィルタ適用描画の共通実行メソッド。
        /// </summary>
        private void ExecuteDrawWithFilter(Texture2D tex, Rectangle src, List<TonFilterParam> filters, Action<Texture2D, Rectangle> drawAction)
        {
             _spriteBatch.End();

             List<RenderTarget2D> garbage;
             Effect finalEffect;
             Texture2D drawTex = ApplyMultiPassFilters(tex, src, filters, out garbage, out finalEffect);
             
             // 描画元矩形の調整（フィルタ済みテクスチャは(0,0,w,h)にトリミングされているため）
             Rectangle drawSrc = (drawTex == tex) ? src : new Rectangle(0, 0, src.Width, src.Height);

             // 現在のステートで開始
             var sampler = GetAntiAliasing(_currentTargetName) ? SamplerState.LinearClamp : SamplerState.PointClamp;
             Matrix transform = Matrix.Identity;
             if (_currentTargetName == null) transform = Matrix.CreateTranslation(_shakeOffset.X, _shakeOffset.Y, 0);

             _spriteBatch.Begin(SpriteSortMode.Deferred, _currentBlendState.State, sampler, null, null, finalEffect, transform);

             // 描画アクション実行
             drawAction(drawTex, drawSrc);

             _spriteBatch.End();

             // ステート復元
             _spriteBatch.Begin(SpriteSortMode.Deferred, _currentBlendState.State, sampler, null, null, null, transform);
             
             foreach(var g in garbage) g.Dispose();
        }

        /// <summary>
        /// 画像全体をそのまま描画します。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="toX">描画先X座標</param>
        /// <param name="toY">描画先Y座標</param>
        /// <param name="param">描画パラメータ（省略可）</param>
        public void Draw(string imageName, int toX, int toY, TonDrawParam param = null)
        {
            var tex = GetTexture(imageName);
            // 内部Drawを呼び出す
            // (GetTextureで取得したテクスチャのサイズを使用)
            Draw(imageName, toX, toY, 0, 0, tex.Width, tex.Height, param);
        }

        /// <summary>
        /// 通常の画像描画を行います（矩形指定）。
        /// </summary>
        /// <param name="imageName">画像名（ファイルパス）</param>
        /// <param name="toX">描画先X座標（画面上の位置）</param>
        /// <param name="toY">描画先Y座標（画面上の位置）</param>
        /// <param name="fromX">転送元X座標（テクスチャ上の位置）</param>
        /// <param name="fromY">転送元Y座標（テクスチャ上の位置）</param>
        /// <param name="w">幅</param>
        /// <param name="h">高さ</param>
        /// <param name="param">描画パラメータ（色、透明度、反転）</param>
        public void Draw(string imageName, int toX, int toY, int fromX, int fromY, int w, int h, TonDrawParam param = null)
        {
            var tex = GetTexture(imageName);
            if (param == null) param = new TonDrawParam();

            // クリッピング処理: 画面外なら描画しない
            if (toX + w <= 0 || toX >= CurrentTargetWidth ||
                toY + h <= 0 || toY >= CurrentTargetHeight)
            {
                return;
            }
            
            SpriteEffects effects = SpriteEffects.None;
            if (param.FlipH) effects |= SpriteEffects.FlipHorizontally;
            if (param.FlipV) effects |= SpriteEffects.FlipVertically;

            Rectangle src = new Rectangle(fromX, fromY, w, h);
            var filters = GetTargetFilters(imageName);

            if (filters != null)
            {
                ExecuteDrawWithFilter(tex, src, filters, (drawTex, drawSrc) => 
                {
                    _spriteBatch.Draw(drawTex, new Vector2(toX, toY), drawSrc, param.Color * param.Alpha, 0f, Vector2.Zero, 1.0f, effects, 0f);
                });
            }
            else
            {
                _spriteBatch.Draw(tex, new Vector2(toX, toY), src, param.Color * param.Alpha, 0f, Vector2.Zero, 1.0f, effects, 0f);
            }
        }

        /// <summary>
        /// 画像をアスペクト比を維持して画面いっぱいに描画します（背景用）。
        /// 画面サイズに合わせて自動的にスケーリングし、中央に配置します。
        /// 隙間ができないように計算上少しだけ大きめに描画します。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="param">描画パラメータ（省略可）</param>
        public void DrawBackground(string imageName, TonDrawParam param = null)
        {
            var tex = GetTexture(imageName);
            if (param == null) param = new TonDrawParam();

            int vw = CurrentTargetWidth;
            int vh = CurrentTargetHeight;

            // スケール計算: 画面を覆う最小のスケールを採用 (Math.Max)
            float scaleX = (float)vw / tex.Width;
            float scaleY = (float)vh / tex.Height;
            float scale = Math.Max(scaleX, scaleY);
            
            // ずれ防止で少し大きめに
            // scaleの精度問題での隙間回避のため、ピクセル単位での調整も含めるが
            // DrawExはScaleベースなので、scale自体をほんの少し大きくするか、
            // あるいは DrawEx に投げる際の scale を工夫する
            // ここではシンプルに scale を使用する（DrawEx側で中心描画されるため、わずかな隙間は周辺に出るが、アスペクト比維持Fillなら問題ないはず）
            // 念のため 0.1% 増やす
            scale *= 1.001f;

            // DrawEx に委譲
            // DrawEx は中心基準で描画する
            TonDrawParamEx paramEx = new TonDrawParamEx
            {
                Color = param.Color,
                Alpha = param.Alpha,
                FlipH = param.FlipH,
                FlipV = param.FlipV,
                ScaleX = scale,
                ScaleY = scale,
                Angle = 0f
            };

            DrawEx(imageName, vw / 2.0f, vh / 2.0f, 0, 0, tex.Width, tex.Height, paramEx);
        }

        /// <summary>
        /// 本画面（バックバッファ）に背景描画を予約します。
        /// 実際の描画は End() 内で、仮想画面の転送前に行われます。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="param">描画パラメータ（省略可）</param>
        public void DrawBackgroundToBackBuffer(string imageName, TonDrawParam param = null)
        {
            if (string.IsNullOrWhiteSpace(imageName))
            {
                Ton.Log.Warning("[Graphics] DrawBackgroundToBackBuffer: imageName is null or empty.");
                return;
            }

            TonDrawParam source = param ?? new TonDrawParam();
            _pendingBackBufferBgName = imageName;
            _pendingBackBufferBgParam = new TonDrawParam
            {
                Alpha = source.Alpha,
                Color = source.Color,
                FlipH = source.FlipH,
                FlipV = source.FlipV
            };
        }

        /// <summary>
        /// バックバッファ背景描画の予約を消去します。
        /// </summary>
        private void ClearPendingBackBufferBackground()
        {
            _pendingBackBufferBgName = null;
            _pendingBackBufferBgParam = null;
        }

        /// <summary>
        /// 予約された背景をバックバッファへ描画します。
        /// </summary>
        private void DrawPendingBackBufferBackground()
        {
            if (string.IsNullOrEmpty(_pendingBackBufferBgName))
            {
                return;
            }

            var tex = GetTexture(_pendingBackBufferBgName);
            if (tex == null || tex.IsDisposed || tex.Width <= 0 || tex.Height <= 0)
            {
                return;
            }

            TonDrawParam param = _pendingBackBufferBgParam ?? new TonDrawParam();
            int bw = _game.GraphicsDevice.PresentationParameters.BackBufferWidth;
            int bh = _game.GraphicsDevice.PresentationParameters.BackBufferHeight;
            if (bw <= 0 || bh <= 0)
            {
                return;
            }

            Rectangle src = CalculateAspectFillSourceRect(tex.Width, tex.Height, bw, bh);
            SpriteEffects effects = SpriteEffects.None;
            if (param.FlipH) effects |= SpriteEffects.FlipHorizontally;
            if (param.FlipV) effects |= SpriteEffects.FlipVertically;

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null, null);
            _spriteBatch.Draw(tex, new Rectangle(0, 0, bw, bh), src, param.Color * param.Alpha, 0f, Vector2.Zero, effects, 0f);
            _spriteBatch.End();
        }

        /// <summary>
        /// Aspect Fill のためのソース矩形を計算します。
        /// </summary>
        private Rectangle CalculateAspectFillSourceRect(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
        {
            float sourceAspect = (float)sourceWidth / sourceHeight;
            float targetAspect = (float)targetWidth / targetHeight;

            if (sourceAspect > targetAspect)
            {
                int cropWidth = Math.Clamp((int)Math.Round(sourceHeight * targetAspect), 1, sourceWidth);
                int cropX = (sourceWidth - cropWidth) / 2;
                return new Rectangle(cropX, 0, cropWidth, sourceHeight);
            }
            else
            {
                int cropHeight = Math.Clamp((int)Math.Round(sourceWidth / targetAspect), 1, sourceHeight);
                int cropY = (sourceHeight - cropHeight) / 2;
                return new Rectangle(0, cropY, sourceWidth, cropHeight);
            }
        }

        /// <summary>
        /// 拡張パラメータを用いた画像描画を行います（回転・拡大縮小対応）。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="toX">描画先X座標</param>
        /// <param name="toY">描画先Y座標</param>
        /// <param name="fromX">転送元X座標</param>
        /// <param name="fromY">転送元Y座標</param>
        /// <param name="w">幅</param>
        /// <param name="h">高さ</param>
        /// <param name="param">拡張描画パラメータ</param>
        public void DrawEx(string imageName, float toX, float toY, int fromX, int fromY, int w, int h, TonDrawParamEx param)
        {
             var tex = GetTexture(imageName);
             if (param == null) param = new TonDrawParamEx();

            SpriteEffects effects = SpriteEffects.None;
            if (param.FlipH) effects |= SpriteEffects.FlipHorizontally;
            if (param.FlipV) effects |= SpriteEffects.FlipVertically;

            Rectangle src = new Rectangle(fromX, fromY, w, h);
            Vector2 origin = new Vector2(w / 2f, h / 2f); // 原点を中心に設定
            Vector2 scale = new Vector2(param.ScaleX, param.ScaleY);

            var filters = GetTargetFilters(imageName);

            if (filters != null)
            {
                ExecuteDrawWithFilter(tex, src, filters, (drawTex, drawSrc) =>
                {
                    _spriteBatch.Draw(drawTex, new Vector2(toX, toY), drawSrc, param.Color * param.Alpha, param.Angle, origin, scale, effects, 0f);
                });
            }
            else
            {
                _spriteBatch.Draw(tex, new Vector2(toX, toY), src, param.Color * param.Alpha, param.Angle, origin, scale, effects, 0f);
            }
        }

        /// <summary>
        /// アニメーション状態を使用した描画を行います。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="x">描画先X座標</param>
        /// <param name="y">描画先Y座標</param>
        /// <param name="anim">アニメーション状態</param>
        /// <param name="param">描画パラメータ</param>
        public void DrawAnim(string imageName, int x, int y, TonAnimState anim, TonDrawParam param = null)
        {
             var tex = GetTexture(imageName);
             if (param == null) param = new TonDrawParam();
             
             // クリッピング処理
             Rectangle src = anim.GetSourceRect();
             if (x + src.Width <= 0 || x >= CurrentTargetWidth ||
                 y + src.Height <= 0 || y >= CurrentTargetHeight)
             {
                 return;
             }

             SpriteEffects effects = SpriteEffects.None;
             if (param.FlipH) effects |= SpriteEffects.FlipHorizontally;
             if (param.FlipV) effects |= SpriteEffects.FlipVertically;

             // アニメーション状態からソース矩形を取得して描画
             var filters = GetTargetFilters(imageName);

             if (filters != null)
             {
                 ExecuteDrawWithFilter(tex, src, filters, (drawTex, drawSrc) =>
                 {
                     _spriteBatch.Draw(drawTex, new Vector2(x, y), drawSrc, param.Color * param.Alpha, 0f, Vector2.Zero, 1.0f, effects, 0f);
                 });
             }
             else
             {
                 _spriteBatch.Draw(tex, new Vector2(x, y), src, param.Color * param.Alpha, 0f, Vector2.Zero, 1.0f, effects, 0f);
             }
        }

        /// <summary>
        /// アニメーション状態を使用した拡張描画を行います。
        /// </summary>
        /// <param name="imageName">画像名</param>
        /// <param name="x">描画先X座標</param>
        /// <param name="y">描画先Y座標</param>
        /// <param name="anim">アニメーション状態</param>
        /// <param name="param">拡張描画パラメータ</param>
        public void DrawAnimEx(string imageName, float x, float y, TonAnimState anim, TonDrawParamEx param)
        {
            var tex = GetTexture(imageName);
             if (param == null) param = new TonDrawParamEx();
             
             SpriteEffects effects = SpriteEffects.None;
             if (param.FlipH) effects |= SpriteEffects.FlipHorizontally;
             if (param.FlipV) effects |= SpriteEffects.FlipVertically;

             Rectangle src = anim.GetSourceRect();
             Vector2 origin = new Vector2(src.Width / 2f, src.Height / 2f);
             Vector2 scale = new Vector2(param.ScaleX, param.ScaleY);

             var filters = GetTargetFilters(imageName);

             if (filters != null)
             {
                 ExecuteDrawWithFilter(tex, src, filters, (drawTex, drawSrc) =>
                 {
                     _spriteBatch.Draw(drawTex, new Vector2(x, y), drawSrc, param.Color * param.Alpha, param.Angle, origin, scale, effects, 0f);
                 });
             }
             else
             {
                 _spriteBatch.Draw(tex, new Vector2(x, y), src, param.Color * param.Alpha, param.Angle, origin, scale, effects, 0f);
             }
        }

        // フォント管理
        private Dictionary<string, SpriteFont> _fonts = new Dictionary<string, SpriteFont>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// フォントを読み込みます。
        /// </summary>
        /// <param name="path">コンテンツパス（例: "font/default"）</param>
        /// <param name="name">登録ID（デフォルトフォントは"default"を使用してください）</param>
        public void LoadFont(string path, string name)
        {
            try
            {
                if (_fonts.ContainsKey(name)) return;

                var font = _game.Content.Load<SpriteFont>(path);
                _fonts[name] = font;
                
                // フォントテクスチャのサイズ加算
                if (font.Texture != null)
                {
                    long size = GetTextureSize(font.Texture);
                    _totalTextureMemory += size;
                    if (_totalTextureMemory > _maxTextureMemory) _maxTextureMemory = _totalTextureMemory;
                    Ton.Log.Info(CreateMemoryLogMessage("Loaded Font", name, size));
                }
                
                // 現在のデフォルトフォントIDと一致する場合、またはまだデフォルトフォントがない場合、これをデフォルトとする
                if (string.Equals(name, _defaultFontId, StringComparison.OrdinalIgnoreCase) || _defaultFont == null)
                {
                    _defaultFont = font;
                }
            }
            catch (Exception ex)
            {
                Ton.Log.Error($"Failed to load font '{path}': {ex.Message}");
            }
        }

        /// <summary>
        /// デフォルトフォント（fontId省略時または"default"指定時に使われるフォント）を切り替えます。
        /// 初期化前に呼ばれた場合はフォントIDを予約し、初期化後のロード時に反映します。
        /// 未ロードの場合は "font/{fontId}" からの自動ロードを試み、失敗時は "default" へフォールバックします。
        /// </summary>
        /// <param name="fontId">切り替え先のフォントID（例: "default", "default_tc", "default_sc"）</param>
        /// <returns>指定したフォントへ切り替え（または予約）できた場合は true、フォールバックまたは失敗時は false</returns>
        public bool SetDefaultFont(string fontId)
        {
            string targetId = string.IsNullOrWhiteSpace(fontId) ? "default" : fontId.Trim();

            // 初期化前に呼ばれた場合は、読み込み予約としてIDのみ保持する
            if (_game == null && !_fonts.ContainsKey(targetId))
            {
                _defaultFontId = targetId;
                return true;
            }

            // 未ロードの場合は Content からオンデマンドロードを試みる
            if (!_fonts.ContainsKey(targetId) && _game != null)
            {
                LoadFont($"font/{targetId}", targetId);
            }

            if (_fonts.TryGetValue(targetId, out var targetFont))
            {
                _defaultFont = targetFont;
                _defaultFontId = targetId;
                return true;
            }

            // 指定フォントが利用できない場合は "default" へフォールバックする
            Ton.Log.Warning($"SetDefaultFont: Font '{targetId}' could not be loaded. Falling back to 'default'.");
            if (!string.Equals(targetId, "default", StringComparison.OrdinalIgnoreCase))
            {
                if (!_fonts.ContainsKey("default") && _game != null)
                {
                    LoadFont("font/default", "default");
                }
                if (_fonts.TryGetValue("default", out var fallbackFont))
                {
                    _defaultFont = fallbackFont;
                    _defaultFontId = "default";
                }
            }
            return false;
        }

        /// <summary>
        /// デフォルトフォントが未ロードの場合、現在予約されている _defaultFontId（失敗時は "default"）を読み込みます。
        /// </summary>
        private void EnsureDefaultFontLoaded()
        {
            if (_defaultFont != null || _game == null) return;
            SetDefaultFont(_defaultFontId);
        }

        /// <summary>
        /// 現在設定されているデフォルトフォントIDを取得します。
        /// </summary>
        /// <returns>現在のデフォルトフォントID</returns>
        public string GetDefaultFontId()
        {
            return _defaultFontId;
        }

        /// <summary>
        /// 指定したフォントIDに対応するSpriteFontを解決します。
        /// null・空文字・"default"（大文字小文字無視）の場合は現在のデフォルトフォントを返します。
        /// </summary>
        private SpriteFont ResolveFont(string fontId)
        {
            if (string.IsNullOrEmpty(fontId) || string.Equals(fontId, "default", StringComparison.OrdinalIgnoreCase))
            {
                return _defaultFont;
            }
            return _fonts.TryGetValue(fontId, out var font) ? font : _defaultFont;
        }

        /// <summary>
        /// 指定したフォントで文字列のサイズを計測します。
        /// </summary>
        /// <param name="text">計測する文字列</param>
        /// <param name="fontId">フォントID（nullまたは"default"の場合は現在のデフォルトフォント）</param>
        /// <returns>文字列のサイズ(Vector2)</returns>
        public Vector2 MeasureString(string text, string fontId = null)
        {
            SpriteFont font = ResolveFont(fontId);

            if (font == null || string.IsNullOrEmpty(text))
            {
                return Vector2.Zero;
            }

            return font.MeasureString(text);
        }

        /// <summary>
        /// 指定したフォントがロードされているか確認します。
        /// </summary>
        public bool HasFont(string name)
        {
            return _fonts.ContainsKey(name);
        }

        /// <summary>
        /// テキストを描画します（全パラメータ指定版）。
        /// </summary>
        /// <param name="text">表示する文字列</param>
        /// <param name="x">描画先X座標</param>
        /// <param name="y">描画先Y座標</param>
        /// <param name="color">色（nullの場合はWhite）</param>
        /// <param name="scale">サイズ（標準=1.0）</param>
        /// <param name="fontId">フォントID（nullの場合はデフォルトフォント）</param>
        public void DrawText(string text, int x, int y, Color? color = null, float scale = 1.0f, string fontId = null)
        {
            // デフォルトフォントがロードされていない場合の安全策（本来はLoadFontでロードすべき）
            EnsureDefaultFontLoaded();

            SpriteFont font = ResolveFont(fontId);
            
            Color drawColor = color ?? Color.White;

            if (font != null && text != null)
                _spriteBatch.DrawString(font, text, new Vector2(x, y), drawColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        // --- 便利オーバーロード ---

        /// <summary>
        /// テキストを描画します（シンプル）。
        /// </summary>
        public void DrawText(string text, int x, int y)
        {
            DrawText(text, x, y, Color.White, 1.0f, null);
        }

        /// <summary>
        /// テキストを描画します（フォント指定）。
        /// </summary>
        public void DrawText(string text, int x, int y, string fontId)
        {
            DrawText(text, x, y, Color.White, 1.0f, fontId);
        }

        /// <summary>
        /// テキストを描画します（スケール指定）。
        /// </summary>
        public void DrawText(string text, int x, int y, float scale)
        {
            DrawText(text, x, y, Color.White, scale, null);
        }

        /// <summary>
        /// テキストを描画します（フォントとスケール指定）。
        /// </summary>
        public void DrawText(string text, int x, int y, string fontId, float scale)
        {
            DrawText(text, x, y, Color.White, scale, fontId);
        }

        /// <summary>
        /// テキストを描画します（フォントと色指定）。
        /// </summary>
        public void DrawText(string text, int x, int y, string fontId, Color color)
        {
            DrawText(text, x, y, color, 1.0f, fontId);
        }

        /// <summary>
        /// テキストを描画します（回転対応版）。
        /// 回転の中心は文字の中央になります。
        /// </summary>
        /// <param name="text">表示する文字列</param>
        /// <param name="x">描画先X座標（中心）</param>
        /// <param name="y">描画先Y座標（中心）</param>
        /// <param name="color">色</param>
        /// <param name="scale">サイズ</param>
        /// <param name="rotation">回転角度(ラジアン)</param>
        /// <param name="fontId">フォントID</param>
        public void DrawTextEx(string text, float x, float y, Color? color = null, float scale = 1.0f, float rotation = 0f, string fontId = null)
        {
            // デフォルトフォントがロードされていない場合の安全策
            EnsureDefaultFontLoaded();

            SpriteFont font = ResolveFont(fontId);
            
            Color drawColor = color ?? Color.White;

            if (font != null && text != null)
            {
                // 回転中心を文字の中央にする
                Vector2 size = font.MeasureString(text);
                Vector2 origin = size / 2f;
                
                // 位置調整（左上が指定座標ではなく、中心が指定座標になるように描画されるため、
                // LayoutEngine側で考慮が必要だが、回転する場合は中心座標指定が一般的。
                // ただし既存のDrawTextは左上座標指定。
                // ここでは引数x,yは「描画したい文字の中心座標」ではなく「左上座標」として受け取り、
                // 内部で中心計算をしてからDrawStringに渡すか、あるいは呼び出し元が調整するか。
                // LayoutEngineは左上座標(CursorX, CursorY)を管理している。
                // つまり、(x + w/2, y + h/2) をPositionとし、Originを(w/2, h/2)とすれば、
                // 見かけ上は左上(x,y)にありつつ、その中心で回転する。
                
                Vector2 position = new Vector2(x + size.X * scale / 2f, y + size.Y * scale / 2f);

                _spriteBatch.DrawString(font, text, position, drawColor, rotation, origin, scale, SpriteEffects.None, 0f);
            }
        }

        /// <summary>
        /// デバッグ用：指定した登録名のフォントテクスチャをPNGとして保存します。
        /// 名前を指定しない場合はデフォルトフォントを使用します。
        /// </summary>
        /// <param name="savePath">保存先のパス（相対パス可）</param>
        /// <param name="id">フォント登録ID（nullならデフォルト）</param>
        public void DebugSaveFontTexture(string savePath, string id = null)
        {
            SpriteFont targetFont = _defaultFont;
            
            if (!string.IsNullOrEmpty(id))
            {
                if (_fonts.ContainsKey(id)) targetFont = _fonts[id];
                else
                {
                    Ton.Log.Error($"DebugSaveFontTexture: Font '{id}' not found.");
                    return;
                }
            }
            
            // まだロードされていない場合の救済
            if (targetFont == null)
            {
                 LoadFont("font/default", "default");
                 targetFont = _defaultFont;
            }

            if (targetFont != null && targetFont.Texture != null)
            {
                // 情報ログ
                Ton.Log.Info($"DebugSaveFontTexture: Attempting to save '{id}' (Size: {targetFont.Texture.Width}x{targetFont.Texture.Height}, Format: {targetFont.Texture.Format})");

                try 
                {
                    // 圧縮フォーマット等で直接SaveAsPngできない場合があるため、RenderTargetを経由する
                    int w = targetFont.Texture.Width;
                    int h = targetFont.Texture.Height;

                    // 現在のステートを退避（念のため）
                    var previousTargets = _game.GraphicsDevice.GetRenderTargets();

                    using (var rt = new RenderTarget2D(_game.GraphicsDevice, w, h))
                    {
                        _game.GraphicsDevice.SetRenderTarget(rt);
                        _game.GraphicsDevice.Clear(Color.Transparent);

                        // テクスチャをそのまま描画
                        _spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.Opaque);
                        _spriteBatch.Draw(targetFont.Texture, new Rectangle(0, 0, w, h), Color.White);
                        _spriteBatch.End();

                        // 描画先を戻す
                        _game.GraphicsDevice.SetRenderTargets(previousTargets);

                        // PNG保存
                        using (var stream = File.Create(savePath))
                        {
                            rt.SaveAsPng(stream, w, h);
                            stream.Flush(); 
                            Ton.Log.Info($"Font texture saved successfully to {Path.GetFullPath(savePath)}");
                        }
                    }
                }
                catch (Exception ex)
                {
                     Ton.Log.Error($"Failed to save font texture: {ex.Message}");
                     Ton.Log.Error($"Stack Trace: {ex.StackTrace}");
                }
            }
            else
            {
                Ton.Log.Error($"DebugSaveFontTexture: Target font or texture is null for id '{id}'.");
            }
        }

        /// <summary>
        /// デバッグ用：指定した画像または仮想画面をPNGとして保存します。
        /// 名前を指定しない場合はメインの仮想画面を保存します。
        /// </summary>
        /// <param name="savePath">保存先のパス（相対パス可）</param>
        /// <param name="imageName">画像または仮想画面の登録名（nullならメイン仮想画面）</param>
        public void DebugSaveTexture(string savePath, string imageName = null)
        {
            Texture2D targetTexture = string.IsNullOrEmpty(imageName) ? _virtualScreen : GetTexture(imageName);
            string targetName = string.IsNullOrEmpty(imageName) ? "_virtualScreen" : imageName;

            if (targetTexture == null)
            {
                Ton.Log.Error($"DebugSaveTexture: Target texture is null for '{targetName}'.");
                return;
            }

            Ton.Log.Info($"DebugSaveTexture: Attempting to save '{targetName}' (Size: {targetTexture.Width}x{targetTexture.Height}, Format: {targetTexture.Format})");

            try
            {
                SaveTextureToPng(targetTexture, savePath);
                Ton.Log.Info($"Texture saved successfully to {Path.GetFullPath(savePath)}");
            }
            catch (Exception ex)
            {
                Ton.Log.Error($"Failed to save texture '{targetName}': {ex.Message}");
                Ton.Log.Error($"Stack Trace: {ex.StackTrace}");
            }
        }

        /// <summary>
        /// テクスチャをPNG保存する。
        /// </summary>
        /// <param name="targetTexture">保存対象テクスチャ。</param>
        /// <param name="savePath">保存先パス。</param>
        private void SaveTextureToPng(Texture2D targetTexture, string savePath)
        {
            int w = targetTexture.Width;
            int h = targetTexture.Height;
            var previousTargets = _game.GraphicsDevice.GetRenderTargets();

            string directory = Path.GetDirectoryName(savePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var rt = new RenderTarget2D(_game.GraphicsDevice, w, h))
            {
                _game.GraphicsDevice.SetRenderTarget(rt);
                _game.GraphicsDevice.Clear(Color.Transparent);

                _spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.Opaque);
                _spriteBatch.Draw(targetTexture, new Rectangle(0, 0, w, h), Color.White);
                _spriteBatch.End();

                _game.GraphicsDevice.SetRenderTargets(previousTargets);

                using (var stream = File.Create(savePath))
                {
                    rt.SaveAsPng(stream, w, h);
                    stream.Flush();
                }
            }
        }

        /// <summary>
        /// 矩形（四角形）を塗りつぶし描画します。
        /// </summary>
        /// <param name="x">X座標</param>
        /// <param name="y">Y座標</param>
        /// <param name="w">幅</param>
        /// <param name="h">高さ</param>
        /// <param name="color">色</param>
        public void FillRect(int x, int y, int w, int h, Color color)
        {
            _spriteBatch.Draw(_pixel, new Rectangle(x, y, w, h), color);
        }

        /// <summary>
        /// 矩形の枠線を描画します。
        /// </summary>
        /// <param name="x">X座標</param>
        /// <param name="y">Y座標</param>
        /// <param name="w">幅</param>
        /// <param name="h">高さ</param>
        /// <param name="color">色</param>
        /// <param name="thickness">線の太さ（デフォルト: 1）</param>
        public void DrawRect(int x, int y, int w, int h, Color color, int thickness = 1)
        {
            FillRect(x, y, w, thickness, color); // 上
            FillRect(x, y + h - thickness, w, thickness, color); // 下
            FillRect(x, y, thickness, h, color); // 左
            FillRect(x + w - thickness, y, thickness, h, color); // 右
        }

        /// <summary>
        /// 直線を描画します。
        /// </summary>
        /// <param name="start">開始点</param>
        /// <param name="end">終了点</param>
        /// <param name="color">色</param>
        /// <param name="thickness">線の太さ</param>
        public void DrawLine(Vector2 start, Vector2 end, Color color, float thickness = 1f)
        {
            Vector2 edge = end - start;
            float angle = (float)Math.Atan2(edge.Y, edge.X);
            float length = edge.Length();

            _spriteBatch.Draw(_pixel, start, null, color, angle, Vector2.Zero, new Vector2(length, thickness), SpriteEffects.None, 0);
        }

        /// <summary>
        /// 直線を描画します（座標指定版）。
        /// </summary>
        public void DrawLine(float x1, float y1, float x2, float y2, Color color, float thickness = 1f)
        {
            DrawLine(new Vector2(x1, y1), new Vector2(x2, y2), color, thickness);
        }

        /// <summary>
        /// 角丸矩形を描画します（9スライス処理）。
        /// </summary>
        /// <param name="imageName">9スライス用の画像名</param>
        /// <param name="x">X座標</param>
        /// <param name="y">Y座標</param>
        /// <param name="w">全体の幅</param>
        /// <param name="h">全体の高さ</param>
        /// <param name="pw">角（パーツ）の幅</param>
        /// <param name="ph">角（パーツ）の高さ</param>
        public void FillRoundedRect(string imageName, int x, int y, int w, int h, int pw, int ph)
        {
            var tex = GetTexture(imageName);
            if (tex == null || w <= 0 || h <= 0)
            {
                return;
            }

            // 角はドットバイドットで描き、辺と中央だけを伸ばす。
            int srcPw = Math.Min(Math.Max(0, pw), tex.Width / 2);
            int srcPh = Math.Min(Math.Max(0, ph), tex.Height / 2);
            if (srcPw <= 0 || srcPh <= 0)
            {
                return;
            }

            int dstPw = Math.Min(srcPw, w / 2);
            int dstPh = Math.Min(srcPh, h / 2);
            int dstCenterW = Math.Max(0, w - (dstPw * 2));
            int dstCenterH = Math.Max(0, h - (dstPh * 2));
            int srcCenterW = Math.Max(0, tex.Width - (srcPw * 2));
            int srcCenterH = Math.Max(0, tex.Height - (srcPh * 2));

            int x1 = x;
            int x2 = x + dstPw;
            int x3 = x + w - dstPw;

            int y1 = y;
            int y2 = y + dstPh;
            int y3 = y + h - dstPh;

            Rectangle srcTopLeft = new Rectangle(0, 0, srcPw, srcPh);
            Rectangle srcTop = new Rectangle(srcPw, 0, srcCenterW, srcPh);
            Rectangle srcTopRight = new Rectangle(tex.Width - srcPw, 0, srcPw, srcPh);
            Rectangle srcLeft = new Rectangle(0, srcPh, srcPw, srcCenterH);
            Rectangle srcCenter = new Rectangle(srcPw, srcPh, srcCenterW, srcCenterH);
            Rectangle srcRight = new Rectangle(tex.Width - srcPw, srcPh, srcPw, srcCenterH);
            Rectangle srcBottomLeft = new Rectangle(0, tex.Height - srcPh, srcPw, srcPh);
            Rectangle srcBottom = new Rectangle(srcPw, tex.Height - srcPh, srcCenterW, srcPh);
            Rectangle srcBottomRight = new Rectangle(tex.Width - srcPw, tex.Height - srcPh, srcPw, srcPh);

            if (dstPw > 0 && dstPh > 0)
            {
                _spriteBatch.Draw(tex, new Rectangle(x1, y1, dstPw, dstPh), srcTopLeft, Color.White);
                _spriteBatch.Draw(tex, new Rectangle(x3, y1, dstPw, dstPh), srcTopRight, Color.White);
                _spriteBatch.Draw(tex, new Rectangle(x1, y3, dstPw, dstPh), srcBottomLeft, Color.White);
                _spriteBatch.Draw(tex, new Rectangle(x3, y3, dstPw, dstPh), srcBottomRight, Color.White);
            }

            if (dstCenterW > 0 && dstPh > 0 && srcCenterW > 0)
            {
                _spriteBatch.Draw(tex, new Rectangle(x2, y1, dstCenterW, dstPh), srcTop, Color.White);
                _spriteBatch.Draw(tex, new Rectangle(x2, y3, dstCenterW, dstPh), srcBottom, Color.White);
            }

            if (dstPw > 0 && dstCenterH > 0 && srcCenterH > 0)
            {
                _spriteBatch.Draw(tex, new Rectangle(x1, y2, dstPw, dstCenterH), srcLeft, Color.White);
                _spriteBatch.Draw(tex, new Rectangle(x3, y2, dstPw, dstCenterH), srcRight, Color.White);
            }

            if (dstCenterW > 0 && dstCenterH > 0 && srcCenterW > 0 && srcCenterH > 0)
            {
                _spriteBatch.Draw(tex, new Rectangle(x2, y2, dstCenterW, dstCenterH), srcCenter, Color.White);
            }
        }

        /// <summary>
        /// 画面全体を揺らします（シェイク）。
        /// </summary>
        /// <param name="seconds">揺らす時間（秒）</param>
        /// <param name="ratioX">横方向の揺れ強度(0.0-1.0)</param>
        /// <param name="ratioY">縦方向の揺れ強度(0.0-1.0)</param>
        /// <param name="frequency">振動数（回/秒）。デフォルトは20回。</param>
        public void ShakeScreen(float seconds, float ratioX, float ratioY, float frequency = 20.0f)
        {
            _shakeTime = seconds;
            _shakeRatioX = ratioX;
            _shakeRatioY = ratioY;
            _shakeFrequency = frequency;
            _shakeTimer = 0; // 即時更新されるようにリセット
        }

        /// <summary>
        /// 画面フィルターを設定します。
        /// 既存のフィルターはクリアされ、新しいフィルターが設定されます。
        /// </summary>
        /// <param name="targetName">ターゲット名（nullならメイン画面）</param>
        /// <param name="param">フィルターパラメータ</param>
        public void SetScreenFilter(TonFilterParam param)
        {
            SetScreenFilter(null, param);
        }
        public void SetScreenFilter(string targetName, TonFilterParam param)
        {
            ClearScreenFilter(targetName);
            AddScreenFilter(targetName, param);
        }

        /// <summary>
        /// 画面フィルターを追加します。
        /// 既存のフィルターの後に適用されます。
        /// </summary>
        /// <param name="targetName">ターゲット名（nullならメイン画面）</param>
        /// <param name="param">フィルターパラメータ</param>
        public void AddScreenFilter(TonFilterParam param)
        {
            AddScreenFilter(null, param);
        }
        public void AddScreenFilter(string targetName, TonFilterParam param)
        {
            if (targetName == null)
            {
                _currentFilters.Add(param);
            }
            else
            {
                if (!_targetFilters.ContainsKey(targetName))
                {
                    _targetFilters[targetName] = new List<TonFilterParam>();
                }
                _targetFilters[targetName].Add(param);
            }
        }

        /// <summary>
        /// 画面フィルターをクリアします。
        /// </summary>
        /// <param name="targetName">ターゲット名（nullならメイン画面）</param>
        public void ClearScreenFilter(string targetName = null)
        {
            if (targetName == null)
            {
                _currentFilters.Clear();
            }
            else
            {
                if (_targetFilters.ContainsKey(targetName))
                {
                    _targetFilters[targetName].Clear();
                }
            }
        }


        /// <summary>
        /// デバッグ用：指定したグループの最終使用時刻を1時間前に設定し、強制的にキャッシュ切れ扱いにします。
        /// </summary>
        public void DebugForceExpireCache(string contentId)
        {
            if (Ton.Game == null) return;
            
            if (string.Equals(contentId, "Default", StringComparison.OrdinalIgnoreCase))
            {
                Ton.Log.Warning("[Graphics] Debug: Cannot expire 'Default' group.");
                return;
            }

            if (_contentGroups.ContainsKey(contentId))
            {
                double now = Ton.Game.GetTotalGameTime().TotalSeconds;
                _contentGroups[contentId].LastUsed = now - 3600.0;
                Ton.Log.Info($"[Graphics] Debug: Forced cache expiration for group '{contentId}'.");
            }
            else
            {
                Ton.Log.Warning($"[Graphics] Debug: ContentGroup '{contentId}' not found.");
            }
        }
    }
}
