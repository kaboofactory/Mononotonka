using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>画像に描かれた等幅の数字・記号・文字を扱います。</summary>
    public static class TonGraphicsGlyphExtensions
    {
        private sealed record GlyphAtlas(string ImageName, Dictionary<Rune, Rectangle> Cells,
            int Width, int Height);
        private static readonly ConditionalWeakTable<TonGraphics, Dictionary<string, GlyphAtlas>> Atlases = new();

        /// <summary>
        /// 画像のセルを左上から行優先で登録します。同じ名前の登録は置き換えます。
        /// 画像名は通常の画像描画と同様にあらかじめ登録してください。
        /// </summary>
        public static void RegisterGlyphs(this TonGraphics graphics, string name, string imageName,
            int width, int height, string characters = "0123456789",
            int columns = 0, int sourceX = 0, int sourceY = 0, int sourceGapX = 0, int sourceGapY = 0)
        {
            ArgumentNullException.ThrowIfNull(graphics);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(imageName);
            ArgumentException.ThrowIfNullOrEmpty(characters);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
            ArgumentOutOfRangeException.ThrowIfNegative(columns);
            ArgumentOutOfRangeException.ThrowIfNegative(sourceX);
            ArgumentOutOfRangeException.ThrowIfNegative(sourceY);
            ArgumentOutOfRangeException.ThrowIfNegative(sourceGapX);
            ArgumentOutOfRangeException.ThrowIfNegative(sourceGapY);

            var cells = new Dictionary<Rune, Rectangle>();
            foreach (var character in characters.EnumerateRunes())
            {
                int i = cells.Count;
                int col = columns == 0 ? i : i % columns;
                int row = columns == 0 ? 0 : i / columns;
                int x = checked(sourceX + col * width + col * sourceGapX);
                int y = checked(sourceY + row * height + row * sourceGapY);
                if (!cells.TryAdd(character, new Rectangle(x, y, width, height)))
                    throw new ArgumentException($"文字「{character}」が重複しています。", nameof(characters));
            }

            Atlases.GetOrCreateValue(graphics)[name] = new GlyphAtlas(imageName, cells, width, height);
        }

        /// <summary>登録を解除します。画像自体の登録・読み込み状態は変えません。</summary>
        public static bool UnregisterGlyphs(this TonGraphics graphics, string name)
        {
            ArgumentNullException.ThrowIfNull(graphics);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return Atlases.TryGetValue(graphics, out var atlases) && atlases.Remove(name);
        }

        /// <summary>
        /// 登録した文字列の描画サイズを返します。字間は文字の間だけに加えます。
        /// 未登録の文字が含まれる場合は例外を送出します。
        /// </summary>
        public static Point MeasureGlyphText(this TonGraphics graphics, string name, string value, int spacing = 0)
        {
            return ValidateText(GetAtlas(graphics, name), value, spacing);
        }

        /// <summary>
        /// 登録した文字列を一行で描画します。未登録の文字がある場合、描画せず例外を送出します。
        /// </summary>
        public static void DrawGlyphText(this TonGraphics graphics, string name, string value,
            int x, int y, int spacing = 0, TonDrawParam param = null)
        {
            var atlas = GetAtlas(graphics, name);
            var size = ValidateText(atlas, value, spacing);
            _ = checked(x + size.X);
            bool first = true;
            foreach (var character in value.EnumerateRunes())
            {
                if (!first) x = checked(x + atlas.Width + spacing);
                first = false;
                var cell = atlas.Cells[character];
                graphics.Draw(atlas.ImageName, x, y, cell.X, cell.Y, cell.Width, cell.Height, param);
            }
        }

        /// <summary>
        /// 整数を描画します。負数はマイナス付き、group で3桁区切り、
        /// showPlus で正数にプラスを付けます。使用する記号はあらかじめ登録してください。
        /// </summary>
        public static void DrawNumber(this TonGraphics graphics, string name, long value,
            int x, int y, bool group = false, bool showPlus = false, int spacing = 0, TonDrawParam param = null)
        {
            string glyphs = value.ToString(group ? "N0" : "D", CultureInfo.InvariantCulture);
            if (showPlus && value > 0) glyphs = "+" + glyphs;
            graphics.DrawGlyphText(name, glyphs, x, y, spacing, param);
        }

        /// <summary>描画インスタンスから名前に対応するグリフ登録を取得します。</summary>
        private static GlyphAtlas GetAtlas(TonGraphics graphics, string name)
        {
            ArgumentNullException.ThrowIfNull(graphics);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (Atlases.TryGetValue(graphics, out var atlases) && atlases.TryGetValue(name, out var atlas))
                return atlas;
            throw new ArgumentException($"グリフ「{name}」は登録されていません。", nameof(name));
        }

        /// <summary>文字列全体が登録済みかを調べ、字間を含む描画サイズを計算します。</summary>
        private static Point ValidateText(GlyphAtlas atlas, string value, int spacing)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (spacing <= -atlas.Width)
                throw new ArgumentOutOfRangeException(nameof(spacing), "一文字分の送り幅は正数である必要があります。");

            int count = 0;
            foreach (var character in value.EnumerateRunes())
            {
                if (!atlas.Cells.ContainsKey(character))
                    throw new ArgumentException($"文字「{character}」は登録されていません。", nameof(value));
                ++count;
            }

            if (count == 0) return Point.Zero;
            int width = checked((int)(atlas.Width + (long)(count - 1) * (atlas.Width + (long)spacing)));
            return new Point(width, atlas.Height);
        }
    }
}

