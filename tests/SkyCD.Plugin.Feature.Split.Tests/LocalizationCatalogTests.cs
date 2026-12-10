using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.SDK.Localization;
using SkyCD.TestSupport;
using Xunit;
using YamlDotNet.Serialization;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void SupportedCulturesAreEnglishAndLithuanian()
    {
        Assert.Equivalent(new[] { "en", "lt" }, RegisteredCatalog().GetSupportedCultures());
    }

    [Fact]
    public void CatalogServesOnlyTheRequestedLanguage()
    {
        var catalogs = RegisteredCatalog();

        Assert.Contains("Split limits", catalogs.GetCatalog("en"));
        Assert.DoesNotContain("Skaidymo ribos", catalogs.GetCatalog("en"));
        Assert.Contains("Skaidymo ribos", catalogs.GetCatalog("lt"));
    }

    [Fact]
    public void UnknownCultureReturnsNullSoTheHostFallsBackToEnglish()
    {
        Assert.Null(RegisteredCatalog().GetCatalog("fr"));
    }

    [Fact]
    public void BlankCultureIsRejected()
    {
        Assert.Throws<ArgumentException>(() => RegisteredCatalog().GetCatalog(" "));
    }

    [Fact]
    public void TranslationsMatchTheEmbeddedCatalogs()
    {
        var catalogs = RegisteredCatalog();
        var translations = new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance).GetTranslations();

        Assert.Equivalent(new[] { "en", "lt" }, translations.Keys);
        Assert.Equal(catalogs.GetCatalog("en"), translations["en"]);
        Assert.Equal(catalogs.GetCatalog("lt"), translations["lt"]);
    }

    [Fact]
    public void CatalogsParseToIdenticalFlatKeySets()
    {
        var catalogs = RegisteredCatalog();
        var english = Parse(catalogs.GetCatalog("en")!);
        var lithuanian = Parse(catalogs.GetCatalog("lt")!);

        Assert.Equivalent(english.Keys, lithuanian.Keys);
        Assert.All(english.Values, value => Assert.NotNull(value));
    }

    [Fact]
    public void MultiLineValuesKeepTheirNewlines()
    {
        var english = Parse(RegisteredCatalog().GetCatalog("en")!);

        Assert.Contains("\n", english["dialog.split.summary.published_parts"]);
    }

    [Fact]
    public void EnglishCatalogCoversEveryKey()
    {
        var english = Parse(RegisteredCatalog().GetCatalog("en")!);
        Assert.Equal("plugins.feature.split", SplitKeys.Namespace);
        var fields = typeof(SplitKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.NotEmpty(fields);
        foreach (var key in fields)
        {
            Assert.DoesNotContain(SplitKeys.Namespace, key);
            Assert.True(english.ContainsKey(key), $"Missing key: {key}");
        }
    }

    private static EmbeddedTranslationCatalog RegisteredCatalog()
    {
        var plugin = new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance);
        var registry = new RecordingRegistry();
        plugin.InitializeTranslationRegistry(registry);
        return Assert.IsType<EmbeddedTranslationCatalog>(registry.Registered);
    }

    private sealed class RecordingRegistry : ITranslationRegistry
    {
        public EmbeddedTranslationCatalog? Registered { get; private set; }

        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) => Registered = catalog;
    }

    private static Dictionary<string, string?> Parse(string yaml)
    {
        var parsed = new DeserializerBuilder().WithDuplicateKeyChecking().Build()
            .Deserialize<Dictionary<string, object?>>(yaml);
        var flat = new Dictionary<string, string?>(StringComparer.Ordinal);
        Flatten(parsed, null, flat);
        return flat;
    }

    private static void Flatten(IDictionary<string, object?> node, string? prefix, Dictionary<string, string?> flat)
    {
        foreach (var pair in node)
        {
            var key = prefix is null ? pair.Key : prefix + "." + pair.Key;
            if (pair.Value is IDictionary<object, object> children)
            {
                var nested = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var child in children)
                {
                    nested.Add((string)child.Key, child.Value);
                }

                Flatten(nested, key, flat);
            }
            else
            {
                flat[key] = pair.Value?.ToString();
            }
        }
    }
}
