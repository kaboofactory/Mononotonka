using System.Text.Json;
using System.Xml.Linq;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);

if (args.Length is < 2 or > 5)
{
    Console.Error.WriteLine("Usage: FontSpriteFontGenerator <localization-folder> <spritefont> [font-name] [base-character-json] [spritefont-template]");
    return 1;
}

try
{
    // 同じ出力先を使うビルドだけを直列化し、比較中の上書きも防ぎます。
    var output = Path.GetFullPath(args[1]);
    var key = OperatingSystem.IsWindows() ? output.ToUpperInvariant() : output;
    var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
    using var mutex = new Mutex(false, "TonFont_" + Convert.ToHexString(hash));
    try
    {
        if (!mutex.WaitOne(TimeSpan.FromMinutes(1)))
            throw new IOException($"Timed out waiting for spritefont: {output}");
    }
    catch (AbandonedMutexException)
    {
        // 前回の異常終了後もロックは取得済みなので、改めて出力を比較します。
    }
    try
    {
        Generate(args[0], output, args.Length >= 3 ? args[2] : "", args.Length >= 4 ? args[3] : "", args.Length == 5 ? args[4] : "");
    }
    finally
    {
        mutex.ReleaseMutex();
    }
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
    JsonException or System.Xml.XmlException or InvalidDataException)
{
    Console.Error.WriteLine($"error TONFONT001: {ex.Message}");
    return 1;
}

/// <summary>基本文字と翻訳から文字範囲を作り、テンプレートの設定と合わせて保存します。</summary>
static void Generate(string localizationDirectory, string spriteFontPath, string fontName, string baseCharacterPath, string templatePath)
{
    var files = Directory.Exists(localizationDirectory)
        ? Directory.GetFiles(localizationDirectory, "*.json", SearchOption.AllDirectories)
        : [];
    // 基本文字セットは翻訳ファイルと分けて、未翻訳のプロジェクトでも読み込みます。
    if (baseCharacterPath.Length != 0 && File.Exists(baseCharacterPath))
        files = [.. files, baseCharacterPath];
    if (files.Length == 0)
        return;

    var characters = new SortedSet<char>();
    foreach (var file in files.Order(StringComparer.Ordinal))
    {
        try
        {
            // UTF-8 BOM のある翻訳ファイルにも対応します。
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            Collect(json.RootElement, characters);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"{file}: {ex.Message}", ex);
        }
    }

    var sourcePath = templatePath.Length == 0 ? spriteFontPath : templatePath;
    var document = XDocument.Load(sourcePath);
    var asset = document.Root?.Element("Asset") ??
        throw new InvalidDataException($"{sourcePath}: missing Asset element.");
    var regions = asset.Element("CharacterRegions") ??
        throw new InvalidDataException($"{sourcePath}: missing CharacterRegions element.");
    var fallback = (string?)asset.Element("DefaultCharacter");
    if (fallback?.Length == 1)
        characters.Add(fallback[0]);
    if (characters.Count == 0)
        throw new InvalidDataException("No renderable glyphs in the font input JSON files.");

    var replacement = new XElement("CharacterRegions");
    var start = -1;
    var end = -1;
    foreach (var character in characters)
    {
        if (start >= 0 && character == end + 1)
        {
            end = character;
        }
        else
        {
            if (start >= 0)
                replacement.Add(Region(start, end));
            start = end = character;
        }
    }
    replacement.Add(Region(start, end));
    var font = asset.Element("FontName") ??
        throw new InvalidDataException($"{sourcePath}: missing FontName element.");
    var replaceFont = fontName.Length != 0 && font.Value != fontName;
    GlyphCheck.Warn(spriteFontPath, replaceFont ? fontName : font.Value, (string?)asset.Element("Style"), characters);
    // テンプレート指定時は、文字範囲が同じでも書体設定が変わっていないか出力全体を比較します。
    if (templatePath.Length == 0 && !replaceFont && XNode.DeepEquals(regions, replacement))
        return;

    regions.ReplaceWith(replacement);
    if (replaceFont)
        font.Value = fontName;
    // 空白だけの XML 要素は読み込み時に無視される可能性があるため、文字参照にします。
    var serialized = document.ToString();
    serialized = serialized.Replace("<Start> </Start>", "<Start>&#32;</Start>", StringComparison.Ordinal)
        .Replace("<End> </End>", "<End>&#32;</End>", StringComparison.Ordinal);
    if (File.Exists(spriteFontPath) && File.ReadAllText(spriteFontPath) == serialized)
        return;

    var temporaryPath = spriteFontPath + $".tonfont.{Guid.NewGuid():N}.tmp";
    try
    {
        File.WriteAllText(temporaryPath, serialized);
        File.Move(temporaryPath, spriteFontPath, overwrite: true);
    }
    finally
    {
        File.Delete(temporaryPath);
    }
    Console.WriteLine($"Generated {spriteFontPath}: {characters.Count} glyphs from {files.Length} font input JSON files.");
}

/// <summary>指定の連続文字範囲を MonoGame の XML 要素にします。</summary>
static XElement Region(int start, int end) =>
    new("CharacterRegion", new XElement("Start", (char)start + ""),
        new XElement("End", (char)end + ""));

/// <summary>オブジェクトのキーを除外し、入れ子の文字列値だけを収集します。</summary>
static void Collect(JsonElement element, SortedSet<char> characters)
{
    switch (element.ValueKind)
    {
        case JsonValueKind.Object:
            foreach (var property in element.EnumerateObject())
                Collect(property.Value, characters);
            break;
        case JsonValueKind.Array:
            foreach (var item in element.EnumerateArray())
                Collect(item, characters);
            break;
        case JsonValueKind.String:
            foreach (var character in element.GetString()!)
            {
                if (char.IsSurrogate(character))
                    throw new InvalidDataException("A translation includes a non-BMP Unicode character, which SpriteFont cannot represent.");
                if (!char.IsControl(character) && System.Xml.XmlConvert.IsXmlChar(character))
                    characters.Add(character);
            }
            break;
    }
}
