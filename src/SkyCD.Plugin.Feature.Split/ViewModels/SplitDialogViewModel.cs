using SkyCD.SDK.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;
using Humanizer;

namespace SkyCD.Plugin.Feature.Split.ViewModels;

/// <summary>
/// Collects the split limits, runs the split off the UI thread and publishes per-part progress, so the dialog
/// stays responsive and a cancelled run leaves no part behind. The host view supplies the runner, so the
/// view model never touches files or format plugins and stays unit-testable.
/// </summary>
public sealed partial class SplitDialogViewModel : ObservableObject
{
    private readonly Func<SplitRequest, IProgress<SplitProgress>, CancellationToken, Task<SplitResult>> runSplitAsync;
    private CancellationTokenSource? runCancellation;
    private readonly List<string> cleanupPaths = [];
    private readonly List<string> publishedPaths = [];

    public SplitDialogViewModel(
        ITranslationService translations,
        string sourceName,
        int entryCount,
        string initialOutputFolder,
        IReadOnlyList<SplitFormatOption> formats,
        string defaultFormatId,
        Func<SplitRequest, IProgress<SplitProgress>, CancellationToken, Task<SplitResult>> runSplitAsync)
    {
        Translations = translations ?? throw new ArgumentNullException(nameof(translations));
        SourceName = sourceName;
        EntryCount = entryCount;
        this.runSplitAsync = runSplitAsync;
        Formats = formats;
        outputFolder = initialOutputFolder;
        selectedSplitFormat = SelectDefaultFormat(formats, defaultFormatId);
        fileNamePattern = DefaultPatternFor(selectedSplitFormat?.DefaultExtension);
    }

    /// <summary>Gets the display name of the source catalog the parts are cut from.</summary>
    public string SourceName { get; }

    /// <summary>Gets the source catalog entry count.</summary>
    public int EntryCount { get; }

    internal ITranslationService Translations { get; }

    public string WelcomeText => Translations.Format(SplitKeys.WelcomeText, SourceName, EntryCount);

    /// <summary>Gets the source catalog entry count as dialog text.</summary>
    public string EntrySummary => Translations.Format(SplitKeys.EntrySummary, EntryCount);

    /// <summary>Gets the saving formats the parts can be written in.</summary>
    public IReadOnlyList<SplitFormatOption> Formats { get; }

    /// <summary>Gets the units a part size limit can be entered in.</summary>
    public IReadOnlyList<string> SizeUnits { get; } = ["Bytes", "KB", "MB", "GB"];

    /// <summary>Gets the summary of a completed split, or null when nothing was produced.</summary>
    public string? OutcomeMessage { get; private set; }

