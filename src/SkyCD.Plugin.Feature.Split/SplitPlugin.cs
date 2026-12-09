using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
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
using SkyCD.SDK.Services;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split;

/// <summary>
/// Splits the open catalog into numbered part catalogs. The File-menu command exists only while the plugin is
/// loaded and needs an open catalog plus a loaded format that can write and read back the parts. Each part is
/// written through the host save surface, so the parts use the host save formats and warn about changes before
/// writing. A cancelled or failed run reports any parts already published.
/// </summary>
public sealed class SplitPlugin(IHostDialogService dialogService, ITranslationProvider translationProvider,
    ICatalogService? catalog = null) : IMenuPluginCapability,
    ICatalogSaveHostConsumer, ILocalizationPluginCapability, ITranslationRegistryConsumer
{
    /// <summary>The File-menu command id. It is persisted menu state, so it must not change.</summary>
    public const string SplitCommandId = "skycd.split";

    private const string FileMenuLocation = "File";
    private const int FileMenuOrder = 140;

    private ICatalogSaveHostApi? saveHost;
    private readonly IHostDialogService dialogs = dialogService ?? throw new ArgumentNullException(nameof(dialogService));

    private readonly ITranslationProvider text = translationProvider ?? throw new ArgumentNullException(nameof(translationProvider));

    /// <inheritdoc />
    public void InitializeCatalogSaveHost(ICatalogSaveHostApi hostApi) =>
        saveHost = hostApi ?? throw new ArgumentNullException(nameof(hostApi));

    /// <inheritdoc />
    public IReadOnlyCollection<MenuContribution> GetMenuContributions() =>
    [
        new(SplitCommandId, text.Get(SplitKeys.MenuTitle), FileMenuLocation,
            FileMenuOrder, RequiresWritableFormat: true)
    ];

    /// <inheritdoc />
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(SplitPlugin).Assembly, "SkyCD.Plugin.Feature.Split.Translations.");

    /// <inheritdoc />
    public void InitializeTranslationRegistry(ITranslationRegistry registry) =>
        registry.RegisterCatalog(Catalogs);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetTranslations() => Catalogs.GetTranslations();

    private static CatalogEntry ProjectEntry(CatalogRecord record) =>
        new(record.Id, record.Name, record.Path ?? "/" + record.Name, record.ParentId,
            record.Kind switch
            {
                CatalogRecordKind.Folder or CatalogRecordKind.NetworkFolder => CatalogEntryKind.Folder,
                CatalogRecordKind.File => CatalogEntryKind.File,
                CatalogRecordKind.Media => CatalogEntryKind.Media,
                _ => CatalogEntryKind.Other
            }, record.Size, record.Properties.ToDictionary(
                property => property.Key,
                property => Convert.ToString(property.Value, CultureInfo.InvariantCulture) ?? string.Empty,
                StringComparer.Ordinal));

    /// <inheritdoc />
    public async Task ExecuteMenuCommandAsync(string commandId, MenuCommandContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!string.Equals(commandId, SplitCommandId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (catalog is null)
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoOpenCatalog),
                cancellationToken);
            return;
        }

        if (saveHost is null)
        {
            await NotifyAsync(context, text.Get(SplitKeys.HostUnavailable),
                cancellationToken);
            return;
        }

        var sourcePath = catalog.OpenedCatalogPath;
        IReadOnlyList<CatalogEntry> entries = await catalog.ReadDocumentsAsync(cancellationToken)
            .Select(ProjectEntry).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        // A catalog can contain the host's Library root without any user entries.
        if (entries.Count == 0 || (entries.Count == 1 && SplitPlanner.IsLibraryRoot(entries[0])))
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoEntries),
                cancellationToken);
            return;
        }

        var formats = saveHost.GetRewritableFormats()
            .Select(SplitFormatOption.FromDescriptor)
            .ToArray();
        if (formats.Length == 0)
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoWritableFormat),
                cancellationToken);
            return;
        }

        var planner = new SplitPlanner(saveHost)
        {
            RetryElevated = CanRequestElevation() ? SplitPlanner.FindElevatedPublication(saveHost) : null,
            ConfirmElevation = ConfirmElevationAsync
        };
        var viewModel = new SplitDialogViewModel(
            text,
            string.IsNullOrWhiteSpace(sourcePath)
                ? text.Get(SplitKeys.UnsavedCatalog)
                : Path.GetFileName(sourcePath),
            entries.Count,
            string.IsNullOrWhiteSpace(sourcePath)
                ? string.Empty
                : Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? string.Empty,
            formats,
            saveHost.ResolveRewritableFormatId(sourcePath),
            (request, progress, token) => planner.SplitAsync(
                entries, request, preview => ConfirmDataLossAsync(preview), progress, token));

        await dialogs.ShowAsync(
            text.Get(SplitKeys.DialogTitle),
            560,
            400,
            _ => new SplitEditor { DataContext = viewModel });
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
        var result = await dialogs.AskAsync(new QuestionRequest(text.Get(SplitKeys.ElevationTitle),
            text.Get(SplitKeys.ElevationPrompt), QuestionButtons.YesNoCancel)).ConfigureAwait(false);
        return result == QuestionResult.Yes;
    }

    private async Task<bool> ConfirmDataLossAsync(SplitDataLossPreview preview)
    {
        var result = await dialogs.AskAsync(BuildDataLossQuestion(preview, text)).ConfigureAwait(false);
        return result == QuestionResult.Save;
    }

    internal static QuestionRequest BuildDataLossQuestion(SplitDataLossPreview preview,
        ITranslationProvider localization)
    {
        var paragraphs = new List<string>(2);
        if (preview.PromotedEntryCount > 0)
        {
            paragraphs.Add(localization.Format(SplitKeys.HierarchyWarning, preview.PromotedEntryCount));
        }

        if (preview.FormatLosses.Count > 0)
        {
            paragraphs.Add(CatalogDataLossText.HasCompatibilityAdvisory(preview.FormatLosses)
                ? LocalizationService.Current.Format(UiKeys.FormatWarningIntro, preview.FormatDisplayName)
                : localization.Format(SplitKeys.FormatLossWarning, preview.FormatDisplayName));
        }

        return new QuestionRequest(localization.Get(SplitKeys.LossWarningTitle),
            string.Join("\n\n", paragraphs), QuestionButtons.SaveAnywayCancel,
            CatalogDataLossText.BuildLines(preview.FormatLosses));
    }

    private static Task NotifyAsync(MenuCommandContext context, string message,
        CancellationToken cancellationToken) =>
        context.HostApi?.NotifyAsync(message, cancellationToken) ?? Task.CompletedTask;
}
