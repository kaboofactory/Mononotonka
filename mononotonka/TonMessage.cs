using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Globalization;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>
    /// メッセージ表示時の改行制御モードを表します。
    /// </summary>
    public enum MessageLineBreakMode
    {
        /// <summary>
        /// 文字単位で折り返します。
        /// </summary>
        Character,

        /// <summary>
        /// 語や句読点を考慮して折り返します。
        /// </summary>
        TokenAware
    }

    /// <summary>
    /// メッセージの縦方向描画範囲を超えたときの挙動を表します。
    /// </summary>
    public enum MessageVerticalOverflowMode
    {
        /// <summary>
        /// はみ出してもそのまま描画を継続します。
        /// </summary>
        Ignore,

        /// <summary>
        /// 強制的に入力待ちへ入り、ページ送りを待ちます。
        /// </summary>
        ForceNext,

        /// <summary>
        /// 強制的に時間指定付き入力待ちへ入り、自動でページ送りします。
        /// </summary>
        ForceAutoNext
    }

    /// <summary>
    /// メッセージウィンドウ管理クラス。
    /// テキストの表示、演出制御（コマンドタグ）、ウィンドウ描画を行います。
    /// </summary>
    public class TonMessage
    {
        // 内部クラス：コマンド定義
        private enum CmdType { Text, NewLine, SetSize, SetColor, SetSpeed, SetRotate, SetFont, SetShake, Reset, Wait, Icon, Next, Event, End, Input, PlayBgm, StopBgm, PlaySe, ScreenShake }
        private class MessageCommand
        {
            public CmdType Type;
            public string StringValue;
            public float FloatValue;
            public int IntValue;
            public Color ColorValue;
            public float ShakeX, ShakeY, ShakeSpeed;
        }

        // 内部クラス：描画オブジェクト
        private class DrawObject
        {
            public string Text;
            public string IconName; // アイコンの場合
            public int X, Y;
            public Color Color;
            public float Scale;
            public float Rotate;
            public string FontId;
            public float ShakeX, ShakeY, ShakeSpeed;
            public bool Visible = false;
        }

        private bool _autoDraw = true;

        /// <summary>
        /// Ton本体の自動描画でメッセージを描画するか設定します。
        /// </summary>
        /// <param name="bAutoDraw">trueならTon本体が自動描画し、falseならユーザーがDrawを呼び出します。</param>
        public void SetAutoDraw(bool bAutoDraw = true)
        {
            _autoDraw = bAutoDraw;
        }

        /// <summary>
        /// Ton本体の自動描画で描画してよいかを取得します。
        /// </summary>
        public bool IsAutoDrawEnabled()
        {
            return _autoDraw;
        }

        /// <summary>
        /// 先読み時に使用するレイアウト用スタイル状態です。
        /// </summary>
        private struct WrapLayoutState
        {
            public float Scale;
            public string FontId;
        }

        /// <summary>
        /// 折り返し先読みの結果です。
        /// </summary>
        private struct WrapLookaheadResult
        {
            public float PreferredWidth;
            public bool AllowBreakBefore;
            public bool SkipCurrentTextAfterWrap;
        }

        /// <summary>
        /// 自動改行時の現在要素の扱いを表します。
        /// </summary>
        private enum AutoLineBreakResult
        {
            Continue,
            SkipCurrent,
            RetryCurrentCommand
        }

        // ウィンドウ領域
        private Rectangle _windowRect;
        
        // スクリプト解析用
        private string _rawScript;
        private List<MessageCommand> _commands;
        private int _commandIndex = 0;
        
        // レイアウト設定
        private float _lineSpacing = 10f; // 行間のマージン
        private float _currentLineMaxHeight = 0f; // 現在の行の最大高さ
        private float _kerningOffset = 0f;
        private float? _forceNextWaitTimer; // null は自動送りなし、0 は次回の Update で自動送り
        private float _defaultScale = 1.0f;
        private float _defaultCharSpeed = 50f; // デフォルトの文字送り速度
        private MessageLineBreakMode _lineBreakMode = MessageLineBreakMode.TokenAware;
        private MessageVerticalOverflowMode _verticalOverflowMode = MessageVerticalOverflowMode.ForceNext;
        private int _verticalOverflowAutoNextWaitMs = 0;

        private const string LineHeadProhibitedCharacters = "、。，．,.;:!?)]}）］｝】』」〕〉》〙〗'\"’”";


        /// <summary>
        /// 文字の基本スタイルを設定します。
        /// </summary>
        /// <param name="scale">スケール値 (1.0f = 等倍)</param>
        /// <param name="lineSpacing">行間の高さ(pixel)</param>
        /// <param name="kerningOffset">文字間隔のオフセット(pixel)</param>
        public void SetTextStyle(float scale, float lineSpacing = 10.0f, float kerningOffset = 3.0f)
        {
            _defaultScale = scale;
            _lineSpacing = lineSpacing;
            _kerningOffset = kerningOffset;
        }

        /// <summary>
        /// デフォルトの文字送り速度を設定します。
        /// </summary>
        /// <param name="speedMs">1文字あたりの表示時間(ms)</param>
        public void SetTextSpeed(float speedMs)
        {
            _defaultCharSpeed = speedMs;
            // 現在の速度も更新（ただしスクリプト実行中でタグによる上書きがある場合は注意だが、
            // 基本設定の変更という意味で即時反映させておく）
            _charSpeed = speedMs;
        }

        /// <summary>
        /// 自動改行時の折り返しモードを設定します。
        /// </summary>
        /// <param name="mode">改行制御モード</param>
        public void SetLineBreakMode(MessageLineBreakMode mode)
        {
            _lineBreakMode = mode;
        }

        /// <summary>
        /// 縦方向の描画範囲を超えたときの挙動を設定します。
        /// </summary>
        /// <param name="mode">オーバーフロー時の挙動</param>
        /// <param name="autoNextWaitMs">自動ページ送り時の待機時間(ms)。0 の場合は次回の Update で進めます。</param>
        public void SetVerticalOverflowBehavior(MessageVerticalOverflowMode mode, int autoNextWaitMs = 0)
        {
            _verticalOverflowMode = mode;
            _verticalOverflowAutoNextWaitMs = Math.Max(0, autoNextWaitMs);
        }

        /// <summary>
        /// 入力待ちアイコンの画像を設定します。nullを指定するとデフォルト（矩形）に戻ります。
        /// </summary>
        /// <param name="imageId">画像ID</param>
        public void SetInputWaitingIcon(string imageId)
        {
            _inputWaitingIconId = imageId;
        }

        /// <summary>
        /// [var:Key] タグで使用する変数を設定します。
        /// Show/LoadScript を呼ぶ前に設定してください。
        /// </summary>
        /// <param name="key">変数キー</param>
        /// <param name="value">表示する文字列</param>
        public void SetVariable(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }

            _variables[key.Trim()] = value ?? string.Empty;
        }

        // メッセージキュー
        private List<string> _drawQueue = new List<string>();
        
        // 制御変数
        private bool _isActive = false;
        private bool _isBusy = false;
        private bool _waitInput = false;

        private bool _isScriptEnded = false;
        private bool _isInputEnabled = true; // 入力(スキップ/ページ送り)が有効かどうか


        
        // 描画演出ステート
        private float _timer = 0;
        private float _charSpeed = 50f; // ms per char
        private float _waitTimer = 0;
        private double _lipSyncPhaseSeconds;
        private bool _lipSyncSpeaking;
        private bool _noWait;
        private string _textLocale = "default";
        private string _activeTextLocale = "default";

        /// <summary>文字送りを即時表示にします。明示的な待ち時間やページ区切りは維持します。</summary>
        public void SetNoWait(bool enabled = true)
        {
            _noWait = enabled;
            if (enabled) ResetLipSync();
        }

        /// <summary>次回の Show から使う改行ロケール。default、ja、zh-Hans / zh-CN、zh-Hant / zh-TW。</summary>
        public void SetTextLocale(string locale)
        {
            _textLocale = NormalizeLocale(locale);
        }

        private static string NormalizeLocale(string locale)
        {
            string key = (locale ?? "").Trim().Replace('_', '-').ToLowerInvariant();
            return key switch
            {
                "ja" or "ja-jp" => "ja",
                "zh-hans" or "zh-cn" or "zh-sg" => "zh-Hans",
                "zh-hant" or "zh-tw" or "zh-hk" or "zh-mo" => "zh-Hant",
                _ => "default"
            };
        }

        /// <summary>表示中で、現在のページの文字送り（明示 wait を含む）が完了していないか。</summary>
        public bool IsRevealing() => _isActive && _isBusy && !_waitInput;

        /// <summary>入力で現在のページを進められる状態か。</summary>
        public bool IsWaitingForInput() => _isActive && _waitInput && !_forceNextWaitTimer.HasValue && _isInputEnabled;
        private float _lastLipSyncElapsedSeconds = 0f;

        
        // 現在のテキストスタイル
        private float _currentScale = 1.0f;
        private Color _currentColor = Color.White;
        private float _currentRotate = 0f;
        private string _currentFontId = null; // フォントID (null=デフォルト)
        private float _currentShakeX = 0f;
        private float _currentShakeY = 0f;
        private float _currentShakeSpeed = 20f;
        private double _shakeTimer = 0; // 振動用タイマー(累積)

        // カーソル位置
        private float _cursorX, _cursorY;

        // 描画オブジェクトリスト（一文字、アイコン等）
        private List<DrawObject> _drawObjects = new List<DrawObject>();
        
        // イベント通知用(旧リンク)
        private Queue<string> _eventQueue = new Queue<string>();
        private Dictionary<string, string> _variables = new Dictionary<string, string>();

        // 入力待ちアイコンID
        private string _inputWaitingIconId = null;

        /// <summary>
        /// 初期化処理。デフォルトのウィンドウ位置を設定します。
        /// </summary>
        public void Initialize()
        {
            // デフォルトは画面下部に配置
            int w = Ton.Gra.CurrentTargetWidth;
            int h = Ton.Gra.CurrentTargetHeight;
            _windowRect = new Rectangle(20, h - 200, w - 40, 180);
        }

        /// <summary>
        /// ウィンドウの位置とサイズを設定します。
        /// </summary>
        public void SetWindowRect(int x, int y, int width, int height)
        {
            _windowRect = new Rectangle(x, y, width, height);
        }

        /// <summary>
        /// スクリプトファイルを読み込み、再生します。
        /// </summary>
        /// <param name="filePath">コンテンツルートからの相対パス (例: "script/test.txt")</param>
        /// <param name="scriptName">スクリプト内のラベル名 (例: "Opening")。nullの場合はファイル全体。</param>
        public void LoadScript(string filePath, string scriptName = null)
        {
            try
            {
                string fullPath = System.IO.Path.Combine(Ton.Game.Content.RootDirectory, filePath);
                string content = "";

                // TitleContainerを使用してストリームを開き、読み込んだら即座に閉じる
                using (var stream = Microsoft.Xna.Framework.TitleContainer.OpenStream(fullPath))
                using (var reader = new System.IO.StreamReader(stream))
                {
                    content = reader.ReadToEnd();
                }

                if (string.IsNullOrEmpty(scriptName))
                {
                    // ラベル指定なし：全体を再生
                    Show(content);
                }
                else
                {
                    // ラベル検索して抽出
                    string targetLabel = "#" + scriptName;
                    
                    int startIndex = content.IndexOf(targetLabel);
                    if (startIndex < 0)
                    {
                        Ton.Log.Error($"Script Label '{scriptName}' not found in {filePath}");
                        Show($"Error: Label '{scriptName}' not found[n]in {filePath}[next]");
                        return;
                    }

                    // ラベル行の終わりを探して、次の行から開始
                    int labelNewline = content.IndexOf('\n', startIndex);
                    if (labelNewline >= 0)
                    {
                        startIndex = labelNewline + 1;
                    }
                    else
                    {
                         // ファイル末尾など
                         startIndex = content.Length;
                    }

                    int endIndex = content.IndexOf("#", startIndex);
                    if (endIndex < 0) endIndex = content.Length;

                    // 範囲外チェック
                    if (startIndex >= endIndex)
                    {
                         Show(""); // 空
                         return;
                    }

                    string extracted = content.Substring(startIndex, endIndex - startIndex);
                    Ton.Log.Info($"Script Loaded: {scriptName}");
                    Show(extracted.Trim());
                }
            }
            catch (System.Exception ex)
            {
                Ton.Log.Error($"Failed to load script: {filePath} ({ex.Message})");
            }
        }

        /// <summary>
        /// テキストを表示します（スクリプト実行開始）。
        /// </summary>
        /// <param name="scriptText">表示するスクリプト文字列（タグ含む）</param>
        public void Show(string scriptText)
        {
            _activeTextLocale = _textLocale;
            _rawScript = scriptText;
            ParseScript();
            _isActive = true;
            _isBusy = true;
            _waitInput = false;
            _isScriptEnded = false;
            _commandIndex = 0;
            _timer = 0;
            _waitTimer = 0;
            _forceNextWaitTimer = null;
            _currentLineMaxHeight = 0f;
            _drawObjects.Clear();
            _eventQueue.Clear();
            
            // スタイルリセット
            ResetStyle();
            
            // カーソル初期位置
            _cursorX = _windowRect.X;
            _cursorY = _windowRect.Y;
            ResetLipSync();
            if (_noWait) RevealWithoutDelay();
        }

        /// <summary>
        /// メッセージウィンドウを閉じます。
        /// </summary>
        public void Close()
        {
            _isActive = false;
            _isBusy = false;
            ResetLipSync();
        }

        /// <summary>
        /// メッセージ情報の破棄（クリア）を行います。
        /// コマンド、描画オブジェクト、イベントキューなどを全てリセットします。
        /// </summary>
        public void Clear()
        {
            Close();
            _commands?.Clear();
            _drawObjects.Clear();
            _eventQueue.Clear();
            _rawScript = "";
            _commandIndex = 0;
            _timer = 0;
            _waitTimer = 0;
            _forceNextWaitTimer = null;
            _shakeTimer = 0;
            ResetStyle();
        }

        /// <summary>
        /// メッセージ表示中（または入力待ち）かどうかを返します。
        /// </summary>
        public bool IsBusy()
        {
            return _isActive;
        }

        /// <summary>
        /// 文字送り速度と独立した口パクの開閉状態を返します。
        /// 文字送りの開始時に開き、半角・全角スペースと待機時は閉じます。
        /// </summary>
        /// <param name="holdSeconds">開状態または閉状態を維持する秒数</param>
        public bool UpdateLipSync(float holdSeconds)
        {
            if (!_lipSyncSpeaking || !IsRevealing() || _waitTimer > 0 ||
                !float.IsFinite(holdSeconds) || holdSeconds <= 0)
            {
                ResetLipSyncPhase();
                return false;
            }

            _lipSyncPhaseSeconds = (_lipSyncPhaseSeconds + _lastLipSyncElapsedSeconds) % (2.0 * holdSeconds);
            _lastLipSyncElapsedSeconds = 0f;
            return _lipSyncPhaseSeconds < holdSeconds;
        }

        private void ResetLipSyncPhase()
        {
            _lipSyncPhaseSeconds = 0;
            _lastLipSyncElapsedSeconds = 0;
        }

        private void ResetLipSync()
        {
            _lipSyncSpeaking = false;
            ResetLipSyncPhase();
        }
        /// <summary>
        /// 発生したイベントIDを取得します。
        /// </summary>
        public string GetEvent()
        {
            if (_eventQueue.Count > 0) return _eventQueue.Dequeue();
            return null;
        }

        /// <summary>
        /// 次のメッセージへ進みます（入力トリガー）。
        /// </summary>
        public void Next()
        {
            if (!_isActive) return;

            if (_waitInput)
            {
                // 全てのコマンドを処理済みなら閉じる
                // または [end] タグで終了済みなら閉じる
                if (_commandIndex >= _commands.Count || _isScriptEnded)
                {
                    Close();
                    return;
                }

                // [next]待ちからの再開 = ページ送り
                // 表示内容をクリアしてカーソルをリセット
                _drawObjects.Clear();
                _cursorX = _windowRect.X;
                _cursorY = _windowRect.Y;

                _waitInput = false;
                _forceNextWaitTimer = null;
                _isBusy = true; // 処理再開

                // ページ先頭にある改行コマンド（スクリプト上の整形用改行など）をスキップする
                // これをしないと、[next]の直後の改行で1行目が空いてしまう
                while (_commandIndex < _commands.Count && _commands[_commandIndex].Type == CmdType.NewLine)
                {
                    _commandIndex++;
                }
                ResetLipSync();
                if (_noWait) RevealWithoutDelay();
            }
            else if (_isBusy)
            {
                // 文字送りスキップ
                Skip();
            }
            else
            {
                // 終了
                Close();
            }
        }

        private void RevealWithoutDelay()
        {
            while (IsRevealing() && _waitTimer <= 0 && !_forceNextWaitTimer.HasValue)
                ProcessCommand(instant: false, silent: true);
        }

        private void Skip()
        {
            // 次の入力待ち(Next)または終了まで一気に処理を進める
            while (_isBusy && !_waitInput)
            {
                ProcessCommand(true); // 即時処理
            }
        }

        /// <summary>
        /// 更新処理。文字送りの制御や入力判定を行います。
        /// </summary>
        /// <param name="gameTime">GameTime</param>
        /// <param name="isInput">ページ送り/スキップ入力があったかどうか</param>
        public void Update(GameTime gameTime, bool isInput = false)
        {
            if (!_isActive) return;

            if (_lipSyncSpeaking) _lastLipSyncElapsedSeconds += (float)gameTime.ElapsedGameTime.TotalSeconds;
            
            // 振動タイマー更新
            _shakeTimer += gameTime.ElapsedGameTime.TotalSeconds;

            // 強制ページ送り制御
            if (_forceNextWaitTimer.HasValue)
            {
                _forceNextWaitTimer -= (float)gameTime.ElapsedGameTime.TotalMilliseconds;
                if (_forceNextWaitTimer <= 0)
                {
                    Next();
                }
                return;
            }

            // 入力判定

            if (isInput && _isInputEnabled)
            {
                Next();
            }

            if (_waitInput)
            {
                // 入力待ち中のアイコン点滅などはDrawで処理
                return;
            }

            // ウェイト制御
            if (_waitTimer > 0)
            {
                _waitTimer -= (float)gameTime.ElapsedGameTime.TotalMilliseconds;
                if (_waitTimer <= 0) _waitTimer = 0;
                else return;
            }

            if (_noWait)
            {
                RevealWithoutDelay();
                return;
            }

            if (_isBusy)
            {
                _timer += (float)gameTime.ElapsedGameTime.TotalMilliseconds;
                
                // 文字送り速度に従ってコマンドを処理
                // while条件変更: _timerチェックはループ内部で行う
                while (_isBusy && !_waitInput && _waitTimer <= 0 && !_forceNextWaitTimer.HasValue)
                {
                    // 範囲チェック
                    if (_commandIndex >= _commands.Count)
                    {
                        ProcessCommand(false); // 終了処理などを呼ぶために一応
                        break;
                    }

                    var nextCmd = _commands[_commandIndex];
                    if (IsConsumingCommand(nextCmd.Type))
                    {
                        // 消費コマンドの場合、タイマーチェック
                        if (_timer >= _charSpeed)
                        {
                            _timer -= _charSpeed;
                            ProcessCommand(false);
                            // まだ時間が余っていれば次へ
                        }
                        else
                        {
                            // 時間不足なので描画待ち
                            break;
                        }
                    }
                    else
                    {
                        // 非消費コマンド（設定変更など）は即時実行して時間消費しない
                        ProcessCommand(false);
                        // ループ継続
                    }
                }
            }
        }

        /// <summary>
        /// 1コマンド分の処理を実行します。
        /// </summary>
        /// <param name="instant">即時実行フラグ（スキップ時）</param>
        private void ProcessCommand(bool instant, bool silent = false)
        {
            if (_commandIndex >= _commands.Count)
            {
                _isBusy = false;
                // 全て表示終了後、最後の入力待ち状態にする
                _waitInput = true;
                return;
            }

            var cmd = _commands[_commandIndex];
            _commandIndex++;

            switch (cmd.Type)
            {
                case CmdType.Text:
                    // 描画オブジェクト作成
                    // プロポーショナルフォント対応: 1文字ずつ幅を計測して配置
                    foreach (char c in cmd.StringValue)
                    {
                        string charStr = c.ToString();
                        
                        // 改行文字などはスキップ（本来コマンドで分離されているはずだが念のため）
                        if (c == '\n' || c == '\r') continue;

                        // 文字サイズの計測
                        Vector2 size = Ton.Gra.MeasureString(charStr, _currentFontId);
                        // スケール適用
                        float charWidth = size.X * _currentScale;
                        float charHeight = size.Y * _currentScale;

                        // 文字を置く前に、必要なら自動改行する
                        // 折り返し起点の単一半角スペースだけは行頭へ残さず吸収する
                        AutoLineBreakResult textLineBreakResult = EnsureAutoLineBreakForText(charStr);
                        if (textLineBreakResult == AutoLineBreakResult.SkipCurrent)
                        {
                            if (!instant && !silent) RegisterLipSyncCharacter(c);
                            continue;
                        }
                        if (textLineBreakResult == AutoLineBreakResult.RetryCurrentCommand)
                        {
                            // Text コマンドは現状 1 文字単位で構築しているため、
                            // オーバーフロー時は同じ文字を次ページで再実行させる。
                            _commandIndex--;
                            return;
                        }

                        // 行の最大高さを更新
                        _currentLineMaxHeight = Math.Max(_currentLineMaxHeight, charHeight);

                        var obj = new DrawObject
                        {
                            Text = charStr,
                            X = (int)_cursorX,
                            Y = (int)_cursorY,
                            Color = _currentColor,
                            Scale = _currentScale,
                            Rotate = _currentRotate,
                            FontId = _currentFontId,
                            ShakeX = _currentShakeX,
                            ShakeY = _currentShakeY,
                            ShakeSpeed = _currentShakeSpeed,
                            Visible = true
                        };
                        _drawObjects.Add(obj);
                        if (!instant && !silent) RegisterLipSyncCharacter(c);

                        // カーソルを進める (文字幅 + カーニングオフセット)
                        _cursorX += charWidth + _kerningOffset;
                    }
                    break;

                case CmdType.NewLine:
                    MoveCursorToNextLine(!instant);
                    break;

                case CmdType.SetSize:
                    _currentScale = cmd.IntValue / 24f; // 基準サイズ24pt
                    break;

                case CmdType.SetColor:
                    _currentColor = cmd.ColorValue;
                    break;

                case CmdType.SetSpeed:
                    // 安全策: 0以下は1msにする
                    int sp = cmd.IntValue;
                    if (sp <= 0) sp = 1;
                    _charSpeed = sp;
                    break;

                case CmdType.SetRotate:
                    _currentRotate = cmd.FloatValue;
                    break;

                case CmdType.SetShake:
                    _currentShakeX = cmd.ShakeX;
                    _currentShakeY = cmd.ShakeY;
                    _currentShakeSpeed = cmd.ShakeSpeed;
                    break;
                
                case CmdType.SetFont:
                    if (string.IsNullOrEmpty(cmd.StringValue))
                    {
                        // リセット(null)
                        _currentFontId = null;
                    }
                    else
                    {
                        // フォントが存在するか確認し、存在する場合のみ変更（なければ無視）
                        if (Ton.Gra.HasFont(cmd.StringValue))
                        {
                            _currentFontId = cmd.StringValue;
                        }
                    }
                    break;

                case CmdType.Reset:
                    ResetStyle(false); // inputタグの状態は維持する
                    break;

                case CmdType.Wait:
                    ResetLipSync();
                    if (!instant) _waitTimer = cmd.IntValue;
                    break;
                
                case CmdType.Icon:
                    // テクスチャサイズを取得してカーソルを進める
                    var tex = Ton.Gra.GetOrLoadTexture(cmd.StringValue);
                    int iconW = 40; // デフォルト
                    int iconH = 40;
                    if (tex != null)
                    {
                        iconW = tex.Width;
                        iconH = tex.Height;
                    }

                    // アイコンを置く前に、必要なら自動改行する
                    AutoLineBreakResult iconLineBreakResult = EnsureAutoLineBreakForIcon(iconW);
                    if (iconLineBreakResult == AutoLineBreakResult.RetryCurrentCommand)
                    {
                        _commandIndex--;
                        return;
                    }

                    // 行の最大高さを更新
                    _currentLineMaxHeight = Math.Max(_currentLineMaxHeight, iconH);

                    var icon = new DrawObject
                    {
                         IconName = cmd.StringValue,
                         X = (int)_cursorX, 
                         Y = (int)_cursorY,
                         Scale = 1.0f,
                         ShakeX = _currentShakeX,
                         ShakeY = _currentShakeY,
                         ShakeSpeed = _currentShakeSpeed,
                         Visible = true
                    };
                    _drawObjects.Add(icon);
                    _cursorX += iconW + _kerningOffset; // アイコン幅分進める（カーニング適用）
                    break;

                case CmdType.Next:
                    if (cmd.IntValue > 0)
                    {
                        // 時間指定がある場合は強制待機後に自動送り
                        _forceNextWaitTimer = cmd.IntValue;
                        // 強制待機中も入力をブロックするために待機フラグを立てておく
                        // ただしDrawでのアイコン表示区分けが必要なら別フラグにするが、今回は兼用する
                        _waitInput = true;
                    }
                    else
                    {
                        // 通常の入力待ち
                        _waitInput = true;
                    }
                    // ここで処理を中断し、次のUpdate/Next呼び出しを待つ
                    break;

                case CmdType.Event:
                    _eventQueue.Enqueue(cmd.StringValue);
                    break;

                case CmdType.End:
                    _isScriptEnded = true;
                    _waitInput = true;
                    break;

                case CmdType.Input:
                    _isInputEnabled = (cmd.IntValue != 0);
                    break;

                case CmdType.PlayBgm:
                    Ton.Sound.PlayBGM(cmd.StringValue, 0.0f, cmd.FloatValue);
                    break;

                case CmdType.StopBgm:
                    Ton.Sound.StopBGM(Math.Max(0.0f, cmd.FloatValue));
                    break;

                case CmdType.PlaySe:
                    Ton.Sound.PlaySE(cmd.StringValue, cmd.FloatValue);
                    break;

                case CmdType.ScreenShake:
                    Ton.Gra.ShakeScreen(cmd.FloatValue, cmd.ShakeX, cmd.ShakeY, cmd.ShakeSpeed);
                    break;
            }
        }

        /// <summary>
        /// 明示改行または自動改行でカーソルを次の行へ移動します。
        /// </summary>
        /// <param name="consumeTime">改行で文字送り時間を消費するかどうか</param>
        /// <returns>縦方向オーバーフローによりページ送り待ちへ入った場合は true</returns>
        private bool MoveCursorToNextLine(bool consumeTime)
        {
            _cursorX = _windowRect.X;

            // 現在行に何も描かれていない場合でも、標準文字高で行送りできるようにする
            float lineHeight = _currentLineMaxHeight;
            if (lineHeight <= 0)
            {
                lineHeight = Ton.Gra.MeasureString("A", _currentFontId).Y * _currentScale;
            }

            _cursorY += lineHeight + _lineSpacing;
            _currentLineMaxHeight = 0f;

            if (consumeTime)
            {
                _timer = 0;
            }

            return HandleVerticalOverflowAfterLineAdvance();
        }

        private void ResetStyle(bool fullReset = true)
        {
            _currentScale = _defaultScale;
            _currentColor = Color.White;
            _charSpeed = _defaultCharSpeed;
            _currentRotate = 0f;
            _currentFontId = null;
            _currentShakeX = 0f;
            _currentShakeY = 0f;

            _currentShakeSpeed = 20f;
            if (fullReset)
            {
                _isInputEnabled = true;
            }
        }

        /// <summary>
        /// テキスト描画前に必要なら自動改行を行います。
        /// </summary>
        /// <param name="text">これから描画する文字列</param>
        /// <returns>自動改行後の現在文字の扱い</returns>
        private AutoLineBreakResult EnsureAutoLineBreakForText(string text)
        {
            if (string.IsNullOrEmpty(text) || IsAtLineStart())
            {
                return AutoLineBreakResult.Continue;
            }

            WrapLookaheadResult lookahead = GetWrapLookaheadForText(text);
            if (!lookahead.AllowBreakBefore || lookahead.PreferredWidth <= 0f)
            {
                return AutoLineBreakResult.Continue;
            }

            float remainingWidth = _windowRect.Right - _cursorX;
            if (lookahead.PreferredWidth > remainingWidth)
            {
                bool isOverflowHandled = MoveCursorToNextLine(false);
                if (isOverflowHandled)
                {
                    return lookahead.SkipCurrentTextAfterWrap ? AutoLineBreakResult.SkipCurrent : AutoLineBreakResult.RetryCurrentCommand;
                }

                return lookahead.SkipCurrentTextAfterWrap ? AutoLineBreakResult.SkipCurrent : AutoLineBreakResult.Continue;
            }

            return AutoLineBreakResult.Continue;
        }

        /// <summary>
        /// アイコン描画前に必要なら自動改行を行います。
        /// </summary>
        /// <param name="iconWidth">アイコン幅</param>
        /// <returns>自動改行後の現在要素の扱い</returns>
        private AutoLineBreakResult EnsureAutoLineBreakForIcon(int iconWidth)
        {
            if (iconWidth <= 0 || IsAtLineStart())
            {
                return AutoLineBreakResult.Continue;
            }

            float remainingWidth = _windowRect.Right - _cursorX;
            if (iconWidth > remainingWidth)
            {
                return MoveCursorToNextLine(false) ? AutoLineBreakResult.RetryCurrentCommand : AutoLineBreakResult.Continue;
            }

            return AutoLineBreakResult.Continue;
        }

        /// <summary>
        /// 行送り後に縦方向の描画範囲を超えたかどうかを判定し、必要ならページ送り待ちへ移行します。
        /// </summary>
        /// <returns>ページ送り待ちへ移行した場合は true</returns>
        private bool HandleVerticalOverflowAfterLineAdvance()
        {
            if (_verticalOverflowMode == MessageVerticalOverflowMode.Ignore)
            {
                return false;
            }

            float nextLineHeight = GetDefaultLineHeightForCurrentStyle();
            if (_cursorY + nextLineHeight <= _windowRect.Bottom)
            {
                return false;
            }

            switch (_verticalOverflowMode)
            {
                case MessageVerticalOverflowMode.ForceAutoNext:
                    EnterVerticalOverflowWait(_verticalOverflowAutoNextWaitMs);
                    return true;
                case MessageVerticalOverflowMode.ForceNext:
                default:
                    EnterVerticalOverflowWait(null);
                    return true;
            }
        }

        /// <summary>
        /// 現在スタイルにおける標準行高を取得します。
        /// </summary>
        /// <returns>標準行高</returns>
        private float GetDefaultLineHeightForCurrentStyle()
        {
            return Ton.Gra.MeasureString("A", _currentFontId).Y * _currentScale;
        }

        /// <summary>
        /// 縦方向オーバーフロー用の入力待ち状態へ移行します。
        /// </summary>
        /// <param name="waitMs">自動ページ送りまでの待機時間(ms)。null は手動送り。</param>
        private void EnterVerticalOverflowWait(int? waitMs)
        {
            // 現在ページの表示を確定したまま処理だけ止め、次の入力または自動送りを待つ。
            _waitInput = true;
            _waitTimer = 0;
            _timer = 0;
            _forceNextWaitTimer = waitMs;
        }

        /// <summary>
        /// 現在の文字に対して、折り返し判定で使う優先幅を取得します。
        /// </summary>
        /// <param name="text">現在の文字列</param>
        /// <returns>折り返し判定用の幅</returns>
        private WrapLookaheadResult GetWrapLookaheadForText(string text)
        {
            WrapLayoutState state = CreateCurrentWrapLayoutState();
            float currentWidth = MeasureTextWidth(text, state.Scale, state.FontId);
            WrapLookaheadResult result = new WrapLookaheadResult
            {
                PreferredWidth = currentWidth,
                AllowBreakBefore = true,
                SkipCurrentTextAfterWrap = false
            };

            if (_lineBreakMode != MessageLineBreakMode.TokenAware)
            {
                return result;
            }

            if (!TryGetSingleTextCharacter(text, out char currentChar))
            {
                return result;
            }

            if (IsLineHeadProhibitedCharacter(currentChar))
            {
                result.AllowBreakBefore = false;
                return result;
            }

            if (IsHalfWidthSpace(currentChar))
            {
                return BuildSingleSpaceWrapLookahead(currentWidth, state);
            }

            if (!IsWordTokenCharacter(currentChar))
            {
                return result;
            }

            // 長い語の途中で再度語単位保護へ戻ると、行末に余白を残したまま改行しやすくなります。
            // 語単位保護は語頭でだけ適用し、途中に入ったら文字単位折り返しを維持します。
            if (!IsWordTokenStart())
            {
                return result;
            }

            int index = _commandIndex;
            WrapLayoutState lookaheadState = state;
            float preferredWidth = currentWidth;

            // 語の途中で改行しにくくするため、後続の語文字を同一候補へ含めます。
            preferredWidth = CollectWordTokenWidth(preferredWidth, ref index, ref lookaheadState);
            // 句読点や閉じ記号が行頭に来にくいよう、語の後続禁則文字も含めます。
            preferredWidth = CollectLineHeadProhibitedWidth(preferredWidth, ref index, ref lookaheadState);

            // ひとまとまり全体が1行へ収まらない場合は、語単位保護を諦めて文字単位で折り返します。
            if (preferredWidth > _windowRect.Width)
            {
                result.PreferredWidth = currentWidth;
                return result;
            }

            result.PreferredWidth = preferredWidth;
            return result;
        }

        /// <summary>
        /// 単一半角スペース用の折り返し先読み結果を構築します。
        /// </summary>
        /// <param name="currentWidth">現在のスペース幅</param>
        /// <param name="state">現在スタイル</param>
        /// <returns>折り返し先読み結果</returns>
        private WrapLookaheadResult BuildSingleSpaceWrapLookahead(float currentWidth, WrapLayoutState state)
        {
            int index = _commandIndex;
            WrapLayoutState lookaheadState = state;
            WrapLookaheadResult result = new WrapLookaheadResult
            {
                PreferredWidth = currentWidth,
                AllowBreakBefore = true,
                SkipCurrentTextAfterWrap = false
            };

            // 単一半角スペースだけを吸収対象にし、連続スペースは意図的な整形として保持します。
            if (!TryMeasureNextDisplayClusterWidth(ref index, ref lookaheadState, out float nextClusterWidth, out bool startsWithHalfWidthSpace))
            {
                return result;
            }

            if (startsWithHalfWidthSpace)
            {
                return result;
            }

            result.PreferredWidth = AppendDisplayWidth(currentWidth, nextClusterWidth);
            result.SkipCurrentTextAfterWrap = true;
            return result;
        }

        /// <summary>
        /// 後続する語文字列の幅を収集します。
        /// </summary>
        /// <param name="baseWidth">現在までの幅</param>
        /// <param name="index">先読みインデックス</param>
        /// <param name="state">仮想スタイル状態</param>
        /// <returns>収集後の幅</returns>
        private float CollectWordTokenWidth(float baseWidth, ref int index, ref WrapLayoutState state)
        {
            float width = baseWidth;

            while (index < _commands.Count)
            {
                MessageCommand command = _commands[index];
                if (TryApplyLookaheadLayoutCommand(command, ref state))
                {
                    index++;
                    continue;
                }

                if (IsLookaheadSkippableCommand(command.Type))
                {
                    index++;
                    continue;
                }

                if (!TryGetSingleTextCharacter(command, out char nextChar) || !IsWordTokenCharacter(nextChar))
                {
                    break;
                }

                width = AppendDisplayWidth(width, MeasureTextWidth(command.StringValue, state.Scale, state.FontId));
                index++;
            }

            return width;
        }

        /// <summary>
        /// 後続する行頭禁則文字列の幅を収集します。
        /// </summary>
        /// <param name="baseWidth">現在までの幅</param>
        /// <param name="index">先読みインデックス</param>
        /// <param name="state">仮想スタイル状態</param>
        /// <returns>収集後の幅</returns>
        private float CollectLineHeadProhibitedWidth(float baseWidth, ref int index, ref WrapLayoutState state)
        {
            float width = baseWidth;

            while (index < _commands.Count)
            {
                MessageCommand command = _commands[index];
                if (TryApplyLookaheadLayoutCommand(command, ref state))
                {
                    index++;
                    continue;
                }

                if (IsLookaheadSkippableCommand(command.Type))
                {
                    index++;
                    continue;
                }

                if (!TryGetSingleTextCharacter(command, out char nextChar) || !IsLineHeadProhibitedCharacter(nextChar))
                {
                    break;
                }

                width = AppendDisplayWidth(width, MeasureTextWidth(command.StringValue, state.Scale, state.FontId));
                index++;
            }

            return width;
        }

        /// <summary>
        /// 次の表示単位の幅を測定します。
        /// </summary>
        /// <param name="index">先読みインデックス</param>
        /// <param name="state">仮想スタイル状態</param>
        /// <param name="width">測定された幅</param>
        /// <param name="startsWithHalfWidthSpace">次の表示単位が半角スペースで始まるかどうか</param>
        /// <returns>表示単位を取得できた場合は true</returns>
        private bool TryMeasureNextDisplayClusterWidth(ref int index, ref WrapLayoutState state, out float width, out bool startsWithHalfWidthSpace)
        {
            width = 0f;
            startsWithHalfWidthSpace = false;

            while (index < _commands.Count)
            {
                MessageCommand command = _commands[index];
                if (TryApplyLookaheadLayoutCommand(command, ref state))
                {
                    index++;
                    continue;
                }

                if (IsLookaheadSkippableCommand(command.Type))
                {
                    index++;
                    continue;
                }

                if (TryGetSingleTextCharacter(command, out char nextChar))
                {
                    startsWithHalfWidthSpace = IsHalfWidthSpace(nextChar);
                    if (startsWithHalfWidthSpace)
                    {
                        return false;
                    }

                    width = MeasureTextWidth(command.StringValue, state.Scale, state.FontId);
                    index++;

                    if (IsWordTokenCharacter(nextChar))
                    {
                        width = CollectWordTokenWidth(width, ref index, ref state);
                        width = CollectLineHeadProhibitedWidth(width, ref index, ref state);
                    }
                    else if (IsLineHeadProhibitedCharacter(nextChar))
                    {
                        width = CollectLineHeadProhibitedWidth(width, ref index, ref state);
                    }

                    return true;
                }

                if (command.Type == CmdType.Icon)
                {
                    width = GetIconWidth(command.StringValue);
                    index++;
                    return true;
                }

                if (DoesLookaheadBreakFlow(command.Type))
                {
                    return false;
                }

                index++;
            }

            return false;
        }

        /// <summary>
        /// 現在カーソルが行頭にあるかどうかを返します。
        /// </summary>
        /// <returns>行頭にある場合は true</returns>
        private bool IsAtLineStart()
        {
            return _cursorX <= _windowRect.X + 0.01f;
        }

        /// <summary>
        /// 指定文字列の描画幅を測定します。
        /// </summary>
        /// <param name="text">測定対象文字列</param>
        /// <returns>描画幅</returns>
        private float MeasureTextWidth(string text)
        {
            return MeasureTextWidth(text, _currentScale, _currentFontId);
        }

        /// <summary>
        /// 指定スタイルで文字列の描画幅を測定します。
        /// </summary>
        /// <param name="text">測定対象文字列</param>
        /// <param name="scale">スケール</param>
        /// <param name="fontId">フォントID</param>
        /// <returns>描画幅</returns>
        private float MeasureTextWidth(string text, float scale, string fontId)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0f;
            }

            float width = 0f;
            bool isFirst = true;
            foreach (char c in text)
            {
                string charStr = c.ToString();
                Vector2 size = Ton.Gra.MeasureString(charStr, fontId);
                width += size.X * scale;
                if (!isFirst)
                {
                    width += _kerningOffset;
                }

                isFirst = false;
            }

            return width;
        }

        /// <summary>
        /// 現在の描画スタイルから先読み用スタイル状態を生成します。
        /// </summary>
        /// <returns>先読み用スタイル状態</returns>
        private WrapLayoutState CreateCurrentWrapLayoutState()
        {
            return new WrapLayoutState
            {
                Scale = _currentScale,
                FontId = _currentFontId
            };
        }

        /// <summary>
        /// 先読み中に幅へ影響するコマンドを仮想スタイルへ反映します。
        /// </summary>
        /// <param name="command">先読み対象コマンド</param>
        /// <param name="state">仮想スタイル状態</param>
        /// <returns>幅へ影響するコマンドを処理した場合は true</returns>
        private bool TryApplyLookaheadLayoutCommand(MessageCommand command, ref WrapLayoutState state)
        {
            switch (command.Type)
            {
                case CmdType.SetSize:
                    state.Scale = command.IntValue / 24f;
                    return true;
                case CmdType.SetFont:
                    if (string.IsNullOrEmpty(command.StringValue))
                    {
                        state.FontId = null;
                    }
                    else if (Ton.Gra.HasFont(command.StringValue))
                    {
                        state.FontId = command.StringValue;
                    }
                    return true;
                case CmdType.Reset:
                    state.Scale = _defaultScale;
                    state.FontId = null;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 先読み中に表示を分断しないコマンドかどうかを判定します。
        /// </summary>
        /// <param name="type">コマンド種別</param>
        /// <returns>表示を分断しない場合は true</returns>
        private bool IsLookaheadSkippableCommand(CmdType type)
        {
            switch (type)
            {
                case CmdType.SetColor:
                case CmdType.SetSpeed:
                case CmdType.SetRotate:
                case CmdType.SetShake:
                case CmdType.Wait:
                case CmdType.Event:
                case CmdType.Input:
                case CmdType.PlayBgm:
                case CmdType.StopBgm:
                case CmdType.PlaySe:
                case CmdType.ScreenShake:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 先読みを打ち切るコマンドかどうかを判定します。
        /// </summary>
        /// <param name="type">コマンド種別</param>
        /// <returns>先読みを打ち切る場合は true</returns>
        private bool DoesLookaheadBreakFlow(CmdType type)
        {
            switch (type)
            {
                case CmdType.NewLine:
                case CmdType.Next:
                case CmdType.End:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 表示要素の幅を追加します。
        /// </summary>
        /// <param name="baseWidth">現在までの幅</param>
        /// <param name="displayWidth">追加する表示幅</param>
        /// <returns>追加後の幅</returns>
        private float AppendDisplayWidth(float baseWidth, float displayWidth)
        {
            if (displayWidth <= 0f)
            {
                return baseWidth;
            }

            if (baseWidth > 0f)
            {
                baseWidth += _kerningOffset;
            }

            return baseWidth + displayWidth;
        }

        /// <summary>
        /// アイコンの描画幅を取得します。
        /// </summary>
        /// <param name="iconName">アイコン名</param>
        /// <returns>描画幅</returns>
        private float GetIconWidth(string iconName)
        {
            var tex = Ton.Gra.GetOrLoadTexture(iconName);
            if (tex != null)
            {
                return tex.Width;
            }

            return 40f;
        }

        /// <summary>
        /// テキストコマンドが単一文字を表しているかどうかを判定します。
        /// </summary>
        /// <param name="command">判定対象コマンド</param>
        /// <param name="textChar">取得した文字</param>
        /// <returns>単一文字を取得できた場合は true</returns>
        private bool TryGetSingleTextCharacter(MessageCommand command, out char textChar)
        {
            textChar = '\0';
            if (command == null || command.Type != CmdType.Text || !TryGetSingleTextCharacter(command.StringValue, out textChar))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// 文字列が単一文字かどうかを判定します。
        /// </summary>
        /// <param name="text">判定対象文字列</param>
        /// <param name="textChar">取得した文字</param>
        /// <returns>単一文字を取得できた場合は true</returns>
        private bool TryGetSingleTextCharacter(string text, out char textChar)
        {
            textChar = '\0';
            if (string.IsNullOrEmpty(text) || text.Length != 1)
            {
                return false;
            }

            textChar = text[0];
            return true;
        }

        /// <summary>
        /// 半角スペースかどうかを判定します。
        /// </summary>
        /// <param name="c">判定対象文字</param>
        /// <returns>半角スペースの場合は true</returns>
        private bool IsHalfWidthSpace(char c)
        {
            return c == ' ';
        }

        /// <summary>
        /// 現在文字が語頭かどうかを判定します。
        /// </summary>
        /// <returns>語頭の場合は true</returns>
        private bool IsWordTokenStart()
        {
            int index = _commandIndex - 2;
            while (index >= 0)
            {
                MessageCommand command = _commands[index];
                if (TryGetSingleTextCharacter(command, out char previousChar))
                {
                    return !IsWordTokenCharacter(previousChar);
                }

                if (command.Type == CmdType.Icon || DoesLookaheadBreakFlow(command.Type))
                {
                    return true;
                }

                index--;
            }

            return true;
        }

        /// <summary>
        /// 語としてまとめる対象文字かどうかを判定します。
        /// </summary>
        /// <param name="c">判定対象文字</param>
        /// <returns>語文字なら true</returns>
        private bool IsWordTokenCharacter(char c)
        {
            if (IsCjkOrKana(c))
            {
                return false;
            }

            if (char.IsLetterOrDigit(c))
            {
                return true;
            }

            switch (c)
            {
                case '_':
                case '-':
                case '\'':
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 行頭に出したくない文字かどうかを判定します。
        /// </summary>
        /// <param name="c">判定対象文字</param>
        /// <returns>行頭禁則文字なら true</returns>
        private bool IsLineHeadProhibitedCharacter(char c)
        {
            return LineHeadProhibitedCharacters.IndexOf(c) >= 0 || "！？：；％‰…‥—".IndexOf(c) >= 0 ||
                (_activeTextLocale == "zh-Hans" && "〞".IndexOf(c) >= 0) ||
                (_activeTextLocale == "zh-Hant" && "﹐﹑﹒﹔﹕﹖﹗﹚﹜﹞".IndexOf(c) >= 0);
        }

        /// <summary>
        /// CJK やかな文字に該当するかどうかを判定します。
        /// </summary>
        /// <param name="c">判定対象文字</param>
        /// <returns>CJK やかな文字の場合は true</returns>
        private bool IsCjkOrKana(char c)
        {
            return
                (c >= '\u3040' && c <= '\u30ff') ||
                (c >= '\u3400' && c <= '\u4dbf') ||
                (c >= '\u4e00' && c <= '\u9fff') ||
                (c >= '\uf900' && c <= '\ufaff') ||
                (c >= '\uff66' && c <= '\uff9f');
        }

        /// <summary>
        /// メッセージの描画を行います。
        /// </summary>
        public void Draw()
        {
            if (!_isActive) return;

            // テキスト・アイコン描画
            var rng = new Random(); // 簡易ランダム (毎フレーム生成は非効率だが、振動のようなエフェクトなら許容範囲、本来はメンバー変数推奨)
            foreach (var obj in _drawObjects)
            {
                if (obj.Visible)
                {
                    float angleRad = MathHelper.ToRadians(obj.Rotate);

                    if (obj.Text != null)
                    {
                        float shakeX = 0, shakeY = 0;
                        if (obj.ShakeX > 0 || obj.ShakeY > 0)
                        {
                            float time = (float)_shakeTimer;
                            if (obj.ShakeX > 0) shakeX = (float)Math.Sin(time * obj.ShakeSpeed) * obj.ShakeX;
                            if (obj.ShakeY > 0) shakeY = (float)Math.Sin(time * obj.ShakeSpeed * 1.3f + 1.0f) * obj.ShakeY;
                        }

                        if (obj.Rotate == 0f)
                        {
                            Ton.Gra.DrawText(obj.Text, (int)(obj.X + shakeX), (int)(obj.Y + shakeY), obj.Color, obj.Scale, obj.FontId);
                        }
                        else
                        {
                            Ton.Gra.DrawTextEx(obj.Text, obj.X + shakeX, obj.Y + shakeY, obj.Color, obj.Scale, angleRad, obj.FontId);
                        }
                    }
                    else if (obj.IconName != null)
                    {
                        var tex = Ton.Gra.GetOrLoadTexture(obj.IconName);
                        int w = (tex != null) ? tex.Width : 0;
                        int h = (tex != null) ? tex.Height : 0;
                        
                        float shakeX = 0, shakeY = 0;
                        if (obj.ShakeX > 0 || obj.ShakeY > 0)
                        {
                            float time = (float)_shakeTimer;
                            if (obj.ShakeX > 0) shakeX = (float)Math.Sin(time * obj.ShakeSpeed) * obj.ShakeX;
                            if (obj.ShakeY > 0) shakeY = (float)Math.Sin(time * obj.ShakeSpeed * 1.3f + 1.0f) * obj.ShakeY;
                        }

                        if (obj.Rotate == 0f)
                        {
                            Ton.Gra.Draw(obj.IconName, (int)(obj.X + shakeX), (int)(obj.Y + shakeY), 0, 0, w, h);
                        }
                        else
                        {
                            // DrawExはfloat座標を受け取る
                            var param = new TonDrawParamEx
                            {
                                Angle = angleRad,
                                ScaleX = 1.0f, // アイコンは基本スケール1.0 (obj.Scaleを使うならここ)
                                ScaleY = 1.0f,
                                Alpha = 1.0f
                            };
                            // DrawExは中心回転用に原点を設定するが、Drawは左上座標。
                            // DrawTextExと同様、左上指定座標+中心へのオフセットを渡す
                             Ton.Gra.DrawEx(obj.IconName, obj.X + w/2f + shakeX, obj.Y + h/2f + shakeY, 0, 0, w, h, param);
                        }
                    }
                }
            }
            
            // 入力待ちアイコン（点滅）
            // 強制ページ送り待機中は表示しない
            if (IsWaitingForInput())
            {
                 long blink = System.Environment.TickCount / 500;
                 if (blink % 2 == 0)
                 {
                     bool drawn = false;
                     // カスタムアイコンが設定されていれば画像を描画
                     if (!string.IsNullOrEmpty(_inputWaitingIconId))
                     {
                         var tex = Ton.Gra.GetOrLoadTexture(_inputWaitingIconId);
                         // テクスチャがロードできた場合のみ描画
                         if (tex != null)
                         {
                             // ウィンドウの右下に配置
                             int x = _windowRect.Right - tex.Width;
                             int y = _windowRect.Bottom - tex.Height;
                             
                             // 描画 (色やアルファが必要な場合は適宜修正、ここでは白/不透明)
                             Ton.Gra.Draw(_inputWaitingIconId, x, y, 0, 0, tex.Width, tex.Height);
                             drawn = true;
                         }
                     }

                     // カスタムアイコンがない、またはロード失敗時はデフォルトの矩形を表示
                     if (!drawn)
                     {
                         Ton.Gra.FillRect(_windowRect.Right - 20, _windowRect.Bottom - 20, 20, 20, Color.White);
                     }
                 }
            }
        }

        private void ParseScript()
        {
            _commands = new List<MessageCommand>();

            string normalized = (_rawScript ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            // 言語別の改行マーカーは通常の明示改行と同じ処理を通します。
            normalized = System.Text.RegularExpressions.Regex.Replace(
                normalized, @"\[br(?::([A-Za-z_-]+))?\]", match =>
                {
                    string locale = match.Groups[1].Value;
                    return locale.Length == 0 || string.Equals(locale, _activeTextLocale, StringComparison.OrdinalIgnoreCase) ||
                        (NormalizeLocale(locale) != "default" && NormalizeLocale(locale) == _activeTextLocale)
                        ? "\n" : string.Empty;
                }, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string[] rawLines = normalized.Split('\n');
            var scriptLines = new List<string>();

            foreach (string rawLine in rawLines)
            {
                string line = rawLine ?? string.Empty;
                string trimmed = line.Trim();

                // コメント行（行頭';'）は完全無視
                if (trimmed.StartsWith(";"))
                {
                    continue;
                }

                // 空行（改行コードのみの行）は表示に使わない
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }

                scriptLines.Add(line);
            }

            for (int i = 0; i < scriptLines.Count; i++)
            {
                string line = scriptLines[i];
                bool isLineStart = true;
                ParseScriptLine(line, ref isLineStart);

                // [blankline] 単独行はタグ自身が改行を制御するため、行末改行を重複させない
                bool isStandaloneBlankline = string.Equals(line.Trim(), "[blankline]", StringComparison.OrdinalIgnoreCase);
                if (!isStandaloneBlankline && i < scriptLines.Count - 1)
                {
                    _commands.Add(new MessageCommand { Type = CmdType.NewLine });
                }
            }
            
            // 明示終端が無い場合は [end] 相当を自動追加する
            // 末尾が [next] または [end] の場合は重複追加しない
            if (_commands.Count > 0)
            {
                CmdType lastType = _commands[_commands.Count - 1].Type;
                if (lastType != CmdType.Next && lastType != CmdType.End)
                {
                    _commands.Add(new MessageCommand { Type = CmdType.End });
                }
            }
        }

        private void ParseScriptLine(string line, ref bool isLineStart)
        {
            // 正規表現でタグを分離: \[ ( [^\]]+ ) \]
            // "Hello[wait:10]World" -> "Hello", "[wait:10]", "World"
            string pattern = @"(\[.*?\])";
            string[] parts = Regex.Split(line, pattern);

            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;

                if (part.StartsWith("[") && part.EndsWith("]"))
                {
                    string content = part.Substring(1, part.Length - 2);
                    ParseTag(content, ref isLineStart);
                }
                else
                {
                    foreach (char c in part)
                    {
                        if (c == '\n' || c == '\r')
                        {
                            continue;
                        }

                        _commands.Add(new MessageCommand { Type = CmdType.Text, StringValue = c.ToString() });
                        isLineStart = false;
                    }
                }
            }
        }

        /// <summary>
        /// 時間消費を伴う（文字送り待ちが発生する）コマンドかどうかを判定します。
        /// </summary>
        private bool IsConsumingCommand(CmdType type)
        {
            switch (type)
            {
                case CmdType.Text:
                case CmdType.Icon:
                case CmdType.NewLine:
                    return true;
                case CmdType.SetShake:
                case CmdType.Event:
                case CmdType.End:
                case CmdType.PlayBgm:
                case CmdType.StopBgm:
                case CmdType.PlaySe:
                case CmdType.ScreenShake:
                    return false;
                default:
                    return false;
            }
        }

        private bool TryParseFloatInvariant(string value, out float parsed)
        {
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed);
        }

        /// <summary>
        /// 口パク判定に使用する最新の表示文字を記録します。
        /// </summary>
        /// <param name="revealedCharacter">このフレームで新たに表示された文字</param>
        private void RegisterLipSyncCharacter(char revealedCharacter)
        {
            if (IsLipSyncClosingSpace(revealedCharacter))
            {
                ResetLipSync();
            }
            else if (!_lipSyncSpeaking)
            {
                _lipSyncSpeaking = true;
                ResetLipSyncPhase();
            }
        }

        /// <summary>
        /// 口を閉じる扱いにするスペース文字か判定します。
        /// </summary>
        /// <param name="character">判定対象文字</param>
        private bool IsLipSyncClosingSpace(char character)
        {
            return character == ' ' || character == '　';
        }

        private void ParseTag(string tag, ref bool isLineStart)
        {
            // 例: "size:24", "wait:100", "n"
            string[] col = tag.Split(':');
            string key = col[0].ToLower().Trim();
            string val = (col.Length > 1) ? col[1].Trim() : "";

            switch (key)
            {
                case "input":
                    // input:disable / input:enable
                    if (val == "disable")
                    {
                        _commands.Add(new MessageCommand { Type = CmdType.Input, IntValue = 0 });
                    }
                    else
                    {
                        _commands.Add(new MessageCommand { Type = CmdType.Input, IntValue = 1 });
                    }
                    break;

                case "size":
                    if (int.TryParse(val, out int sz)) _commands.Add(new MessageCommand { Type = CmdType.SetSize, IntValue = sz });
                    break;
                case "color":
                     // 色指定（Reflectionで色名を取得）
                     Color c = Color.White;
                     var prop = typeof(Color).GetProperty(val, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
                     if (prop != null) c = (Color)prop.GetValue(null);
                     _commands.Add(new MessageCommand { Type = CmdType.SetColor, ColorValue = c });
                    break;
                case "speed":
                    if (int.TryParse(val, out int sp)) _commands.Add(new MessageCommand { Type = CmdType.SetSpeed, IntValue = sp });
                    break;
                case "rotate":
                    if (float.TryParse(val, out float rot)) _commands.Add(new MessageCommand { Type = CmdType.SetRotate, FloatValue = rot });
                    break;
                case "shake":
                    // shake:val or shake:x,y or shake:x,y,speed
                    {
                        float sx = 0, sy = 0, shakeSpeed = 20f;
                        if (val.Contains(","))
                        {
                            string[] vals = val.Split(',');
                            if (vals.Length > 0) float.TryParse(vals[0], out sx);
                            if (vals.Length > 1) float.TryParse(vals[1], out sy);
                            if (vals.Length > 2) float.TryParse(vals[2], out shakeSpeed);
                        }
                        else
                        {
                            if (float.TryParse(val, out float s))
                            {
                                sx = s;
                                sy = s;
                            }
                        }
                        _commands.Add(new MessageCommand { Type = CmdType.SetShake, ShakeX = sx, ShakeY = sy, ShakeSpeed = shakeSpeed });
                    }
                    break;
                case "reset":
                    _commands.Add(new MessageCommand { Type = CmdType.Reset });
                    break;
                case "wait":
                    if (int.TryParse(val, out int w)) _commands.Add(new MessageCommand { Type = CmdType.Wait, IntValue = w });
                    break;
                case "icon":
                    _commands.Add(new MessageCommand { Type = CmdType.Icon, StringValue = val });
                    isLineStart = false;
                    break;
                case "blankline":
                    if (isLineStart)
                    {
                        _commands.Add(new MessageCommand { Type = CmdType.NewLine });
                    }
                    else
                    {
                        // 行中に埋め込まれた場合は改行 + 空行1行を挿入する
                        _commands.Add(new MessageCommand { Type = CmdType.NewLine });
                        _commands.Add(new MessageCommand { Type = CmdType.NewLine });
                    }
                    isLineStart = true;
                    break;
                case "next":
                    int nextWait = 0;
                    if (!string.IsNullOrEmpty(val)) int.TryParse(val, out nextWait);
                    _commands.Add(new MessageCommand { Type = CmdType.Next, IntValue = nextWait });
                    break;
                case "event":
                    _commands.Add(new MessageCommand { Type = CmdType.Event, StringValue = val });
                    break;
                case "font":
                    _commands.Add(new MessageCommand { Type = CmdType.SetFont, StringValue = val });
                    break;
                case "var":
                    {
                        string variableText = "null";
                        if (!string.IsNullOrWhiteSpace(val) && _variables.TryGetValue(val, out string mappedValue))
                        {
                            variableText = mappedValue ?? string.Empty;
                        }

                        foreach (char ch in variableText)
                        {
                            if (ch == '\n')
                            {
                                _commands.Add(new MessageCommand { Type = CmdType.NewLine });
                                isLineStart = true;
                            }
                            else if (ch == '\r')
                            {
                                // \r は無視
                            }
                            else
                            {
                                _commands.Add(new MessageCommand { Type = CmdType.Text, StringValue = ch.ToString() });
                                isLineStart = false;
                            }
                        }
                    }
                    break;
                case "end":
                    _commands.Add(new MessageCommand { Type = CmdType.End });
                    break;
                case "bgm":
                    {
                        // bgm:name or bgm:name,volume
                        string[] vals = val.Split(',');
                        string bgmName = (vals.Length > 0) ? vals[0].Trim() : "";
                        float volume = 1.0f;
                        if (vals.Length > 1)
                        {
                            if (!TryParseFloatInvariant(vals[1].Trim(), out volume))
                            {
                                volume = 1.0f;
                            }
                        }

                        if (!string.IsNullOrEmpty(bgmName))
                        {
                            _commands.Add(new MessageCommand { Type = CmdType.PlayBgm, StringValue = bgmName, FloatValue = MathHelper.Clamp(volume, 0.0f, 1.0f) });
                        }
                    }
                    break;
                case "bgmstop":
                case "stopbgm":
                case "bgm_stop":
                    {
                        // bgmstop or bgmstop:fadeSeconds
                        float fadeSeconds = 0.0f;
                        if (!string.IsNullOrEmpty(val) && !TryParseFloatInvariant(val, out fadeSeconds))
                        {
                            fadeSeconds = 0.0f;
                        }

                        _commands.Add(new MessageCommand
                        {
                            Type = CmdType.StopBgm,
                            FloatValue = Math.Max(0.0f, fadeSeconds)
                        });
                    }
                    break;
                case "se":
                    {
                        // se:name or se:name,volume
                        string[] vals = val.Split(',');
                        string seName = (vals.Length > 0) ? vals[0].Trim() : "";
                        float volume = 1.0f;
                        if (vals.Length > 1)
                        {
                            if (!TryParseFloatInvariant(vals[1].Trim(), out volume))
                            {
                                volume = 1.0f;
                            }
                        }

                        if (!string.IsNullOrEmpty(seName))
                        {
                            _commands.Add(new MessageCommand { Type = CmdType.PlaySe, StringValue = seName, FloatValue = MathHelper.Clamp(volume, 0.0f, 1.0f) });
                        }
                    }
                    break;
                case "shakescreen":
                case "screen_shake":
                case "screenshake":
                    {
                        // screenshake:seconds,ratioX,ratioY,frequency
                        // ratio/frequencyは省略可
                        float seconds = 0.2f;
                        float ratioX = 0.01f;
                        float ratioY = 0.01f;
                        float frequency = 20.0f;

                        if (!string.IsNullOrEmpty(val))
                        {
                            string[] vals = val.Split(',');
                            if (vals.Length > 0)
                            {
                                float parsed;
                                if (TryParseFloatInvariant(vals[0].Trim(), out parsed)) seconds = parsed;
                            }
                            if (vals.Length > 1)
                            {
                                float parsed;
                                if (TryParseFloatInvariant(vals[1].Trim(), out parsed)) ratioX = parsed;
                            }
                            if (vals.Length > 2)
                            {
                                float parsed;
                                if (TryParseFloatInvariant(vals[2].Trim(), out parsed)) ratioY = parsed;
                            }
                            if (vals.Length > 3)
                            {
                                float parsed;
                                if (TryParseFloatInvariant(vals[3].Trim(), out parsed)) frequency = parsed;
                            }
                        }

                        if (seconds > 0)
                        {
                            _commands.Add(new MessageCommand
                            {
                                Type = CmdType.ScreenShake,
                                FloatValue = seconds,
                                ShakeX = MathHelper.Clamp(ratioX, 0.0f, 1.0f),
                                ShakeY = MathHelper.Clamp(ratioY, 0.0f, 1.0f),
                                ShakeSpeed = Math.Max(0.0f, frequency)
                            });
                        }
                    }
                    break;
            }
        }
    }
}
