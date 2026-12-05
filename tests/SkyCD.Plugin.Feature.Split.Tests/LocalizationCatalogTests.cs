using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SkyCD.Plugin.Feature.Split.Localization;
using Xunit;
using YamlDotNet.Serialization;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void SupportedCulturesAreEnglishAndLithuanian()
    {
        Assert.Equivalent(new[] { "en", "lt" }, new SplitPlugin().GetSupportedCultures());
    }

    [Fact]
    public void CatalogServesOnlyTheRequestedLanguage()
    {
        var plugin = new SplitPlugin();

        Assert.Contains("Split limits", plugin.GetCatalog("en"));
        Assert.DoesNotContain("Skaidymo ribos", plugin.GetCatalog("en"));
        Assert.Contains("Skaidymo ribos", plugin.GetCatalog("lt"));
    }

    [Fact]
    public void UnknownCultureReturnsNullSoTheHostFallsBackToEnglish()
    {
        Assert.Null(new SplitPlugin().GetCatalog("fr"));
    }

    [Fact]
    public void BlankCultureIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SplitPlugin().GetCatalog(" "));
    }

    [Fact]
    public void TranslationsMatchTheEmbeddedCatalogs()
    {
        var plugin = new SplitPlugin();
        var translations = plugin.GetTranslations();

        Assert.Equivalent(new[] { "en", "lt" }, translations.Keys);
        Assert.Equal(plugin.GetCatalog("en"), translations["en"]);
        Assert.Equal(plugin.GetCatalog("lt"), translations["lt"]);
    }

    [Fact]
    public void CatalogsParseToIdenticalFlatKeySets()
    {
        var plugin = new SplitPlugin();
        var english = Parse(plugin.GetCatalog("en")!);
        var lithuanian = Parse(plugin.GetCatalog("lt")!);

        Assert.Equivalent(english.Keys, lithuanian.Keys);
        Assert.All(english.Values, value => Assert.NotNull(value));
    }

    [Fact]
    public void MultiLineValuesKeepTheirNewlines()
    {
        var english = Parse(new SplitPlugin().GetCatalog("en")!);

        Assert.Contains("\n", english["ui.PublishedParts"]);
    }

    [Fact]
    public void EnglishCatalogCoversEveryKey()
    {
        var english = Parse(new SplitPlugin().GetCatalog("en")!);
        const string scope = "plugins.SkyCD.Plugin.Feature.Split.";
        var fields = typeof(SplitKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.NotEmpty(fields);
        foreach (var key in fields)
        {
            Assert.StartsWith(scope, key);
            Assert.True(english.ContainsKey(key[scope.Length..]), $"Missing key: {key}");
        }
    }

    private static Dictionary<string, string?> Parse(string yaml) =>
        new DeserializerBuilder().WithDuplicateKeyChecking().Build()
            .Deserialize<Dictionary<string, string?>>(yaml);
}
