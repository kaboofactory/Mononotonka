using System;
using System.IO;
using Mononotonka;

internal static class Program
{
    /// <summary>言語正規化・フォントID解決・言語切替APIのスモークテストを実行します。</summary>
    private static int Main()
    {
        try
        {
            TestNormalizeLanguage();
            TestGetDefaultFontIdForLanguage();
            TestSetAndGetLanguage();
            TestGeneratedSpriteFontsExist();
            Console.WriteLine("All Language.Smoke tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Language.Smoke FAILED: {ex.Message}");
            return 1;
        }
    }

    private static void TestNormalizeLanguage()
    {
        AssertEqual("ja", Ton.NormalizeLanguage("ja"), "ja");
        AssertEqual("ja", Ton.NormalizeLanguage("ja-JP"), "ja-JP");
        AssertEqual("ja", Ton.NormalizeLanguage("ja_jp"), "ja_jp");
        AssertEqual("ja", Ton.NormalizeLanguage("jp"), "jp");

        AssertEqual("zh-hant", Ton.NormalizeLanguage("zh-Hant"), "zh-Hant");
        AssertEqual("zh-hant", Ton.NormalizeLanguage("zh-TW"), "zh-TW");
        AssertEqual("zh-hant", Ton.NormalizeLanguage("zh_hk"), "zh_hk");
        AssertEqual("zh-hant", Ton.NormalizeLanguage("zh-MO"), "zh-MO");
        AssertEqual("zh-hant", Ton.NormalizeLanguage("tc"), "tc");

        AssertEqual("zh-hans", Ton.NormalizeLanguage("zh-Hans"), "zh-Hans");
        AssertEqual("zh-hans", Ton.NormalizeLanguage("zh-CN"), "zh-CN");
        AssertEqual("zh-hans", Ton.NormalizeLanguage("zh-SG"), "zh-SG");
        AssertEqual("zh-hans", Ton.NormalizeLanguage("sc"), "sc");

        AssertEqual("en", Ton.NormalizeLanguage("en"), "en");
        AssertEqual("en-us", Ton.NormalizeLanguage("en-US"), "en-US");
        AssertEqual("en-us", Ton.NormalizeLanguage("en_US"), "en_US");
        AssertEqual("fr", Ton.NormalizeLanguage("FR"), "FR");
        AssertEqual("default", Ton.NormalizeLanguage("default"), "default");
        AssertEqual("default", Ton.NormalizeLanguage(""), "empty");
        AssertEqual("default", Ton.NormalizeLanguage(null), "null");
    }

    private static void TestGetDefaultFontIdForLanguage()
    {
        AssertEqual("default", Ton.GetDefaultFontIdForLanguage("ja"), "font ja");
        AssertEqual("default", Ton.GetDefaultFontIdForLanguage("en-US"), "font en-US");
        AssertEqual("default", Ton.GetDefaultFontIdForLanguage("default"), "font default");
        AssertEqual("default_tc", Ton.GetDefaultFontIdForLanguage("zh-TW"), "font zh-TW");
        AssertEqual("default_tc", Ton.GetDefaultFontIdForLanguage("tc"), "font tc");
        AssertEqual("default_sc", Ton.GetDefaultFontIdForLanguage("zh-CN"), "font zh-CN");
        AssertEqual("default_sc", Ton.GetDefaultFontIdForLanguage("sc"), "font sc");
    }

    private static void TestSetAndGetLanguage()
    {
        Ton.SetLanguage("zh-TW");
        AssertEqual("zh-hant", Ton.GetLanguage(), "SetLanguage zh-TW");
        AssertEqual("default_tc", Ton.Gra.GetDefaultFontId(), "GetDefaultFontId zh-TW");

        Ton.SetLanguage("sc");
        AssertEqual("zh-hans", Ton.GetLanguage(), "SetLanguage sc");
        AssertEqual("default_sc", Ton.Gra.GetDefaultFontId(), "GetDefaultFontId sc");

        Ton.SetLanguage("en-US");
        AssertEqual("en-us", Ton.GetLanguage(), "SetLanguage en-US");
        AssertEqual("default", Ton.Gra.GetDefaultFontId(), "GetDefaultFontId en-US");
        AssertEqual("default", Ton.GetDefaultFontIdForLanguage(Ton.GetLanguage()), "font for en-US");

        Ton.SetLanguage("ja");
        AssertEqual("ja", Ton.GetLanguage(), "SetLanguage ja");
        AssertEqual("default", Ton.Gra.GetDefaultFontId(), "GetDefaultFontId ja");
    }

    private static void TestGeneratedSpriteFontsExist()
    {
        string contentDir = Path.Combine(AppContext.BaseDirectory, "Content", "font");
        foreach (string name in new[] { "default.xnb", "default_tc.xnb", "default_sc.xnb" })
        {
            string fullPath = Path.Combine(contentDir, name);
            if (!File.Exists(fullPath))
                throw new InvalidOperationException($"Expected built font asset not found: {fullPath}");
        }
    }

    private static void AssertEqual(string expected, string actual, string label)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException($"{label}: expected '{expected}', got '{actual}'");
    }
}
