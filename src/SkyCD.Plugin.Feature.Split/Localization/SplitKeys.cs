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

    public const string MenuTitle = "ui.MenuTitle";
    public const string DialogTitle = "ui.DialogTitle";
    public const string WelcomeStep = "ui.WelcomeStep";
    public const string WelcomeText = "ui.WelcomeText";
    public const string ProgressStep = "ui.ProgressStep";
    public const string SummaryStep = "ui.SummaryStep";
    public const string GeneratedCount = "ui.GeneratedCount";
    public const string MissingCount = "ui.MissingCount";
    public const string UnknownMissingCount = "ui.UnknownMissingCount";
    public const string LimitsStep = "ui.LimitsStep";
    public const string OutputStep = "ui.OutputStep";
    public const string Back = "ui.Back";
    public const string Next = "ui.Next";
    public const string EntrySummary = "ui.EntrySummary";
    public const string OutputFolder = "ui.OutputFolder";
    public const string FileNamePattern = "ui.FileNamePattern";
    public const string PatternHint = "ui.PatternHint";
    public const string EntriesPerPart = "ui.EntriesPerPart";
    public const string PartSize = "ui.PartSize";
    public const string PartSizeHint = "ui.PartSizeHint";
    public const string PartSizeUnit = "ui.PartSizeUnit";
    public const string Bytes = "ui.Bytes";
    public const string SavingFormat = "ui.SavingFormat";
    public const string Action = "ui.Action";
    public const string NoEntries = "ui.NoEntries";
    public const string NoOpenCatalog = "ui.NoOpenCatalog";
    public const string UnsavedCatalog = "ui.UnsavedCatalog";
    public const string NoWritableFormat = "ui.NoWritableFormat";
    public const string HostUnavailable = "ui.HostUnavailable";
    public const string EntriesRequired = "ui.EntriesRequired";
    public const string EntriesInvalid = "ui.EntriesInvalid";
    public const string SizeInvalid = "ui.SizeInvalid";
    public const string SizeUnitRequired = "ui.SizeUnitRequired";
    public const string SizeTooLarge = "ui.SizeTooLarge";
    public const string SizeTooSmall = "ui.SizeTooSmall";
    public const string OutputFolderRequired = "ui.OutputFolderRequired";
    public const string SplitFeedback = "ui.SplitFeedback";
    public const string OutputFolderInvalid = "ui.OutputFolderInvalid";
    public const string ElevationTitle = "ui.ElevationTitle";
    public const string ElevationPrompt = "ui.ElevationPrompt";
    public const string OutputFolderUnavailable = "ui.OutputFolderUnavailable";
    public const string FolderPickerUnavailable = "ui.FolderPickerUnavailable";
    public const string FolderPickerNotLocal = "ui.FolderPickerNotLocal";
    public const string OutputConflict = "ui.OutputConflict";
    public const string PatternExtensionMismatch = "ui.PatternExtensionMismatch";
    public const string PatternInvalid = "ui.PatternInvalid";
    public const string ExpandedPatternInvalid = "ui.ExpandedPatternInvalid";
    public const string TargetPathTooLong = "ui.TargetPathTooLong";
    public const string OutputFolderTooLong = "ui.OutputFolderTooLong";
    public const string ProgressStatus = "ui.ProgressStatus";
    public const string LossWarningTitle = "ui.LossWarningTitle";
    public const string HierarchyWarning = "ui.HierarchyWarning";
    public const string FormatLossWarning = "ui.FormatLossWarning";
    public const string Planning = "ui.Planning";
    public const string WritingParts = "ui.WritingParts";
    public const string Cancelling = "ui.Cancelling";
    public const string Outcome = "ui.Outcome";
    public const string Completed = "ui.Completed";
    public const string Cancelled = "ui.Cancelled";
    public const string CancelledIncomplete = "ui.CancelledIncomplete";
    public const string PublishedParts = "ui.PublishedParts";
    public const string CleanupIncomplete = "ui.CleanupIncomplete";
    public const string FailedIncomplete = "ui.FailedIncomplete";
    public const string Failed = "ui.Failed";
}
