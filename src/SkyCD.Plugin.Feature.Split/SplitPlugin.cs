using System;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.Plugin.Feature.Split.Views;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.SDK.Localization;
using SkyCD.SDK.Services;
using SkyCD.UI.Localization;
using SkyCD.UI.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace SkyCD.Plugin.Feature.Split;

/// <summary>
/// Splits the open catalog into numbered part catalogs. The File-menu command exists only while the plugin is
/// loaded and needs an open catalog plus a loaded format with write support. Each part is
/// written through the host save surface, so the parts use the host save formats and warn about changes before
/// writing. A cancelled or failed run reports any parts already published.
/// </summary>
public sealed class SplitPlugin : IMenuPluginCapability
{
    internal Func<string, double, double, Func<Action, Control>, Task> ShowWizardAsync { get; init; } = ContentDialog.ShowAsync;
    private readonly ITranslationService text;
    private readonly ICatalogCollection catalog;
    private readonly IFileFormatService fileFormats;

    public SplitPlugin(ITranslationService translationProvider,
        ICatalogCollection catalog, IFileFormatService fileFormats)
    {
        text = translationProvider ?? throw new ArgumentNullException(nameof(translationProvider));
        this.catalog = catalog;
        this.fileFormats = fileFormats;
        text.RegisterCatalog(Catalogs);
    }

    /// <summary>The File-menu command id. It is persisted menu state, so it must not change.</summary>
    public const string SplitCommandId = "skycd.split";

    private const string FileMenuLocation = "File";
    private const int FileMenuOrder = 140;



    /// <inheritdoc />
    public IReadOnlyCollection<MenuContribution> GetMenuContributions() =>
    [
        new(SplitCommandId, text.Get(SplitKeys.MenuTitle), FileMenuLocation,
            FileMenuOrder, RequiresWritableFormat: true)
        {
            CanExecute = static context => context.HasCatalogEntries
        }
    ];

    /// <inheritdoc />
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(SplitPlugin).Assembly, "SkyCD.Plugin.Feature.Split.Translations.");

    /// <inheritdoc />
    public async Task ExecuteMenuCommandAsync(string commandId, MenuCommandContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!string.Equals(commandId, SplitCommandId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var sourcePath = fileFormats.CurrentCatalogFilePath;
        using var repository = catalog.Active;
        IReadOnlyList<CatalogItem> entries = await repository.Items.GetAll(cancellationToken)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0 && sourcePath is null)
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoOpenCatalog), cancellationToken);
            return;
        }

        if (entries.Count == 0)
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoEntries),
                cancellationToken);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var exporterIds = fileFormats.ExportOnlyFormats.Select(format => format.FormatId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var formats = fileFormats.WritableFormats
            .Where(format => !exporterIds.Contains(format.FormatId))
            .Select(SplitFormatOption.FromDescriptor)
            .ToArray();
        if (formats.Length == 0)
        {
            await NotifyAsync(context, text.Get(SplitKeys.NoWritableFormat),
                cancellationToken);
            return;
        }

        var planner = new SplitPlanner(fileFormats, catalog);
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
            fileFormats.DefaultWritingFormatId ?? string.Empty,
            (request, progress, token) => planner.SplitAsync(
                entries, request, preview => ConfirmDataLossAsync(preview), progress, token));

        await ShowWizardAsync(
            text.Get(SplitKeys.DialogTitle),
            560,
            400,
            _ => new SplitEditor { DataContext = viewModel });
    }

    private async Task<bool> ConfirmDataLossAsync(SplitDataLossPreview preview)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
        {
            return false;
        }

        var request = BuildDataLossQuestion(preview, text);
        var result = await Dispatcher.UIThread.InvokeAsync(() => QuestionDialog.AskAsync(
            request.Title, request.Question, request.Buttons, request.Details, QuestionIcon.Warning)).ConfigureAwait(false);
        return result == QuestionResult.Save;
    }

    internal static (string Title, string Question, QuestionButtons Buttons, IReadOnlyList<string> Details) BuildDataLossQuestion(SplitDataLossPreview preview,
        ITranslationService localization)
    {
        var paragraphs = new List<string>(2);
        if (preview.PromotedEntryCount > 0)
        {
            paragraphs.Add(localization.Format(SplitKeys.HierarchyWarning, preview.PromotedEntryCount));
        }

        if (preview.FormatLosses.Count > 0)
        {
            paragraphs.Add(CatalogDataLossText.HasCompatibilityAdvisory(preview.FormatLosses)
                ? LocalizationService.Current.Format(HostTextKeys.FormatWarningIntro, preview.FormatDisplayName)
                : localization.Format(SplitKeys.FormatLossWarning, preview.FormatDisplayName));
        }

        return (localization.Get(SplitKeys.LossWarningTitle),
            string.Join("\n\n", paragraphs), QuestionButtons.SaveAnywayCancel,
            CatalogDataLossText.BuildLines(preview.FormatLosses));
    }

    private static Task NotifyAsync(MenuCommandContext context, string message,
        CancellationToken cancellationToken) =>
        context.HostApi?.NotifyAsync(message, cancellationToken) ?? Task.CompletedTask;
}
