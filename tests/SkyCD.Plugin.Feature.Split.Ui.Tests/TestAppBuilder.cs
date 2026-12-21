using System;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using SkyCD.App.Icons;
using SkyCD.App.Localization;
using SkyCD.Core.Localization;
using SkyCD.Presentation.ViewModels;
using SkyCD.UI.Styles;
using SkyCD.UI.Localization;

[assembly: AvaloniaTestApplication(typeof(SkyCD.Plugin.Feature.Split.Tests.TestAppBuilder))]

namespace SkyCD.Plugin.Feature.Split.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

    // Mirrors src/SkyCD.App/App.axaml so templated controls realize their item containers and
    // DynamicResource lookups see the same SimpleTheme, design tokens and style dictionaries.
    private sealed class TestApplication : Application
    {
        public override void Initialize()
        {
            // The desktop host registers pack keys before any icon picker opens. The headless
            // host has to do the same, or the status picker searches an empty catalog.
            StatusIconCatalog.RegisterKeys(StatusIconResolver.GetAllKeys());

            CoreTranslations.Register(LocalizationService.Current);
            AppControlTranslations.Register(LocalizationService.Current);
            Styles.Add(new SkyCdTheme());
            foreach (var style in new[]
                     {
                         "TreeViewStyles",
                         "MenuStyles",
                         "ControlLabels",
                     })
            {
                var uri = new Uri($"avares://SkyCD.App/Styles/{style}.axaml");
                Styles.Add(new StyleInclude(uri) { Source = uri });
            }
        }
    }
}
