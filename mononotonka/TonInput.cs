using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Mononotonka
{
    /// <summary>
    /// 入力管理クラスです。
    /// キーボード、ゲームパッドの状態を取得し、ボタン入力として処理します。
    /// </summary>
    /// <summary>
    /// マウスボタンの定義
    /// </summary>
    public enum MouseButton
    {
        Left,
        Right,
        Middle,
        XButton1,
        XButton2
    }

    public class TonInput
    {
        private KeyboardState _currentKeyboard;
        private KeyboardState _prevKeyboard;
        private GamePadState _currentGamePad;
        private GamePadState _prevGamePad;
        private MouseState _currentMouse;
        private readonly MouseGesture[] _mouseGestures = new MouseGesture[5];
        private bool _mouseInside;
        private int _mouseWheelDelta;

        private float _vibrationTimer = 0f;

        private Dictionary<string, List<Keys>> _keyMap;
        private Dictionary<string, List<Buttons>> _buttonMap;
        
        // ボタン押下時間の計測用
        private Dictionary<string, double> _pressedDuration = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _registeredButtonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool _isInputConsumed = false;

        /// <summary>
        /// コンストラクタ。デフォルトのキーマッピングを設定します。
        /// </summary>
        public TonInput()
        {
            _keyMap = new Dictionary<string, List<Keys>>(StringComparer.OrdinalIgnoreCase);
            _buttonMap = new Dictionary<string, List<Buttons>>(StringComparer.OrdinalIgnoreCase);
            
            // デフォルトマッピング
            // 矢印キー=十字キー, Z=A, X=B, C=X, A=Y
            RegisterButton("Up", Keys.Up, Buttons.DPadUp);
            RegisterButton("Down", Keys.Down, Buttons.DPadDown);
            RegisterButton("Left", Keys.Left, Buttons.DPadLeft);
            RegisterButton("Right", Keys.Right, Buttons.DPadRight);
            
            RegisterButton("A", Keys.Z, Buttons.A);
            RegisterButton("B", Keys.X, Buttons.B);
            RegisterButton("X", Keys.C, Buttons.X);
            RegisterButton("Y", Keys.A, Buttons.Y);

            RegisterButton("R", Keys.W, Buttons.RightShoulder);
            RegisterButton("L", Keys.Q, Buttons.LeftShoulder);

            RegisterButton("Start", Keys.Enter, Buttons.Start);
            RegisterButton("Select", Keys.Space, Buttons.Back);
            RegisterButton("L3", Keys.None, Buttons.LeftStick);
            RegisterButton("R3", Keys.None, Buttons.RightStick);
        }

        /// <summary>
        /// 初期化処理。外部ファイルからキーコンフィグを読み込みます。
        /// </summary>
        public void Initialize()
        {
            // input.configの読み込み
            string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "input.config");
            if (System.IO.File.Exists(path))
            {
                var lines = System.IO.File.ReadAllLines(path);
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                    var parts = line.Split('=');
                    if (parts.Length == 2)
                    {
                        string name = parts[0].Trim();
                        string[] bindings = parts[1].Split(',');
                        foreach (var bind in bindings)
                        {
                            string b = bind.Trim();
                            if (Enum.TryParse<Keys>(b, out Keys k)) RegisterButton(name, k, (Buttons)(-1));
                            else if (Enum.TryParse<Buttons>(b, out Buttons btn)) RegisterButton(name, Keys.None, btn);
                        }
                    }
                }
                Ton.Log.Info($"Loaded Input Config: {path}");
            }
            else
            {
                Ton.Log.Info($"Input Config not found: {path} (Using defaults)");
            }
            
            // 登録されたボタン情報のログ出力
            foreach (var name in _registeredButtonNames)
            {
                string keys = _keyMap.ContainsKey(name) ? string.Join(", ", _keyMap[name]) : "None";
                string buttons = _buttonMap.ContainsKey(name) ? string.Join(", ", _buttonMap[name]) : "None";
                Ton.Log.Info($"[Input] Registered: {name} (Keys: {keys}, Buttons: {buttons})");
            }

            // 初期ゲームパッド状態ログ
            var gp = GamePad.GetState(PlayerIndex.One);
            var cap = GamePad.GetCapabilities(PlayerIndex.One);
            Ton.Log.Info($"Initial GamePad Status: {(gp.IsConnected ? "Connected" : "Disconnected")}");
            if (gp.IsConnected)
            {
                Ton.Log.Info($"GamePad Name: {cap.DisplayName}");
            }
        }

        /// <summary>
        /// 仮想ボタンに入力を割り当てます。
        /// </summary>
        /// <param name="name">仮想ボタン名</param>
        /// <param name="key">キーボードのキー</param>
        /// <param name="btn">ゲームパッドのボタン</param>
        public void RegisterButton(string name, Keys key, Buttons btn)
        {
            if (!_keyMap.ContainsKey(name)) _keyMap[name] = new List<Keys>();
            if (key != Keys.None) _keyMap[name].Add(key);

            if (!_buttonMap.ContainsKey(name)) _buttonMap[name] = new List<Buttons>();
            if ((int)btn != -1) _buttonMap[name].Add(btn);

            // 登録済みボタンリストに追加
            if (!_registeredButtonNames.Contains(name))
            {
                _registeredButtonNames.Add(name);
                _pressedDuration[name] = 0.0;
            }
        }

        /// <summary>
        /// 入力状態の更新を行います。毎フレーム呼び出してください。
        /// </summary>
        /// <param name="gameTime">時間情報</param>
        public void Update(GameTime gameTime) => Update(gameTime, false);

        /// <summary>シーン停止中もメニューの入力とボタンの押下時間を更新します。</summary>
        internal void Update(GameTime gameTime, bool scenePaused)
        {
            Update(scenePaused);
            
            // 押下時間の更新
            double elapsed = gameTime.ElapsedGameTime.TotalSeconds;
            foreach (var name in _registeredButtonNames)
            {
                if (IsPressed(name))
                {
                    _pressedDuration[name] += elapsed;
                }
                else
                {
                    _pressedDuration[name] = 0.0;
                }
            }

            UpdateVibration((float)elapsed);
        }

        /// <summary>
        /// 内部的な状態更新処理です。
        /// </summary>
        public void Update() => Update(false);

        /// <summary>シーンとメニューの切り替えを考慮して入力を取得します。</summary>
        private void Update(bool scenePaused)
        {
            _isInputConsumed = false; // フレーム冒頭でリセット

            _prevKeyboard = _currentKeyboard;
            _currentKeyboard = Keyboard.GetState();

            _prevGamePad = _currentGamePad;
            _currentGamePad = GamePad.GetState(PlayerIndex.One);

            int previousWheel = _currentMouse.ScrollWheelValue;
            _currentMouse = Mouse.GetState();
            _mouseInside = Ton.Game == null ||
                Ton.Game.GetScreenDestinationRect().Contains(_currentMouse.X, _currentMouse.Y);
            bool mouseActive = IsMouseInputActive();
            _mouseWheelDelta = MouseGesture.WheelDelta(_mouseInside, mouseActive,
                _currentMouse.ScrollWheelValue, previousWheel);

            for (int i = 0; i < _mouseGestures.Length; i++)
                _mouseGestures[i].Update(
                    GetMouseButtonState(_currentMouse, (MouseButton)i) == ButtonState.Pressed,
                    _mouseInside, mouseActive, scenePaused);

            
            // 接続状態変化ログ
            if (_prevGamePad.IsConnected && !_currentGamePad.IsConnected)
            {
                Ton.Log.Warning("GamePad Disconnected (PlayerIndex.One)");
            }
            else if (!_prevGamePad.IsConnected && _currentGamePad.IsConnected)
            {
                Ton.Log.Info("GamePad Connected (PlayerIndex.One)");
            }
        }

        /// <summary>
        /// 現在のフレームの入力を消費し、以降の入力判定を全てfalseにします。
        /// </summary>
        public void ConsumeInput()
        {
            _isInputConsumed = true;
        }

        /// <summary>
        /// 指定したボタンが押されているか判定します。
        /// </summary>
        public bool IsPressed(string buttonName)
        {
            if (_isInputConsumed) return false;

            if (_keyMap.ContainsKey(buttonName))
            {
                foreach (var k in _keyMap[buttonName])
                    if (_currentKeyboard.IsKeyDown(k)) return true;
            }
            if (_buttonMap.ContainsKey(buttonName))
            {
                foreach (var b in _buttonMap[buttonName])
                    if (_currentGamePad.IsButtonDown(b)) return true;
            }
            return false;
        }

        /// <summary>
        /// 指定したボタンが今押された瞬間か判定します。
        /// </summary>
        public bool IsJustPressed(string buttonName)
        {
             if (_isInputConsumed) return false;

             if (_keyMap.ContainsKey(buttonName))
            {
                foreach (var k in _keyMap[buttonName])
                    if (_currentKeyboard.IsKeyDown(k) && _prevKeyboard.IsKeyUp(k)) return true;
            }
            if (_buttonMap.ContainsKey(buttonName))
            {
                foreach (var b in _buttonMap[buttonName])
                    if (_currentGamePad.IsButtonDown(b) && _prevGamePad.IsButtonUp(b)) return true;
            }
            return false;
        }

        /// <summary>
        /// 指定したボタンが今離された瞬間か判定します。
        /// </summary>
        public bool IsJustReleased(string buttonName)
        {
             if (_isInputConsumed) return false;

             if (_keyMap.ContainsKey(buttonName))
            {
                foreach (var k in _keyMap[buttonName])
                    if (_currentKeyboard.IsKeyUp(k) && _prevKeyboard.IsKeyDown(k)) return true;
            }
            if (_buttonMap.ContainsKey(buttonName))
            {
                foreach (var b in _buttonMap[buttonName])
                    if (_currentGamePad.IsButtonUp(b) && _prevGamePad.IsButtonDown(b)) return true;
            }
            return false;
        }

        /// <summary>
        /// 指定したボタンが押され続けている時間（秒）を取得します。
        /// 押されていない場合は 0.0 を返します。
        /// </summary>
        public double GetPressedDuration(string buttonName)
        {
            if (_isInputConsumed) return 0.0;
            if (_pressedDuration.ContainsKey(buttonName))
            {
                return _pressedDuration[buttonName];
            }
            return 0.0;
        }

        /// <summary>
        /// 指定したボタンの押下時間を強制的に0にリセットします。
        /// 長押しイベントの完了後などに使用します。
        /// </summary>
        public void ClearPressedDuration(string buttonName)
        {
             if (_pressedDuration.ContainsKey(buttonName))
             {
                 _pressedDuration[buttonName] = 0.0;
             }
        }

        /// <summary>
        /// プレイヤー1の左スティックの傾きを、方向キーと合成せずに取得します。
        /// </summary>
        /// <returns>右が X 正、上が Y 正。各軸は -1 ～ 1。未接続時と入力消費後はゼロです。</returns>
        public Vector2 GetLeftStick()
            => _isInputConsumed || !_currentGamePad.IsConnected
                ? Vector2.Zero
                : _currentGamePad.ThumbSticks.Left;

        /// <summary>
        /// プレイヤー1の右スティックの傾きを、方向キーと合成せずに取得します。
        /// </summary>
        /// <returns>右が X 正、上が Y 正。各軸は -1 ～ 1。未接続時と入力消費後はゼロです。</returns>
        public Vector2 GetRightStick()
            => _isInputConsumed || !_currentGamePad.IsConnected
                ? Vector2.Zero
                : _currentGamePad.ThumbSticks.Right;

        /// <summary>
        /// 矢印キー、十字キー、左スティックを合成した方向ベクトルを取得します。
        /// </summary>
        public Vector2 GetVector() => GetVector(useArrowKeys: true, useDPad: true, useLeftStick: true);

        /// <summary>
        /// キーボードを方向入力に含めるか指定して、方向ベクトルを取得します。
        /// </summary>
        /// <param name="includeKeyboard">true は全入力、false はゲームパッドのみです。</param>
        /// <returns>右が X 正、下が Y 正で、長さは最大 1 です。</returns>
        public Vector2 GetVector(bool includeKeyboard)
            => GetVector(useArrowKeys: includeKeyboard, useDPad: true, useLeftStick: true);

        /// <summary>
        /// 有効にする方向入力を選び、合成した方向ベクトルを取得します。
        /// </summary>
        /// <param name="useArrowKeys">登録済みのキーボード方向キー（既定は矢印キー）を使うか。</param>
        /// <param name="useDPad">登録済みのゲームパッド方向ボタン（既定は十字キー）を使うか。</param>
        /// <param name="useLeftStick">ゲームパッドの左スティックを使うか。</param>
        /// <returns>右が X 正、下が Y 正で、長さは最大 1 です。入力消費後はゼロです。</returns>
        public Vector2 GetVector(bool useArrowKeys = true, bool useDPad = true, bool useLeftStick = true)
        {
            if (_isInputConsumed) return Vector2.Zero;

            var stick = useLeftStick ? GetLeftStick() : Vector2.Zero;
            var vec = new Vector2(stick.X, -stick.Y);
            bool checkPad = useDPad && _currentGamePad.IsConnected;
            if (IsDirectionPressed("Up", useArrowKeys, checkPad)) vec.Y -= 1;
            if (IsDirectionPressed("Down", useArrowKeys, checkPad)) vec.Y += 1;
            if (IsDirectionPressed("Left", useArrowKeys, checkPad)) vec.X -= 1;
            if (IsDirectionPressed("Right", useArrowKeys, checkPad)) vec.X += 1;
            if (vec.LengthSquared() > 1) vec.Normalize();
            return vec;
        }

        /// <summary>
        /// 有効な入力元に割り当てられた方向キーやボタンが押されているか判定します。
        /// </summary>
        /// <param name="direction">登録済みの方向名。</param>
        /// <param name="checkKeys">キーボードを確認するか。</param>
        /// <param name="checkPad">接続済みのゲームパッドを確認するか。</param>
        /// <returns>割り当てられたキーやボタンが一つでも押されていれば true。</returns>
        private bool IsDirectionPressed(string direction, bool checkKeys, bool checkPad)
        {
            if (checkKeys && _keyMap.TryGetValue(direction, out var keys))
            {
                foreach (var key in keys)
                    if (_currentKeyboard.IsKeyDown(key)) return true;
            }
            if (checkPad && _buttonMap.TryGetValue(direction, out var buttons))
            {
                foreach (var button in buttons)
                    if (_currentGamePad.IsButtonDown(button)) return true;
            }
            return false;
        }

        /// <summary>
        /// 仮想解像度上でのマウス位置を取得します。
        /// </summary>
        public Vector2 GetMousePosition()
        {
            var position = new Vector2(_currentMouse.X, _currentMouse.Y);
            return Ton.Game == null ? position : Ton.Game.ConvertWindowToVirtual(position);
        }

        /// <summary>
        /// マウスホイールの前フレームからの差分を取得します。
        /// </summary>
        /// <returns>ホイール差分。上方向なら正、下方向なら負。</returns>
        public int GetMouseWheelDelta()
        {
            return _isInputConsumed ? 0 : _mouseWheelDelta;
        }

        /// <summary>
        /// ゲームパッドを振動させます。
        /// </summary>
        /// <param name="seconds">振動時間(秒)</param>
        /// <param name="motorLeft">左モーター強度(0.0-1.0)</param>
        /// <param name="motorRight">右モーター強度(0.0-1.0)</param>
        public void Vibrate(float seconds, float motor)
        {
            Vibrate(seconds, motor, motor);
        }
        public void Vibrate(float seconds, float motorLeft, float motorRight)
        {
            GamePad.SetVibration(PlayerIndex.One, motorLeft, motorRight);
            _vibrationTimer = seconds;
        }
        
        /// <summary>
        /// 振動の更新処理を行います。タイマーを減算し、0になったら停止します。
        /// </summary>
        /// <param name="elapsed">経過時間(秒)</param>
        private void UpdateVibration(float elapsed)
        {
            if (_vibrationTimer > 0)
            {
                _vibrationTimer -= elapsed;
                if (_vibrationTimer <= 0)
                {
                    // 振動停止
                    GamePad.SetVibration(PlayerIndex.One, 0, 0);
                }
            }
        }

        /// <summary>
        /// マウスステートから指定されたボタンの状態を取得するヘルパーメソッドです。
        /// </summary>
        /// <param name="state">マウスステート</param>
        /// <param name="button">対象のボタン</param>
        /// <returns>ボタンの状態(Pressed/Released)</returns>
        private ButtonState GetMouseButtonState(MouseState state, MouseButton button)
        {
            switch (button)
            {
                case MouseButton.Left: return state.LeftButton;
                case MouseButton.Right: return state.RightButton;
                case MouseButton.Middle: return state.MiddleButton;
                case MouseButton.XButton1: return state.XButton1;
                case MouseButton.XButton2: return state.XButton2;
                default: return ButtonState.Released;
            }
        }

        /// <summary>
        /// 指定したマウスボタンが押されているか判定します。
        /// </summary>
        public bool IsMousePressed(MouseButton button)
        {
            return !_isInputConsumed && GetMouseGesture(button).Held;
        }

        /// <summary>
        /// 指定したマウスボタンが今押された瞬間か判定します。
        /// </summary>
        public bool IsMouseJustPressed(MouseButton button)
        {
            return !_isInputConsumed && GetMouseGesture(button).JustPressed;
        }

        /// <summary>
        /// 指定したマウスボタンが今離された瞬間か判定します。
        /// </summary>
        public bool IsMouseJustReleased(MouseButton button)
        {
            return !_isInputConsumed && GetMouseGesture(button).JustReleased;
        }

        /// <summary>Reports an accepted press released inside the game area. Use for click completion.</summary>
        public bool IsMouseJustReleasedInside(MouseButton button)
            => !_isInputConsumed && GetMouseGesture(button).JustReleasedInside;

        /// <summary>Reports focus loss interrupting an accepted press. End any drag without committing it.</summary>
        public bool IsMouseJustCanceled(MouseButton button)
            => GetMouseGesture(button).JustCanceled;

        /// <summary>Checks whether the sampled pointer is inside the game area, excluding letterboxing.</summary>
        public bool IsMouseInsideScreen() => _mouseInside;

        private MouseGesture GetMouseGesture(MouseButton button)
            => (uint)button < (uint)_mouseGestures.Length ? _mouseGestures[(int)button] : default;

        /// <summary>
        /// マウス操作を受け付けられるウィンドウ状態かを判定します。
        /// </summary>
        private static bool IsMouseInputActive()
        {
            return Ton.Game == null ||
                Ton.Game.GetWindowActivityState() == TonWindowActivityState.Active;
        }
    }
}
