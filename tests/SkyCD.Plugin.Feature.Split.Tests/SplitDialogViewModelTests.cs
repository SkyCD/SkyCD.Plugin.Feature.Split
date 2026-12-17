using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public class SplitDialogViewModelTests
{
    private static readonly SplitFormatOption Scd = new("legacy-scd", "Legacy SkyCD", "scd", [".scd"]);
    private static readonly SplitFormatOption Json = new("skycd-json", "SkyCD JSON", "json", [".json"]);

    static SplitDialogViewModelTests() => SplitTestLocalization.EnsureRegistered();

    [Fact]
    public void LimitValidationReportsBothFieldsAndClearsEachAfterCorrection()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 3, "output", [Scd], Scd.FormatId, UnusedRunner);
        viewModel.NextCommand.Execute(null);
        viewModel.EntriesPerPart = string.Empty;
        viewModel.PartSize = "invalid";

        Assert.NotEmpty(viewModel.EntriesValidationMessage);
        Assert.NotEmpty(viewModel.SizeValidationMessage);
        viewModel.NextCommand.Execute(null);
        Assert.True(viewModel.IsLimitsStep);
        Assert.False(viewModel.ShowFeedback);

        viewModel.EntriesPerPart = "2";
        Assert.Empty(viewModel.EntriesValidationMessage);
        Assert.NotEmpty(viewModel.SizeValidationMessage);
        viewModel.PartSize = "1";
        Assert.Empty(viewModel.SizeValidationMessage);
        viewModel.NextCommand.Execute(null);
        Assert.True(viewModel.IsOutputStep);
    }

    [Fact]
    public async Task OutputValidationReportsEachFieldAndClearsAfterCorrection()
    {
        using var workspace = new TestWorkspace();
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 3, workspace.Root, [Scd], Scd.FormatId, UnusedRunner);
        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        viewModel.OutputFolder = string.Empty;
        viewModel.FileNamePattern = string.Empty;
        Assert.NotEmpty(viewModel.OutputFolderValidationMessage);
        Assert.NotEmpty(viewModel.PatternValidationMessage);

        await viewModel.SplitCommand.ExecuteAsync(null);
        Assert.False(viewModel.ShowFeedback);
        viewModel.OutputFolder = workspace.Root;
        Assert.Empty(viewModel.OutputFolderValidationMessage);
        Assert.NotEmpty(viewModel.PatternValidationMessage);
        viewModel.FileNamePattern = "part #N.scd";
        Assert.Empty(viewModel.PatternValidationMessage);
    }

    [Fact]
    public async Task FolderPickerPreservesThePathOnCancelAndReportsUnavailableOrNonlocalSelection()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 1, "original", [Scd], "legacy-scd", UnusedRunner);
        string? focusedField = null;
        viewModel.ValidationFailed += field => focusedField = field;

        await viewModel.ChooseOutputFolderAsync(() => Task.FromResult<(bool, string?)>((false, null)));
        Assert.Equal("original", viewModel.OutputFolder);
        Assert.Empty(viewModel.ErrorText);

        await viewModel.ChooseOutputFolderAsync(() => throw new OperationCanceledException());
        Assert.Equal("original", viewModel.OutputFolder);
        Assert.Empty(viewModel.ErrorText);

        await viewModel.ChooseOutputFolderAsync(() => throw new IOException());
        Assert.Equal("original", viewModel.OutputFolder);
        Assert.Contains("folder picker", viewModel.ErrorText);
        Assert.Equal(nameof(viewModel.OutputFolder), focusedField);

        await viewModel.ChooseOutputFolderAsync(() => Task.FromResult<(bool, string?)>((true, null)));
        Assert.Equal("original", viewModel.OutputFolder);
        Assert.Contains("local folder", viewModel.ErrorText);

        await viewModel.ChooseOutputFolderAsync(() => Task.FromResult<(bool, string?)>((true, "selected")));
        Assert.Equal("selected", viewModel.OutputFolder);
        Assert.Empty(viewModel.ErrorText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitWritesOnlyToTheExactFolderWithTrailingSpace(bool usePicker)
    {
        if (OperatingSystem.IsWindows())
        {
            // The test requires two distinct paths under ordinary POSIX path handling.
            return;
        }

        using var workspace = new TestWorkspace();
        var sibling = workspace.CreateDirectory("Parts");
        var selected = workspace.CreateDirectory("Parts ");
        var catalog = new TestCatalog([new CatalogDocument { Id = "entry", Name = "readme.txt" }]);
        var planner = new SplitPlanner(catalog, catalog.Api);
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 1, usePicker ? sibling : selected,
            [Json], Json.FormatId, (request, progress, token) =>
                planner.SplitAsync(catalog.Entries(), request, _ => Task.FromResult(true), progress, token));

        if (usePicker)
        {
            await viewModel.ChooseOutputFolderAsync(() => Task.FromResult<(bool, string?)>((true, selected)));
        }

        await viewModel.ChooseOutputFolderAsync(() => Task.FromResult<(bool, string?)>((false, null)));
        Assert.Equal(selected, viewModel.OutputFolder);

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.ErrorText);
        var part = Assert.Single(Directory.GetFiles(selected));
        Assert.Contains("readme.txt", File.ReadAllText(part), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(sibling));
    }

    [Fact]
    public async Task WhitespaceOnlyOutputFolderIsRejectedWithoutRunningSplit()
    {
        var calls = 0;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 1, " \t ", [Json], Json.FormatId, (_, _, _) =>
        {
            calls++;
            return Task.FromResult(new SplitResult([], 0));
        });

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("output folder", viewModel.ErrorText, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Equal(" \t ", viewModel.OutputFolder);
    }

    [Fact]
    public void TheDefaultsPointAtTheSourceFolderAndTheDefaultFormatExtension()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");

        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, output, [Scd, Json], "legacy-scd", UnusedRunner);

        Assert.Equal(output, viewModel.OutputFolder);
        Assert.Equal("part #N.scd", viewModel.FileNamePattern);
        Assert.Equal("1000", viewModel.EntriesPerPart);
        Assert.Equal("MB", viewModel.PartSizeUnit);
        Assert.Equal("13 entries", viewModel.EntrySummary);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.OutcomeMessage);
        Assert.True(viewModel.IsWelcomeStep);
        Assert.False(viewModel.BackCommand.CanExecute(null));
        Assert.False(viewModel.SplitCommand.CanExecute(null));
        Assert.False(viewModel.CancelCommand.CanExecute(null));
    }

    [Fact]
    public void WizardValidatesLimitsBeforeAdvancingAndKeepsSettingsOnBack()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd], "legacy-scd", UnusedRunner)
        {
            EntriesPerPart = "many"
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);

        Assert.True(viewModel.IsLimitsStep);
        Assert.Contains("positive whole number", viewModel.ErrorText);

        viewModel.EntriesPerPart = "5";
        viewModel.NextCommand.Execute(null);

        Assert.True(viewModel.IsOutputStep);
        Assert.Empty(viewModel.ErrorText);

        viewModel.FileNamePattern = "disc #N.scd";
        viewModel.BackCommand.Execute(null);

        Assert.False(viewModel.IsOutputStep);
        Assert.Equal("5", viewModel.EntriesPerPart);
        Assert.Equal("disc #N.scd", viewModel.FileNamePattern);
    }

    [Theory]
    [InlineData("0.5", "Bytes")]
    [InlineData("0.0005", "KB")]
    public void ASizeLimitBelowOneByteKeepsTheWizardOnTheLimitsStep(string size, string unit)
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd], "legacy-scd", UnusedRunner)
        {
            PartSize = size,
            PartSizeUnit = unit
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);

        Assert.True(viewModel.IsLimitsStep);
        Assert.Contains("at least one byte", viewModel.ErrorText);

        viewModel.PartSize = "1";
        viewModel.NextCommand.Execute(null);

        Assert.True(viewModel.IsOutputStep);
        Assert.Empty(viewModel.ErrorText);
    }

    [Fact]
    public void AnInvalidEntryLimitIsReportedWithoutRunning()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        var calls = 0;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, output, [Scd, Json], "legacy-scd",
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new SplitResult([], 0));
            })
        {
            EntriesPerPart = "many"
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);

        Assert.Contains("positive whole number", viewModel.ErrorText);
        Assert.Equal(0, calls);
        Assert.Null(viewModel.OutcomeMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public void AnEmptyEntryLimitIsReportedWithoutRunning()
    {
        var calls = 0;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd",
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new SplitResult([], 0));
            })
        {
            EntriesPerPart = string.Empty
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);

        Assert.Contains("positive whole number", viewModel.ErrorText);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task AnUnsafePatternIsReportedWithoutRunning()
    {
        var calls = 0;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd",
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new SplitResult([], 0));
            })
        {
            FileNamePattern = @"..\escape #N.scd"
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("Do not include a folder path", viewModel.ErrorText);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task APatternExtensionMustMatchTheChosenFormat()
    {
        SplitRequest? seen = null;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd",
            (request, _, _) =>
            {
                seen = request;
                return Task.FromResult(new SplitResult([], 0));
            })
        {
            FileNamePattern = "part #N.json"
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("does not match", viewModel.ErrorText);
        Assert.Null(seen);
    }

    [Fact]
    public void SwitchingFormatSwapsThePatternExtensionButKeepsTheStem()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd", UnusedRunner);

        viewModel.SelectedSplitFormat = Json;
        Assert.Equal("part #N.json", viewModel.FileNamePattern);

        viewModel.FileNamePattern = "backup-{n}.json";
        viewModel.SelectedSplitFormat = Scd;
        Assert.Equal("backup-{n}.scd", viewModel.FileNamePattern);
    }

    [Theory]
    [InlineData("2026-backup-{source}-{n}", "2026-backup-{source}-{n}")]
    [InlineData("   ", "part #N")]
    public void SwitchingFormatAddsAnExtensionToAnExtensionlessPattern(string pattern, string expectedStem)
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd", UnusedRunner)
        {
            FileNamePattern = pattern
        };

        viewModel.SelectedSplitFormat = Json;
        Assert.Equal(expectedStem + ".json", viewModel.FileNamePattern);

        viewModel.SelectedSplitFormat = Scd;
        Assert.Equal(expectedStem + ".scd", viewModel.FileNamePattern);
    }

    [Fact]
    public async Task ASizeLimitInBytesSplitsAndAnnouncesTheParts()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        SplitRequest? seen = null;
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, output, [Scd, Json], "legacy-scd",
            (request, progress, _) =>
            {
                seen = request;
                progress.Report(new SplitProgress(1, 2, 6, 13));
                progress.Report(new SplitProgress(2, 2, 13, 13));
                return Task.FromResult(new SplitResult(
                    [new SplitPart("a", 6, 60), new SplitPart("b", 7, 60)], 13));
            })
        {
            EntriesPerPart = "1000",
            PartSize = "120",
            PartSizeUnit = "Bytes"
        };
        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Equal(120L, seen!.MaxPartSizeBytes);
        Assert.Equal(100, viewModel.ProgressPercent);
        Assert.Equal(string.Empty, viewModel.ErrorText);
        Assert.Contains("into", viewModel.OutcomeMessage);
        Assert.Contains("part file(s)", viewModel.OutcomeMessage);
        Assert.True(viewModel.IsSummaryStep);
        Assert.True(viewModel.Succeeded);
        Assert.Equal("Files generated: 2", viewModel.GeneratedSummary);
        Assert.Empty(viewModel.MissingSummary);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData("lt-LT", "1,5")]
    [InlineData("en-US", "1.5")]
    public async Task SizeUsesTheActiveNumericCulture(string cultureName, string value)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            SplitRequest? seen = null;
            var viewModel = new SplitDialogViewModel(
                SplitTranslations.Provider, "catalog", 1, "output", [Scd], "legacy-scd",
                (request, _, _) =>
                {
                    seen = request;
                    return Task.FromResult(new SplitResult([], 0));
                })
            { PartSize = value, PartSizeUnit = "KB" };

            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            Assert.True(viewModel.IsOutputStep);
            await viewModel.SplitCommand.ExecuteAsync(null);
            Assert.Equal(1536, seen!.MaxPartSizeBytes);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task SplitWithoutSynchronizationContextDeliversProgressInOrderBeforeCompletion()
    {
        using var workspace = new TestWorkspace();
        var updates = new ConcurrentQueue<(int Percent, int Thread)>();
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 2, workspace.Root, [Scd], "legacy-scd",
            (_, progress, _) =>
            {
                var producerThread = Environment.CurrentManagedThreadId;
                progress.Report(new SplitProgress(1, 2, 1, 2));
                Assert.Equal([(50, producerThread)], updates.ToArray());
                progress.Report(new SplitProgress(2, 2, 2, 2));
                Assert.Equal([(50, producerThread), (100, producerThread)], updates.ToArray());
                return Task.FromResult(new SplitResult([new SplitPart("a", 1, 1), new SplitPart("b", 1, 1)], 2));
            });
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SplitDialogViewModel.ProgressPercent))
            {
                updates.Enqueue((viewModel.ProgressPercent, Environment.CurrentManagedThreadId));
            }
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await Task.Run(() => viewModel.SplitCommand.ExecuteAsync(null));

        Assert.Empty(viewModel.ErrorText);
        Assert.Equal(100, viewModel.ProgressPercent);
        Assert.Equal([50, 100], updates.Select(update => update.Percent));
        Assert.Equal(viewModel.OutcomeMessage, viewModel.StatusText);
    }

    [Fact]
    public async Task PlanningShowsActivityUntilTheFirstPartIsReported()
    {
        var started = new TaskCompletionSource<IProgress<SplitProgress>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<SplitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 2, "output", [Scd], "legacy-scd",
            (_, progress, _) =>
            {
                started.SetResult(progress);
                return finish.Task;
            });

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        var run = viewModel.SplitCommand.ExecuteAsync(null);
        var progress = await started.Task;
        Assert.True(viewModel.IsProgressStep);
        Assert.False(viewModel.BackCommand.CanExecute(null));
        Assert.True(viewModel.IsPlanning);
        Assert.Contains("Preparing", viewModel.StatusText);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SplitDialogViewModel.ProgressPercent) && viewModel.ProgressPercent == 50)
            {
                reported.TrySetResult();
            }
        };
        progress.Report(new SplitProgress(1, 2, 1, 2));
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(viewModel.IsPlanning);
        Assert.Equal(50, viewModel.ProgressPercent);
        finish.SetResult(new SplitResult([], 2));
        await run;
        Assert.False(viewModel.IsPlanning);
    }

    [Fact]
    public async Task AnExistingPartFileFailsTheSplitAndKeepsTheOriginalFile()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        var sentinel = workspace.CreateFile("parts/part #1.scd", "[Disk]\nkept\n");
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, output, [Scd, Json], "legacy-scd",
            (_, _, _) => Task.FromException<SplitResult>(new SplitOutputConflictException(sentinel)))
        {
            EntriesPerPart = "5"
        };

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("already exists", viewModel.ErrorText);
        Assert.Equal("[Disk]\nkept\n", File.ReadAllText(sentinel));
        Assert.Equal(["part #1.scd"], Directory.GetFiles(output).Select(Path.GetFileName));
        Assert.Null(viewModel.OutcomeMessage);
    }

    [Fact]
    public async Task CancellingTheRunReportsThatNoPartsWereKept()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd",
            (_, _, _) => Task.FromException<SplitResult>(new OperationCanceledException()));

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("cancelled", viewModel.StatusText);
        Assert.Null(viewModel.OutcomeMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task AFailingRunReportsTheError()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 13, "output", [Scd, Json], "legacy-scd",
            (_, progress, _) =>
            {
                progress.Report(new SplitProgress(1, 3, 5, 13));
                return Task.FromException<SplitResult>(new InvalidOperationException("boom"));
            });

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsSummaryStep);
        Assert.False(viewModel.Succeeded);
        Assert.Equal("Files generated: 0", viewModel.GeneratedSummary);
        Assert.Equal("Planned files not generated: 3", viewModel.MissingSummary);
        Assert.Equal("boom", viewModel.ErrorText);
        Assert.Contains("boom", viewModel.FeedbackText);
        Assert.Contains("failed", viewModel.StatusText);
        Assert.Null(viewModel.OutcomeMessage);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.ShowNext);
        Assert.False(viewModel.NextCommand.CanExecute(null));
        Assert.False(viewModel.BackCommand.CanExecute(null));
        viewModel.BackCommand.Execute(null);
        Assert.True(viewModel.IsSummaryStep);
    }

    [Fact]
    public void AnEmptyCatalogDisablesTheSplitCommand()
    {
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "gamez", 0, "output", [Scd, Json], "legacy-scd", UnusedRunner);

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        Assert.False(viewModel.SplitCommand.CanExecute(null));
    }

    [Fact]
    public async Task WithoutAFormatTheSplitIsRefused()
    {
        var calls = 0;
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "gamez", 13, "output", [], string.Empty,
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new SplitResult([], 0));
            });

        viewModel.NextCommand.Execute(null);
        viewModel.NextCommand.Execute(null);
        await viewModel.SplitCommand.ExecuteAsync(null);

        Assert.Contains("No catalog save format", viewModel.ErrorText);
        Assert.Equal(0, calls);
    }

    private static Task<SplitResult> UnusedRunner(
        SplitRequest request, IProgress<SplitProgress> progress, CancellationToken cancellationToken) =>
        Task.FromResult(new SplitResult([], 0));
}
