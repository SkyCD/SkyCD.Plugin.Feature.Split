using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Localization;

/// <summary>Short localization keys owned by Split, resolved in <see cref="Namespace"/>.</summary>
public static class SplitKeys
{
    /// <summary>Translation namespace for this plugin, derived like the host registry derives it.</summary>
    public static readonly string Namespace = TranslationNamespace.FromAssemblyName(
        typeof(SplitKeys).Assembly.GetName().Name, PluginId);

    /// <summary>Short-key lookups in <see cref="Namespace"/>.</summary>
    public static readonly ILocalizationScope Text = LocalizationService.Current.ForNamespace(Namespace);

    // Plugin id from AssemblyInfo.cs; used only when the assembly falls outside the SkyCD.Plugin.* convention.
    private const string PluginId = "SkyCD.Plugin.Feature.Split";

    public const string MenuTitle = "menu.catalog.split";
    public const string DialogTitle = "dialog.split.title";
    public const string WelcomeStep = "dialog.split.welcome.step";
    public const string WelcomeText = "dialog.split.welcome.text";
    public const string ProgressStep = "dialog.split.progress.step";
    public const string SummaryStep = "dialog.split.summary.step";
    public const string GeneratedCount = "dialog.split.summary.generated";
    public const string MissingCount = "dialog.split.summary.missing";
    public const string UnknownMissingCount = "dialog.split.summary.unknown_missing";
    public const string LimitsStep = "dialog.split.limits.step";
    public const string OutputStep = "dialog.split.output.step";
    public const string Back = "common.back";
    public const string Next = "common.next";
    public const string EntrySummary = "dialog.split.limits.summary";
    public const string OutputFolder = "dialog.split.output.folder";
    public const string FileNamePattern = "dialog.split.output.file_name.pattern";
    public const string PatternHint = "dialog.split.output.file_name.hint";
    public const string EntriesPerPart = "dialog.split.limits.entries";
    public const string PartSize = "dialog.split.limits.part_size.label";
    public const string PartSizeHint = "dialog.split.limits.part_size.hint";
    public const string PartSizeUnit = "dialog.split.limits.part_size.unit";
    public const string Bytes = "dialog.split.limits.bytes";
    public const string SavingFormat = "dialog.split.output.format";
    public const string Action = "dialog.split.button";
    public const string NoEntries = "message.split.no_entries";
    public const string NoOpenCatalog = "message.split.no_open_catalog";
    public const string UnsavedCatalog = "message.split.unsaved_catalog";
    public const string NoWritableFormat = "message.split.no_writable_format";
    public const string HostUnavailable = "message.split.host_unavailable";
    public const string EntriesRequired = "message.split.entries.required";
    public const string EntriesInvalid = "message.split.entries.invalid";
    public const string SizeInvalid = "message.split.size.invalid";
    public const string SizeUnitRequired = "message.split.size.unit_required";
    public const string SizeTooLarge = "message.split.size.too_large";
    public const string SizeTooSmall = "message.split.size.too_small";
    public const string OutputFolderRequired = "message.split.output_folder.required";
    public const string SplitFeedback = "dialog.split.feedback";
    public const string OutputFolderInvalid = "message.split.output_folder.invalid";
    public const string ElevationTitle = "dialog.elevation.title";
    public const string ElevationPrompt = "dialog.elevation.prompt";
    public const string OutputFolderUnavailable = "message.split.output_folder.unavailable";
    public const string FolderPickerUnavailable = "message.split.folder_picker.unavailable";
    public const string FolderPickerNotLocal = "message.split.folder_picker.not_local";
    public const string OutputConflict = "message.split.output_conflict";
    public const string PatternExtensionMismatch = "message.split.pattern.extension_mismatch";
    public const string PatternInvalid = "message.split.pattern.invalid";
    public const string ExpandedPatternInvalid = "message.split.pattern.expanded_invalid";
    public const string TargetPathTooLong = "message.split.pattern.too_long";
    public const string OutputFolderTooLong = "message.split.output_folder.too_long";
    public const string ProgressStatus = "dialog.split.progress.status";
    public const string LossWarningTitle = "dialog.loss.title";
    public const string HierarchyWarning = "message.split.hierarchy";
    public const string FormatLossWarning = "message.split.format_loss";
    public const string Planning = "dialog.split.progress.planning";
    public const string WritingParts = "dialog.split.progress.writing";
    public const string Cancelling = "dialog.split.progress.cancelling";
    public const string Outcome = "dialog.split.summary.outcome";
    public const string Completed = "dialog.split.summary.completed";
    public const string Cancelled = "dialog.split.summary.cancelled";
    public const string CancelledIncomplete = "dialog.split.summary.cancelled_incomplete";
    public const string PublishedParts = "dialog.split.summary.published_parts";
    public const string CleanupIncomplete = "dialog.split.summary.cleanup_incomplete";
    public const string FailedIncomplete = "dialog.split.summary.failed_incomplete";
    public const string Failed = "message.split.failed";
}
