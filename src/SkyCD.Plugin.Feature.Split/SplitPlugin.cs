using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.Plugin.Feature.Split.Views;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.SDK.Capabilities.Ui;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split;

/// <summary>
/// Splits the open catalog into numbered part catalogs. The File-menu command exists only while the plugin is
/// loaded and needs an open catalog plus a loaded format that can write and read back the parts. Each part is
/// written through the host save surface, so the parts use the host save formats and warn about changes before
/// writing. A cancelled or failed run reports any parts already published.
/// </summary>
public sealed class SplitPlugin : IMenuPluginCapability, ICatalogApiConsumer, ICatalogSaveHostConsumer,
    IHostDialogConsumer, ILocalizationPluginCapability
{
    /// <summary>The File-menu command id. It is persisted menu state, so it must not change.</summary>
    public const string SplitCommandId = "skycd.split";

    private const string FileMenuLocation = "File";
    private const int FileMenuOrder = 140;

    private ICatalogApi? catalogApi;
    private ICatalogSaveHostApi? saveHost;
    private IHostDialogApi? dialogApi;

    /// <inheritdoc />
    public void InitializeCatalogApi(ICatalogApi api) =>
        catalogApi = api ?? throw new ArgumentNullException(nameof(api));

    /// <inheritdoc />
    public void InitializeCatalogSaveHost(ICatalogSaveHostApi hostApi) =>
        saveHost = hostApi ?? throw new ArgumentNullException(nameof(hostApi));

    /// <inheritdoc />
    public void InitializeDialogApi(IHostDialogApi dialogApi) =>
        this.dialogApi = dialogApi ?? throw new ArgumentNullException(nameof(dialogApi));

    /// <inheritdoc />
    public IReadOnlyCollection<MenuContribution> GetMenuContributions() =>
    [
        new(SplitCommandId, LocalizationService.Current.Get(SplitKeys.MenuTitle), FileMenuLocation,
            FileMenuOrder, RequiresWritableFormat: true)
    ];

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetTranslations() => SplitLocalization.Translations;

    /// <summary>Cultures with an embedded catalog. Implements the SDK#38 contract once released.</summary>
    public IReadOnlySet<string> GetSupportedCultures() => SplitLocalization.GetSupportedCultures();

    /// <summary>One embedded YAML catalog, or null so the host falls back to English.</summary>
    public string? GetCatalog(string cultureName) => SplitLocalization.GetCatalog(cultureName);

    /// <inheritdoc />
    public async Task ExecuteMenuCommandAsync(string commandId, MenuCommandContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!string.Equals(commandId, SplitCommandId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (catalogApi is null)
        {
            await NotifyAsync(context, LocalizationService.Current.Get(SplitKeys.NoOpenCatalog),
                cancellationToken);
            return;
        }

        if (saveHost is null || dialogApi is null)
        {
            await NotifyAsync(context, LocalizationService.Current.Get(SplitKeys.HostUnavailable),
                cancellationToken);
            return;
        }

        var sourcePath = catalogApi.OpenedCatalogPath;
        var entries = await catalogApi.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
        // A catalog can contain the host's Library root without any user entries.
        if (entries.Count == 0 || (entries.Count == 1 && SplitPlanner.IsLibraryRoot(entries[0])))
        {
            await NotifyAsync(context, LocalizationService.Current.Get(SplitKeys.NoEntries),
                cancellationToken);
            return;
        }

        var formats = saveHost.GetRewritableFormats()
            .Select(SplitFormatOption.FromDescriptor)
            .ToArray();
        if (formats.Length == 0)
        {
            await NotifyAsync(context, LocalizationService.Current.Get(SplitKeys.NoWritableFormat),
                cancellationToken);
            return;
        }

        var planner = new SplitPlanner(saveHost)
        {
            RetryElevated = CanRequestElevation() ? SplitPlanner.FindElevatedPublication(saveHost) : null,
            ConfirmElevation = ConfirmElevationAsync
        };
        var viewModel = new SplitDialogViewModel(
            string.IsNullOrWhiteSpace(sourcePath)
                ? LocalizationService.Current.Get(SplitKeys.UnsavedCatalog)
                : Path.GetFileName(sourcePath),
            entries.Count,
            string.IsNullOrWhiteSpace(sourcePath)
                ? string.Empty
                : Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? string.Empty,
            formats,
            saveHost.ResolveRewritableFormatId(sourcePath),
            (request, progress, token) => planner.SplitAsync(
                entries, request, preview => ConfirmDataLossAsync(preview), progress, token));

        await dialogApi.ShowAsync(new HostWindowRequest(
            LocalizationService.Current.Get(SplitKeys.DialogTitle),
            560,
            400,
            () => new SplitEditor { DataContext = viewModel }));
    }

    private static bool CanRequestElevation()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is null)
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private async Task<bool> ConfirmElevationAsync()
    {
        if (dialogApi is null)
        {
            return false;
        }

        var localization = LocalizationService.Current;
        var result = await dialogApi.AskAsync(new QuestionRequest(localization.Get(SplitKeys.ElevationTitle),
            localization.Get(SplitKeys.ElevationPrompt), QuestionButtons.YesNoCancel)).ConfigureAwait(false);
        return result == QuestionResult.Yes;
    }

    private async Task<bool> ConfirmDataLossAsync(SplitDataLossPreview preview)
    {
        if (dialogApi is null)
        {
            return false;
        }

        var result = await dialogApi.AskAsync(BuildDataLossQuestion(preview)).ConfigureAwait(false);
        return result == QuestionResult.Save;
    }

    internal static QuestionRequest BuildDataLossQuestion(SplitDataLossPreview preview)
    {
        var localization = LocalizationService.Current;
        var paragraphs = new List<string>(2);
        if (preview.PromotedEntryCount > 0)
        {
            paragraphs.Add(localization.Format(SplitKeys.HierarchyWarning, preview.PromotedEntryCount));
        }

        if (preview.FormatLosses.Count > 0)
        {
            var intro = CatalogDataLossText.HasCompatibilityAdvisory(preview.FormatLosses)
                ? UiKeys.FormatWarningIntro
                : SplitKeys.FormatLossWarning;
            paragraphs.Add(localization.Format(intro, preview.FormatDisplayName));
        }

        return new QuestionRequest(localization.Get(SplitKeys.LossWarningTitle),
            string.Join("\n\n", paragraphs), QuestionButtons.SaveAnywayCancel,
            CatalogDataLossText.BuildLines(preview.FormatLosses));
    }

    private static Task NotifyAsync(MenuCommandContext context, string message,
        CancellationToken cancellationToken) =>
        context.HostApi?.NotifyAsync(message, cancellationToken) ?? Task.CompletedTask;
}
