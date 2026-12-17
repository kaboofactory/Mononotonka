using System;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>実行するサンプルを一覧から選択します。</summary>
    internal sealed class SampleSelectScene : IScene
    {
        private const int Columns = 2;
        private const int Left = 64, Top = 120, Width = 560, Height = 48, Gap = 16, RowStep = 52;
        private static readonly (string Title, Type Type, Func<IScene> Create)[] Samples =
        {
            ("フォント・入力・描画", typeof(SampleScene01), () => new SampleScene01()),
            ("レンダーターゲット", typeof(SampleScene02), () => new SampleScene02()),
            ("BGM・効果音", typeof(SampleScene03), () => new SampleScene03()),
            ("9パッチ・キャラクター移動", typeof(SampleScene04), () => new SampleScene04()),
            ("メッセージ", typeof(SampleScene05), () => new SampleScene05()),
            ("メニュー・サブメニュー", typeof(SampleScene06), () => new SampleScene06()),
            ("パーティクル", typeof(SampleScene07), () => new SampleScene07()),
            ("環境設定", typeof(SampleScene08), () => new SampleScene08()),
            ("セーブ・ロード", typeof(SampleScene09), () => new SampleScene09()),
            ("画面フィルター", typeof(SampleScene10), () => new SampleScene10()),
            ("振動・画面揺れ", typeof(SampleScene11), () => new SampleScene11()),
            ("画像リソース管理", typeof(SampleScene12), () => new SampleScene12()),
            ("音声リソース管理", typeof(SampleScene13), () => new SampleScene13()),
            ("図形描画", typeof(SampleScene14), () => new SampleScene14()),
            ("リボン・稲妻", typeof(SampleScene15), () => new SampleScene15()),
            ("魔法エフェクト", typeof(SampleScene16), () => new SampleScene16()),
            ("座標逆変換・お絵描き", typeof(SampleScene17), () => new SampleScene17()),
            ("立体テストコース", typeof(SampleScene18), () => new SampleScene18()),
            ("浮島ジャンプ", typeof(SampleScene19), () => new SampleScene19()),
        };

        private int _selected;
        private int _pressed = -1;

        /// <summary>指定された番号を初期選択にします。</summary>
        internal SampleSelectScene(int selectedNumber = 1)
        {
            _selected = Math.Clamp(selectedNumber - 1, 0, Samples.Length - 1);
        }

        /// <summary>サンプルの一覧番号を返します。対象外のシーンでは 0 を返します。</summary>
        internal static int GetSampleNumber(IScene scene)
        {
            if (scene == null) return 0;
            var type = scene.GetType();
            return Array.FindIndex(Samples, sample => sample.Type == type) + 1;
        }

        /// <summary>選択画面を開いた時点のクリック追跡を初期化します。</summary>
        public void Initialize() => _pressed = -1;

        /// <summary>キーボード・ゲームパッド・マウスから選択操作を受け付けます。</summary>
        public void Update(GameTime gameTime)
        {
            if (Ton.Input.IsJustPressed("Left") && _selected % Columns != 0) _selected--;
            else if (Ton.Input.IsJustPressed("Right") && _selected % Columns == 0 && _selected + 1 < Samples.Length) _selected++;
            else if (Ton.Input.IsJustPressed("Up") && _selected >= Columns) _selected -= Columns;
            else if (Ton.Input.IsJustPressed("Down") && _selected / Columns < (Samples.Length - 1) / Columns)
                _selected = Math.Min(_selected + Columns, Samples.Length - 1);

            if (Ton.Input.IsJustPressed("A") || Ton.Input.IsJustPressed("Start"))
            {
                Open(_selected);
                return;
            }

            int hover = GetHoveredItem();
            if (Ton.Input.IsMouseJustPressed(MouseButton.Left))
            {
                _pressed = hover;
                if (hover >= 0) _selected = hover;
            }

            if (Ton.Input.IsMouseJustReleased(MouseButton.Left))
            {
                if (hover >= 0 && hover == _pressed && Ton.Input.IsMouseJustReleasedInside(MouseButton.Left))
                    Open(hover);
                _pressed = -1;
            }
            else if (Ton.Input.IsMouseJustCanceled(MouseButton.Left))
            {
                _pressed = -1;
            }
        }

        /// <summary>一覧と操作案内を描画します。</summary>
        public void Draw()
        {
            Ton.Gra.FillRect(0, 0, Ton.Game.VirtualWidth, Ton.Game.VirtualHeight, new Color(18, 26, 40));
            Ton.Gra.DrawText("Mononotonka サンプル選択", Left, 24, Color.White, 1.05f);
            Ton.Gra.DrawText("試したい機能を選んでください。", Left, 72, Color.LightGray, 0.62f);

            int hover = GetHoveredItem();
            for (int i = 0; i < Samples.Length; i++)
            {
                Rectangle box = GetBox(i);
                bool selected = i == _selected;
                Color border = selected ? Color.Gold : i == hover ? Color.SkyBlue : new Color(72, 92, 116);
                Ton.Gra.FillRect(box.X, box.Y, box.Width, box.Height,
                    selected ? new Color(59, 52, 37) : new Color(31, 46, 63));
                Ton.Gra.DrawRect(box.X, box.Y, box.Width, box.Height, border, selected ? 3 : 1);
                Ton.Gra.DrawText($"{i + 1:00}", box.X + 16, box.Y + 10, border, 0.68f);
                Ton.Gra.DrawText(Samples[i].Title, box.X + 68, box.Y + 9, Color.White, 0.75f);
            }

            Ton.Gra.DrawText("矢印・十字キーで選択   Enter・Z／A・左クリックで開く   Escで終了", Left, 648, Color.White, 0.54f);
            Ton.Gra.DrawText("サンプルから戻る：Backspace／ゲームパッドのBack", Left, 676, Color.LightGray, 0.54f);
        }

        /// <summary>次回の表示に備えてクリック追跡を解除します。</summary>
        public void Terminate() => _pressed = -1;

        /// <summary>指定された項目の表示とクリック判定に共通の領域を返します。</summary>
        private static Rectangle GetBox(int index) =>
            new(Left + index % Columns * (Width + Gap), Top + index / Columns * RowStep, Width, Height);

        /// <summary>マウスが指す項目を返します。一覧の外側なら -1 を返します。</summary>
        private static int GetHoveredItem()
        {
            if (!Ton.Input.IsMouseInsideScreen()) return -1;
            Vector2 pos = Ton.Input.GetMousePosition();
            for (int i = 0; i < Samples.Length; i++)
                if (GetBox(i).Contains((int)pos.X, (int)pos.Y)) return i;
            return -1;
        }

        /// <summary>選択されたサンプルのシーンを開きます。</summary>
        private static void Open(int index) => Ton.Scene.Change(Samples[index].Create());
    }
}
