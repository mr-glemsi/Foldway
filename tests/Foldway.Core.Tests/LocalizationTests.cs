using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foldway.Core.Localization;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed partial class LocalizationTests
{
    private static readonly string[] ExpectedLanguages = ["en", "tr", "ru", "zh", "es", "fr", "pt", "de"];

    [Fact]
    public void All_Eight_Locales_Have_Identical_Keys_And_Valid_Placeholders()
    {
        var localesDir = Path.Combine(AppContext.BaseDirectory, "locales");
        var enJson = File.ReadAllText(Path.Combine(localesDir, "en.json"));
        var en = JsonSerializer.Deserialize(enJson, CoreJsonContext.Default.DictionaryStringString)!;
        var expectedKeys = en.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();

        foreach (var lang in ExpectedLanguages)
        {
            var path = Path.Combine(localesDir, $"{lang}.json");
            Assert.True(File.Exists(path), $"Missing locale file: {path}");

            var json = File.ReadAllText(path);
            var dict = JsonSerializer.Deserialize(json, CoreJsonContext.Default.DictionaryStringString);
            Assert.NotNull(dict);

            Assert.Equal(expectedKeys, dict.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray());

            foreach (var key in expectedKeys)
            {
                Assert.False(string.IsNullOrWhiteSpace(dict[key]), $"Empty translation in {lang}.json for '{key}'");
                var expectedPlaceholders = ExtractPlaceholders(en[key]);
                var actualPlaceholders = ExtractPlaceholders(dict[key]);
                Assert.Equal(expectedPlaceholders, actualPlaceholders);
            }
        }
    }

    [Theory]
    [InlineData("tr-TR", "tr")]
    [InlineData("ru-RU", "ru")]
    [InlineData("zh-CN", "zh")]
    [InlineData("es-MX", "es")]
    [InlineData("fr-FR", "fr")]
    [InlineData("pt-BR", "pt")]
    [InlineData("de-DE", "de")]
    [InlineData("en-US", "en")]
    [InlineData("ja-JP", "en")]
    public void Auto_Language_Detects_System_Culture_And_Falls_Back_To_English(string cultureName, string expectedEffective)
    {
        var localesDir = Path.Combine(AppContext.BaseDirectory, "locales");
        var service = new LocalizationService(localesDir);

        service.SetLanguage("auto", CultureInfo.GetCultureInfo(cultureName));
        Assert.Equal(expectedEffective, service.EffectiveLanguage);
    }

    [Fact]
    public void Missing_Key_And_Unknown_Language_Fall_Back_To_English()
    {
        var tempLocales = Path.Combine(Path.GetTempPath(), $"foldway-i18n-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLocales);

        try
        {
            var realLocalesDir = Path.Combine(AppContext.BaseDirectory, "locales");
            File.Copy(Path.Combine(realLocalesDir, "en.json"), Path.Combine(tempLocales, "en.json"));
            File.WriteAllText(Path.Combine(tempLocales, "zz.json"), """{"nav.convert":"Z-Convert"}""");

            var service = new LocalizationService(tempLocales);
            service.SetLanguage("zz");

            Assert.Equal("zz", service.EffectiveLanguage);
            Assert.Equal("Z-Convert", service["nav.convert"]);
            Assert.Equal("Engines", service["nav.engines"]);
            Assert.Equal("nonexistent.key", service["nonexistent.key"]);

            service.SetLanguage("xx-nonexistent");
            Assert.Equal("en", service.EffectiveLanguage);
            Assert.Equal("Convert", service["nav.convert"]);
        }
        finally
        {
            if (Directory.Exists(tempLocales))
                Directory.Delete(tempLocales, recursive: true);
        }
    }

    private static string[] ExtractPlaceholders(string template)
        => PlaceholderRegex().Matches(template).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [GeneratedRegex(@"\{[0-9]+(?::[^}]+)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();
}