    internal event Action<string>? ValidationFailed;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(OutputFolderValidationMessage))] private string outputFolder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PatternValidationMessage))] private string fileNamePattern;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PatternValidationMessage))] private SplitFormatOption? selectedSplitFormat;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EntriesValidationMessage), nameof(EntriesPerPartValue))]
    private string entriesPerPart = "1000";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeValidationMessage))] private string partSize = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeValidationMessage))] private string partSizeUnit = "MB";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SplitCommand), nameof(CancelCommand))]
    private bool isBusy;
    [ObservableProperty] private bool isPlanning;
    [ObservableProperty] private int progressPercent;
    [ObservableProperty] private string statusText = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FeedbackText), nameof(ShowFeedback))]
    private string errorText = string.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FeedbackText), nameof(ShowFeedback))]
    private string cleanupWarning = string.Empty;

    public string FeedbackText
    {
        get
        {
            if (Succeeded && RequiresCleanupAcknowledgment)
            {
                return CleanupWarning + Environment.NewLine + Environment.NewLine + OutcomeMessage;
            }

            return string.IsNullOrEmpty(ErrorText) ? CleanupWarning
                : string.IsNullOrEmpty(CleanupWarning) ? ErrorText
                : ErrorText + Environment.NewLine + Environment.NewLine + CleanupWarning;
        }
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFeedback), nameof(OutputFolderValidationMessage), nameof(PatternValidationMessage))]
    private (string Field, string Message)? fieldValidation;

    public string EntriesValidationMessage => TryEntryLimit(out _, out var failure) ? string.Empty : failure;

    public decimal? EntriesPerPartValue
    {
        get => int.TryParse(EntriesPerPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
        set => EntriesPerPart = value?.ToString("0", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public string SizeValidationMessage => TrySizeLimit(out _, out var failure, out _) ? string.Empty : failure;
    public string OutputFolderValidationMessage => FieldValidation is { Field: nameof(OutputFolder) } error
        ? error.Message : TryOutputFolder(out _, out var failure) ? string.Empty : failure;
    public string PatternValidationMessage => FieldValidation is { Field: nameof(FileNamePattern) } error
        ? error.Message : SelectedSplitFormat is not { } format || TryPattern(format, out _, out var failure)
            ? string.Empty : failure;

    public enum WizardPage
    {
        Welcome,
        Limits,
        Output,
        Progress,
        Summary
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeStep), nameof(IsLimitsStep), nameof(IsOutputStep),
        nameof(IsProgressStep), nameof(IsSummaryStep), nameof(ShowNext), nameof(CanNext), nameof(CanGoBack),
        nameof(ShowFeedback))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(NextCommand), nameof(SplitCommand))]
    private WizardPage page;

    public bool IsWelcomeStep => Page == WizardPage.Welcome;
    public bool IsLimitsStep => Page == WizardPage.Limits;
    public bool IsOutputStep => Page == WizardPage.Output;
    public bool IsProgressStep => Page == WizardPage.Progress;
    public bool IsSummaryStep => Page == WizardPage.Summary;

    /// <summary>Gets whether the forward button stays in the layout on this step.</summary>
    public bool ShowNext => IsWelcomeStep || IsLimitsStep || IsSummaryStep;

    /// <summary>Gets whether the forward button can advance; the results step shows it disabled.</summary>
    public bool CanNext => IsWelcomeStep || IsLimitsStep;

    /// <summary>Gets whether Back can leave the current step; the results step keeps it disabled.</summary>
    public bool CanGoBack => IsLimitsStep || IsOutputStep;

    /// <summary>Gets whether the inline feedback panel below the page content is shown; the results
    /// step shows its feedback inside the result counts instead.</summary>
    public bool ShowFeedback => !IsSummaryStep && FeedbackText.Length > 0 &&
        !(IsLimitsStep && FieldValidation is { Field: nameof(EntriesPerPart) or nameof(PartSize) or nameof(PartSizeUnit) }) &&
        !(IsOutputStep && FieldValidation is { Field: nameof(OutputFolder) or nameof(FileNamePattern) });

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FeedbackText), nameof(ShowFeedback))]
    private bool requiresCleanupAcknowledgment;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FeedbackText), nameof(ShowFeedback))]
    private bool succeeded;
    [ObservableProperty] private string generatedSummary = string.Empty;
    [ObservableProperty] private string missingSummary = string.Empty;

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void Next()
    {
        if (IsWelcomeStep)
        {
            Page = WizardPage.Limits;
            return;
        }

        if (!IsLimitsStep)
        {
            return;
        }

        if (!TryLimits(out _, out _, out var failure, out var field))
        {
            ReportValidation(failure, field);
            return;
        }

        ErrorText = string.Empty;
        Page = WizardPage.Output;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        if (!CanGoBack)
        {
            return;
        }

        Page = Page switch
        {
            WizardPage.Limits => WizardPage.Welcome,
            WizardPage.Output => WizardPage.Limits,
            _ => WizardPage.Output
        };
        if (FieldValidation is { } validation && IsOutputStep)
        {
            ValidationFailed?.Invoke(validation.Field);
        }
        else
        {
            ErrorText = string.Empty;
        }
        StatusText = string.Empty;
    }

    private bool CanSplit => IsOutputStep && !IsBusy && EntryCount > 0;

    [RelayCommand(CanExecute = nameof(CanSplit))]
    private async Task SplitAsync()
    {
        if (!CanSplit)
        {
            return;
        }

        ErrorText = string.Empty;
        StatusText = string.Empty;
        OutcomeMessage = null;
        if (SelectedSplitFormat is not { } format)
        {
            ReportValidation(Translations.Get(SplitKeys.NoWritableFormat), nameof(SelectedSplitFormat));
            return;
        }

        if (!TryBuildRequest(format, out var request, out var failure, out var field))
        {
            ReportValidation(failure, field);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        runCancellation = cancellation;
        IsBusy = true;
        IsPlanning = true;
        ProgressPercent = 0;
        StatusText = Translations.Get(SplitKeys.Planning);
        Page = WizardPage.Progress;
        int? plannedCount = null;
        var generatedCount = 0;
        var acceptProgress = true;
        IProgress<SplitProgress> uiProgress = SynchronizationContext.Current is null
            ? new InlineProgress(ReportCurrentRun)
            : new Progress<SplitProgress>(ReportCurrentRun);

        // Capture the plan on the worker before queued UI progress can be overtaken by completion.
        var progress = new InlineProgress(update =>
        {
            plannedCount = update.TotalParts;
            uiProgress.Report(update);
        });

        void ReportCurrentRun(SplitProgress update)
        {
            if (acceptProgress && !update.IsPreparing && ReferenceEquals(runCancellation, cancellation) && !cancellation.IsCancellationRequested)
            {
                Report(update);
            }
        }

        SplitCleanupException? cleanup = null;
        bool HasIncompleteCleanup() => cleanup is not null || cleanupPaths.Count > 0 || publishedPaths.Count > 0;
        try
        {
            SplitResult result;
            try
            {
                result = await Task.Run(() =>
                    runSplitAsync(request, progress, cancellation.Token), cancellation.Token).ConfigureAwait(true);
            }
            catch (SplitCleanupException exception)
            {
                cleanup = exception;
                ExceptionDispatchInfo.Throw(exception.OriginalFailure);
                throw;
            }
            generatedCount = result.Parts.Count;
            plannedCount = generatedCount;
            RequiresCleanupAcknowledgment = cleanupPaths.Count > 0 || publishedPaths.Count > 0;
            // Drop reports already posted to the UI context so they cannot replace completion.
            acceptProgress = false;
            ProgressPercent = 100;
            OutcomeMessage = Translations.Format(SplitKeys.Outcome,
                SourceName, result.TotalEntries, result.Parts.Count, request.OutputFolder);
            Succeeded = true;
            StatusText = RequiresCleanupAcknowledgment
                ? Translations.Get(SplitKeys.Completed)
                : OutcomeMessage;
        }
        catch (OperationCanceledException)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.CancelledIncomplete : SplitKeys.Cancelled);
            return;
        }
        catch (SplitOutputConflictException exception)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            ReportValidation(Translations.Format(SplitKeys.OutputConflict, exception.TargetPath),
                nameof(FileNamePattern));
            return;
        }
        catch (SplitPatternException)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            ReportValidation(Translations.Get(SplitKeys.ExpandedPatternInvalid), nameof(FileNamePattern));
            return;
        }
        catch (SplitTargetPathTooLongException)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            ReportValidation(Translations.Get(SplitKeys.TargetPathTooLong), nameof(FileNamePattern));
            return;
        }
        catch (SplitOutputFolderException exception) when (exception.InnerException is PathTooLongException)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            ReportValidation(Translations.Get(SplitKeys.OutputFolderTooLong), nameof(OutputFolder));
            return;
        }
        catch (Exception exception) when (exception is SplitOutputFolderException or UnauthorizedAccessException
            or DirectoryNotFoundException)
        {
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            ReportValidation(Translations.Format(SplitKeys.OutputFolderUnavailable, request.OutputFolder),
                nameof(OutputFolder));
            return;
        }
        catch (Exception exception)
        {
            var detail = exception is SplitPartSizeException size
                ? Translations.Format(SplitKeys.PartSizeException, size.FileName, size.Bytes, size.Maximum)
                : null;
            ErrorText = detail is null || detail == SplitKeys.PartSizeException
                ? CatalogWriteErrorText.Describe(exception)
                : detail;
            StatusText = Translations.Get(HasIncompleteCleanup() ? SplitKeys.FailedIncomplete : SplitKeys.Failed);
            return;
        }
        finally
        {
            acceptProgress = false;
            if (cleanup is not null)
            {
                generatedCount = cleanup.PublishedPaths.Count;
                RequiresCleanupAcknowledgment = true;
                foreach (var (path, _) in cleanup.Failures)
                {
                    if (!cleanupPaths.Contains(path))
                    {
                        cleanupPaths.Add(path);
                    }
                }

                foreach (var path in cleanup.PublishedPaths)
                {
                    if (!publishedPaths.Contains(path))
                    {
                        publishedPaths.Add(path);
                    }
                }

                var warnings = new List<string>();
                if (publishedPaths.Count > 0)
                {
                    warnings.Add(Translations.Format(SplitKeys.PublishedParts,
                        string.Join(Environment.NewLine, publishedPaths)));
                }

                if (cleanupPaths.Count > 0)
                {
                    warnings.Add(Translations.Format(SplitKeys.CleanupIncomplete,
                        string.Join(Environment.NewLine, cleanupPaths)));
                }

                CleanupWarning = string.Join(Environment.NewLine + Environment.NewLine, warnings);
            }

            GeneratedSummary = Translations.Format(SplitKeys.GeneratedCount, generatedCount);
            MissingSummary = plannedCount switch
            {
                null => Translations.Get(SplitKeys.UnknownMissingCount),
                var count when count > generatedCount =>
                    Translations.Format(SplitKeys.MissingCount, count - generatedCount),
                _ => string.Empty
            };
            runCancellation = null;
            IsPlanning = false;
            Page = WizardPage.Summary;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        if (runCancellation is { IsCancellationRequested: false } cancellation)
        {
            StatusText = Translations.Get(SplitKeys.Cancelling);
            cancellation.Cancel();
        }
    }

    partial void OnSelectedSplitFormatChanged(SplitFormatOption? value)
    {
        if (value is null)
        {
            return;
        }

        FileNamePattern = WithExtension(FileNamePattern, value.DefaultExtension);
    }

    private void Report(SplitProgress progress)
    {
        IsPlanning = false;
        ProgressPercent = progress.Percent;
        StatusText = progress.PartsWritten == 0
            ? Translations.Format(SplitKeys.WritingParts, progress.TotalParts)
            : Translations.Format(SplitKeys.ProgressStatus,
                progress.PartsWritten, progress.TotalParts, progress.EntriesWritten, progress.TotalEntries);
    }

    private sealed class InlineProgress(Action<SplitProgress> report) : IProgress<SplitProgress>
    {
        public void Report(SplitProgress value) => report(value);
    }

    private void ReportValidation(string message, string field)
    {
        ErrorText = message;
        FieldValidation = (field, message);
        OnPropertyChanged(nameof(EntriesValidationMessage));
        OnPropertyChanged(nameof(SizeValidationMessage));
        OnPropertyChanged(nameof(OutputFolderValidationMessage));
        OnPropertyChanged(nameof(PatternValidationMessage));
        if (!IsBusy)
        {
            ValidationFailed?.Invoke(field);
        }
    }

    internal async Task ChooseOutputFolderAsync(Func<Task<(bool Selected, string? Path)>> chooseFolder)
    {
        try
        {
            var (selected, path) = await chooseFolder();
            if (!selected)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                ReportValidation(Translations.Get(SplitKeys.FolderPickerNotLocal), nameof(OutputFolder));
                return;
            }

            OutputFolder = path;
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Canceling the picker leaves the current selection unchanged.
        }
        catch (Exception)
        {
            ReportValidation(Translations.Get(SplitKeys.FolderPickerUnavailable), nameof(OutputFolder));
        }
    }

    partial void OnErrorTextChanged(string value)
    {
        if (FieldValidation is { } validation && validation.Message != value)
        {
            FieldValidation = null;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (FieldValidation is { } validation &&
            (e.PropertyName == validation.Field ||
                (e.PropertyName is nameof(PartSize) or nameof(PartSizeUnit) &&
                    validation.Field is nameof(PartSize) or nameof(PartSizeUnit))))
        {
            ErrorText = string.Empty;
        }

        base.OnPropertyChanged(e);
    }

    private bool TryBuildRequest(SplitFormatOption format, out SplitRequest request, out string failure, out string field)
    {
        request = null!;
        if (!TryLimits(out var entries, out var bytes, out failure, out field))
        {
            return false;
        }

        field = nameof(OutputFolder);
        if (!TryOutputFolder(out var folder, out failure))
        {
            return false;
        }

        field = nameof(FileNamePattern);
        if (!TryPattern(format, out var pattern, out failure))
        {
            return false;
        }

        request = new SplitRequest
        {
            SourceName = SourceName,
            OutputFolder = folder,
            FileNamePattern = pattern,
            FormatId = format.FormatId,
            MaxEntriesPerPart = entries,
            MaxPartSizeBytes = bytes
        };
        failure = string.Empty;
        return true;
    }

    private bool TryOutputFolder(out string folder, out string failure)
    {
        folder = OutputFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            failure = Translations.Get(SplitKeys.OutputFolderRequired);
            return false;
        }

        try
        {
            folder = Path.GetFullPath(folder);
        }
        catch (PathTooLongException)
        {
            failure = Translations.Get(SplitKeys.OutputFolderTooLong);
            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            failure = Translations.Get(SplitKeys.OutputFolderInvalid);
            return false;
        }

        if (File.Exists(folder))
        {
            failure = Translations.Get(SplitKeys.OutputFolderInvalid);
            return false;
        }

        failure = string.Empty;
        return true;
    }

    private bool TryPattern(SplitFormatOption format, out string pattern, out string failure)
    {
        pattern = string.Empty;
        try
        {
            pattern = SplitPattern.Normalize(FileNamePattern);
        }
        catch (SplitPatternException)
        {
            failure = Translations.Get(SplitKeys.PatternInvalid);
            return false;
        }

        if (!ExtensionMatchesFormat(pattern, format))
        {
            failure = Translations.Format(SplitKeys.PatternExtensionMismatch,
                Path.GetExtension(pattern), format.DisplayName, string.Join(", ", format.Extensions));
            return false;
        }

        failure = string.Empty;
        return true;
    }

    private bool TryLimits(out int entries, out long bytes, out string failure, out string field)
    {
        bytes = 0;
        field = nameof(EntriesPerPart);
        if (!TryEntryLimit(out entries, out failure))
        {
            return false;
        }

        return TrySizeLimit(out bytes, out failure, out field);
    }

    private bool TryEntryLimit(out int entries, out string failure)
    {
        entries = 0;
        var entryText = EntriesPerPart.Trim();
        if (entryText.Length == 0
            || !int.TryParse(entryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out entries)
            || entries <= 0)
        {
            failure = entryText.Length == 0
                ? Translations.Get(SplitKeys.EntriesRequired)
                : Translations.Format(SplitKeys.EntriesInvalid, entryText);
            return false;
        }

        failure = string.Empty;
        return true;
    }

    private bool TrySizeLimit(out long bytes, out string failure, out string field)
    {
        bytes = 0;
        field = nameof(PartSize);
        var sizeText = PartSize.Trim();
        if (sizeText.Length == 0)
        {
            failure = string.Empty;
            return true;
        }

        if (!double.TryParse(sizeText, NumberStyles.Float, CultureInfo.CurrentCulture, out var size)
            || !double.IsFinite(size) || size <= 0)
        {
            failure = Translations.Format(SplitKeys.SizeInvalid, sizeText);
            return false;
        }

        double? sizeInBytes = PartSizeUnit switch
        {
            "Bytes" => size,
            "KB" => size.Kilobytes().Bytes,
            "MB" => size.Megabytes().Bytes,
            "GB" => size.Gigabytes().Bytes,
            _ => null
        };
        if (sizeInBytes is null)
        {
            field = nameof(PartSizeUnit);
            failure = Translations.Get(SplitKeys.SizeUnitRequired);
            return false;
        }

        try
        {
            bytes = checked((long)sizeInBytes.Value);
        }
        catch (OverflowException)
        {
            failure = Translations.Get(SplitKeys.SizeTooLarge);
            return false;
        }

        if (bytes == 0)
        {
            failure = Translations.Get(SplitKeys.SizeTooSmall);
            return false;
        }

        failure = string.Empty;
        return true;
    }

    private static SplitFormatOption? SelectDefaultFormat(
        IReadOnlyList<SplitFormatOption> formats, string defaultFormatId)
    {
        foreach (var format in formats)
        {
            if (format.FormatId.Equals(defaultFormatId, StringComparison.OrdinalIgnoreCase))
            {
                return format;
            }
        }

        return formats.Count > 0 ? formats[0] : null;
    }

    private static string DefaultPatternFor(string? defaultExtension) =>
        string.IsNullOrWhiteSpace(defaultExtension)
            ? SplitPattern.Default
            : $"part #N.{defaultExtension.TrimStart('.')}";

    private static string WithExtension(string pattern, string defaultExtension)
    {
        var stem = pattern.Trim();
        return stem.Length == 0
            ? DefaultPatternFor(defaultExtension)
            : Path.ChangeExtension(stem, "." + defaultExtension.TrimStart('.'));
    }

    private static bool ExtensionMatchesFormat(string pattern, SplitFormatOption format)
    {
        var extension = Path.GetExtension(pattern);
        foreach (var candidate in format.Extensions)
        {
            var normalized = candidate.StartsWith('.') ? candidate : "." + candidate;
            if (extension.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
