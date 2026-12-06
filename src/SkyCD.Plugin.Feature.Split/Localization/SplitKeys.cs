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

    public const string MenuTitle = "menu.main.title";
    public const string DialogTitle = "window.general.dialog_title";
    public const string WelcomeStep = "window.general.welcome_step";
    public const string WelcomeText = "window.general.welcome_text";
    public const string ProgressStep = "window.general.progress_step";
    public const string SummaryStep = "window.general.summary_step";
    public const string GeneratedCount = "window.split.generated_count";
    public const string MissingCount = "window.general.missing_count";
    public const string UnknownMissingCount = "window.general.unknown_missing_count";
    public const string LimitsStep = "window.general.limits_step";
    public const string OutputStep = "window.general.output_step";
    public const string Back = "common.back";
    public const string Next = "common.next";
    public const string EntrySummary = "window.general.entry_summary";
    public const string OutputFolder = "window.general.output_folder";
    public const string FileNamePattern = "window.general.file_name.pattern";
    public const string PatternHint = "window.general.file_name.hint";
    public const string EntriesPerPart = "window.general.entries_per_part";
    public const string PartSize = "window.general.part_size.label";
    public const string PartSizeHint = "window.general.part_size.hint";
    public const string PartSizeUnit = "window.general.part_size.unit";
    public const string Bytes = "window.general.bytes";
    public const string SavingFormat = "window.general.saving_format";
    public const string Action = "window.general.action";
    public const string NoEntries = "window.general.no_entries";
    public const string NoOpenCatalog = "window.general.no_open_catalog";
    public const string UnsavedCatalog = "window.general.unsaved_catalog";
    public const string NoWritableFormat = "window.general.no_writable_format";
    public const string HostUnavailable = "message.general.host_unavailable";
    public const string EntriesRequired = "message.general.entries_required";
    public const string EntriesInvalid = "message.general.entries_invalid";
    public const string SizeInvalid = "message.general.size_invalid";
    public const string SizeUnitRequired = "message.general.size_unit_required";
    public const string SizeTooLarge = "window.general.size_too_large";
    public const string SizeTooSmall = "window.general.size_too_small";
    public const string OutputFolderRequired = "message.general.output_folder_required";
    public const string SplitFeedback = "window.general.split_feedback";
    public const string OutputFolderInvalid = "message.general.output_folder_invalid";
    public const string ElevationTitle = "window.general.elevation_title";
    public const string ElevationPrompt = "window.general.elevation_prompt";
    public const string OutputFolderUnavailable = "message.general.output_folder_unavailable";
    public const string FolderPickerUnavailable = "message.general.folder_picker_unavailable";
    public const string FolderPickerNotLocal = "window.general.folder_picker_not_local";
    public const string OutputConflict = "window.general.output_conflict";
    public const string PatternExtensionMismatch = "window.general.pattern_extension_mismatch";
    public const string PatternInvalid = "message.general.pattern_invalid";
    public const string ExpandedPatternInvalid = "message.general.expanded_pattern_invalid";
    public const string TargetPathTooLong = "window.general.target_path_too_long";
    public const string OutputFolderTooLong = "window.general.output_folder_too_long";
    public const string ProgressStatus = "window.general.progress_status";
    public const string LossWarningTitle = "window.general.loss_warning_title";
    public const string HierarchyWarning = "message.general.hierarchy_warning";
    public const string FormatLossWarning = "message.general.format_loss_warning";
    public const string Planning = "window.general.planning";
    public const string WritingParts = "window.general.writing_parts";
    public const string Cancelling = "window.general.cancelling";
    public const string Outcome = "window.general.outcome";
    public const string Completed = "window.general.completed";
    public const string Cancelled = "window.general.cancelled";
    public const string CancelledIncomplete = "window.general.cancelled_incomplete";
    public const string PublishedParts = "window.general.published_parts";
    public const string CleanupIncomplete = "window.general.cleanup_incomplete";
    public const string FailedIncomplete = "window.general.failed_incomplete";
    public const string Failed = "message.general.failed";
}
