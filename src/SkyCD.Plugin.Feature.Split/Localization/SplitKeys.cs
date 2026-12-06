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
    public const string DialogTitle = "window.general.dialogTitle";
    public const string WelcomeStep = "window.general.welcomeStep";
    public const string WelcomeText = "window.general.welcomeText";
    public const string ProgressStep = "window.general.progressStep";
    public const string SummaryStep = "window.general.summaryStep";
    public const string GeneratedCount = "window.split.generatedCount";
    public const string MissingCount = "window.general.missingCount";
    public const string UnknownMissingCount = "window.general.unknownMissingCount";
    public const string LimitsStep = "window.general.limitsStep";
    public const string OutputStep = "window.general.outputStep";
    public const string Back = "common.back";
    public const string Next = "common.next";
    public const string EntrySummary = "window.general.entrySummary";
    public const string OutputFolder = "window.general.outputFolder";
    public const string FileNamePattern = "window.general.fileNamePattern";
    public const string PatternHint = "window.general.patternHint";
    public const string EntriesPerPart = "window.general.entriesPerPart";
    public const string PartSize = "window.general.partSize";
    public const string PartSizeHint = "window.general.partSizeHint";
    public const string PartSizeUnit = "window.general.partSizeUnit";
    public const string Bytes = "window.general.bytes";
    public const string SavingFormat = "window.general.savingFormat";
    public const string Action = "window.general.action";
    public const string NoEntries = "window.general.noEntries";
    public const string NoOpenCatalog = "window.general.noOpenCatalog";
    public const string UnsavedCatalog = "window.general.unsavedCatalog";
    public const string NoWritableFormat = "window.general.noWritableFormat";
    public const string HostUnavailable = "message.general.hostUnavailable";
    public const string EntriesRequired = "message.general.entriesRequired";
    public const string EntriesInvalid = "message.general.entriesInvalid";
    public const string SizeInvalid = "message.general.sizeInvalid";
    public const string SizeUnitRequired = "message.general.sizeUnitRequired";
    public const string SizeTooLarge = "window.general.sizeTooLarge";
    public const string SizeTooSmall = "window.general.sizeTooSmall";
    public const string OutputFolderRequired = "message.general.outputFolderRequired";
    public const string SplitFeedback = "window.general.splitFeedback";
    public const string OutputFolderInvalid = "message.general.outputFolderInvalid";
    public const string ElevationTitle = "window.general.elevationTitle";
    public const string ElevationPrompt = "window.general.elevationPrompt";
    public const string OutputFolderUnavailable = "message.general.outputFolderUnavailable";
    public const string FolderPickerUnavailable = "message.general.folderPickerUnavailable";
    public const string FolderPickerNotLocal = "window.general.folderPickerNotLocal";
    public const string OutputConflict = "window.general.outputConflict";
    public const string PatternExtensionMismatch = "window.general.patternExtensionMismatch";
    public const string PatternInvalid = "message.general.patternInvalid";
    public const string ExpandedPatternInvalid = "message.general.expandedPatternInvalid";
    public const string TargetPathTooLong = "window.general.targetPathTooLong";
    public const string OutputFolderTooLong = "window.general.outputFolderTooLong";
    public const string ProgressStatus = "window.general.progressStatus";
    public const string LossWarningTitle = "window.general.lossWarningTitle";
    public const string HierarchyWarning = "message.general.hierarchyWarning";
    public const string FormatLossWarning = "message.general.formatLossWarning";
    public const string Planning = "window.general.planning";
    public const string WritingParts = "window.general.writingParts";
    public const string Cancelling = "window.general.cancelling";
    public const string Outcome = "window.general.outcome";
    public const string Completed = "window.general.completed";
    public const string Cancelled = "window.general.cancelled";
    public const string CancelledIncomplete = "window.general.cancelledIncomplete";
    public const string PublishedParts = "window.general.publishedParts";
    public const string CleanupIncomplete = "window.general.cleanupIncomplete";
    public const string FailedIncomplete = "window.general.failedIncomplete";
    public const string Failed = "message.general.failed";
}
