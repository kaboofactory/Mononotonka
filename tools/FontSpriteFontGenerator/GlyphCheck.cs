using System.Buffers.Binary;

/// <summary>描画やフォント登録をせず、指定書体の Unicode 対応をビルド時に調べます。</summary>
internal static class GlyphCheck
{
    /// <summary>欠けた文字と検査不能を区別します。文字範囲そのものは削りません。</summary>
    public static void Warn(string output, string name, string? style, SortedSet<char> characters)
    {
        try
        {
            var path = Resolve(Path.GetDirectoryName(output)!, name.Trim(), style);
            using var stream = File.OpenRead(path);
            var supported = ReadCoverage(stream);
            var missing = characters.Where(c => !supported[c]).ToArray();
            if (missing.Length == 0)
                return;

            const int limit = 24;
            var sample = string.Join(" ", missing.Take(limit).Select(c => $"{c}(U+{(int)c:X4})"));
            Console.WriteLine($"warning TONFONT002: {path}: {missing.Length} missing glyph(s): {sample}{(missing.Length > limit ? " ..." : "")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or OverflowException or NotSupportedException or System.Security.SecurityException)
        {
            Console.WriteLine($"warning TONFONT003: Cannot check glyphs for '{name}': {ex.Message}");
        }
    }

    /// <summary>出力 XML 基準のファイル、または Windows の単独書体名を解決します。</summary>
    private static string Resolve(string directory, string name, string? style)
    {
        var local = Path.GetFullPath(name, directory);
        if (File.Exists(local))
            return local;
        if (OperatingSystem.IsWindows() && Path.GetFileName(name) == name)
        {
            var installed = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var file = Path.Combine(installed, name);
            if (File.Exists(file))
                return file;
            var face = name;
            if (style?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true)
                face += " Bold";
            if (style?.Contains("Italic", StringComparison.OrdinalIgnoreCase) == true)
                face += " Italic";
            foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            {
                var key = hive + @"\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
                if (Microsoft.Win32.Registry.GetValue(key, face + " (TrueType)", null) is string value)
                    return Path.Combine(installed, value);
            }
        }
        throw new InvalidDataException("Specify a .ttf or .otf file relative to the spritefont.");
    }

    /// <summary>フォント全体ではなく cmap だけを読み、Unicode の形式 12、次に形式 4 を優先します。</summary>
    private static bool[] ReadCoverage(Stream stream)
    {
        Span<byte> record = stackalloc byte[16];
        stream.ReadExactly(record[..12]);
        var count = U16(record, 4);
        for (var i = 0; i < count; i++)
        {
            stream.ReadExactly(record);
            if (!record[..4].SequenceEqual("cmap"u8))
                continue;
            stream.Position = U32(record, 8);
            var length = U32(record, 12);
            const int maxLength = 16 * 1024 * 1024;
            if (length > maxLength || length > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid cmap length.");
            var data = new byte[length];
            stream.ReadExactly(data);
            var bmp = -1;
            var entries = U16(data, 2);
            for (var j = 0; j < entries; j++)
            {
                var p = 4 + 8 * j;
                var platform = U16(data, p);
                if (platform != 0 && !(platform == 3 && U16(data, p + 2) is 1 or 10))
                    continue;
                var offset = U32(data, p + 4);
                switch (U16(data, offset))
                {
                    case 12: return Decode(data.AsSpan(offset), true);
                    case 4: bmp = offset; break;
                }
            }
            if (bmp >= 0)
                return Decode(data.AsSpan(bmp), false);
            break;
        }
        throw new InvalidDataException("Expected a single font with Unicode cmap format 4 or 12.");
    }

    /// <summary>BMP 内でグリフ番号 0（未定義）を除いた対応表を作ります。</summary>
    private static bool[] Decode(ReadOnlySpan<byte> table, bool full)
    {
        var result = new bool[char.MaxValue + 1];
        table = table[..(full ? U32(table, 4) : U16(table, 2))];
        var segments = full ? U32(table, 12) : U16(table, 6) / 2;
        var last = -1;
        for (var i = 0; i < segments; i++)
        {
            var p = full ? 16 + 12 * i : 14 + 2 * i;
            var start = full ? U32(table, p) : U16(table, p + 2 + 2 * segments);
            var end = full ? U32(table, p + 4) : U16(table, p);
            if (start > char.MaxValue)
                break;
            if (start <= last || start > end)
                throw new InvalidDataException("Invalid cmap segment.");
            last = end;
            var delta = full ? U32(table, p + 8) - start : U16(table, p + 2 + 4 * segments);
            var pos = p + 2 + 6 * segments;
            var range = full ? 0 : U16(table, pos);
            for (var c = start; c <= Math.Min(end, char.MaxValue); c++)
            {
                // 形式 4 の配列参照は、オフセットを格納した位置が基準です。
                var glyph = range == 0 ? c : U16(table, pos + range + 2 * (c - start));
                result[c] = (range == 0 || glyph != 0) && ((glyph + delta) & 0xffff) != 0;
            }
        }
        return result;
    }

    /// <summary>OpenType の 16 ビット値を読みます。</summary>
    private static int U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    /// <summary>OpenType の 32 ビット値を配列添字の範囲内で読みます。</summary>
    private static int U32(ReadOnlySpan<byte> data, int offset) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[offset..]));
}
