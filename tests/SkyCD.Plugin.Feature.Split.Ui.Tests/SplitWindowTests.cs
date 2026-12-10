using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkyCD.App;
using SkyCD.App.PluginHost;
using SkyCD.App.Views;
using SkyCD.Plugin.Feature.Split;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.Plugin.Feature.Split.Views;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Services;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Capabilities.Ui;
using SkyCD.TestSupport;
using SkyCD.UI.Controls.Wizards;
using SkyCD.UI.Dialogs;
using SkyCD.UI.Localization;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitWindowTests
{
    private static WizardView GetWizard(SplitEditor editor) => editor.FindControl<WizardView>("Wizard")!;

    private static void AssertStepArtwork(SplitEditor editor, string expectedStep)
    {
        editor.UpdateLayout();
        var column = GetWizard(editor).FindControl<Border>("ArtPanel")!;
        var navigation = GetWizard(editor).FindControl<Border>("NavigationBar")!;
        var artwork = Assert.Single(column.GetVisualDescendants().OfType<Image>(), image => image.IsEffectivelyVisible);

        var wizard = GetWizard(editor);
        Assert.Equal(expectedStep, wizard.CurrentStep);
        Assert.NotNull(artwork.Source);
        Assert.Same(wizard.CurrentPage!.Image, artwork.Source);
        Assert.Equal(wizard.Pages.Count, wizard.Pages.Select(page => page.Image).Distinct().Count());
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(artwork));
        Assert.False(artwork.IsHitTestVisible);
        var bottom = column.TranslatePoint(new Point(0, column.Bounds.Height), editor)!.Value.Y;
        var separator = navigation.TranslatePoint(default, editor)!.Value.Y;
        Assert.Equal(separator, bottom, 1);
    }

    [AvaloniaTheory]
    [InlineData("en", "Bytes")]
    [InlineData("lt", "Baitai")]
    public async Task SizeUnitMenuLocalizesBytesWithoutChangingTheByteLimit(string cultureName, string bytesLabel)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        SplitRequest? captured = null;
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", 12, workspace.Root,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (request, _, _) =>
            {
                captured = request;
                return Task.FromResult(new SplitResult([], 0));
            })
        {
            PartSize = "37"
        };
        var editor = new SplitEditor { DataContext = viewModel };
        var window = new Window { Width = 480, Height = 340, Content = editor };
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            window.Show();
            viewModel.NextCommand.Execute(null);
            var sizeUnitPicker = editor.FindControl<ComboBox>("SizeUnitPicker")!;
            sizeUnitPicker.IsDropDownOpen = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var labels = sizeUnitPicker.GetRealizedContainers().OfType<ComboBoxItem>()
                .Select(item => Assert.Single(item.GetVisualDescendants().OfType<TextBlock>()).Text);
            Assert.Equal([bytesLabel, "KB", "MB", "GB"], labels);

            sizeUnitPicker.SelectedIndex = 0;
            sizeUnitPicker.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Bytes", viewModel.PartSizeUnit);
            Assert.Contains(sizeUnitPicker.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == bytesLabel);
            viewModel.NextCommand.Execute(null);
            await viewModel.SplitCommand.ExecuteAsync(null);

            Assert.NotNull(captured);
            Assert.Equal(37L, captured.MaxPartSizeBytes);
        }
        finally
        {
            window.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("lt", false)]
    [InlineData("en", true)]
    [InlineData("lt", true)]
    public void SplitPresentsOlderReaderAdvisoriesWithoutClaimingTheWriterDropsData(
        string cultureName, bool includeActualLoss)
    {
        const string localizationNamespace = "plugins.feature.split";
        const string format = "Example format";
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var items = new List<FileFormatDataLossItem>
            {
                new(FileFormatDataLossCategories.Entries, "propertyNameOlderReaderCompatibility", 2),
                new(FileFormatDataLossCategories.Entries, "propertyNameOlderReaderCompatibilityUnchecked", 3)
            };
            if (includeActualLoss)
            {
                items.Add(new FileFormatDataLossItem(FileFormatDataLossCategories.Entries, FileFormatDataLossFields.Status, 4));
            }

            var split = SplitPlugin.BuildDataLossQuestion(
                new SplitDataLossPreview(format, items, 1), SplitTranslations.Provider);
            var intro = cultureName == "lt"
                ? "Prieš tęsdami peržiūrėkite formato „Example format“ įspėjimus."
                : "Review the warnings for Example format before continuing.";
            Assert.EndsWith(intro, split.Question);
            Assert.Contains(cultureName == "lt" ? "Atidarius dalį atskirai" : "opened independently", split.Question);

            var request = split;
            {
                var dialog = new QuestionDialog(request);
                Assert.Equal(request.Question, dialog.FindControl<TextBlock>("QuestionText")!.Text);
                Assert.Equal(QuestionButtons.SaveAnywayCancel, request.Buttons);
                var details = dialog.FindControl<ItemsControl>("DetailsList")!.Items.Cast<string>().ToArray();
                Assert.Equal(includeActualLoss ? 3 : 2, details.Length);
                Assert.Contains(cultureName == "lt" ? "gali sujungti" : "may merge", details[0]);
                Assert.Contains(cultureName == "lt" ? "Nepavyko iki galo įvertinti" : "could not be fully assessed", details[1]);
                if (includeActualLoss)
                {
                    Assert.Contains(cultureName == "lt" ? "Elementų būsenos" : "Item statuses", details[2]);
                }
            }
        }
        finally
        {
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", 3, false)]
    [InlineData("lt", 3, false)]
    [InlineData("en", 0, true)]
    [InlineData("lt", 0, true)]
    [InlineData("en", 3, true)]
    [InlineData("lt", 3, true)]
    public void SplitWarningDistinguishesHierarchyChangesFromFormatLoss(
        string cultureName, int promotedCount, bool hasFormatLoss)
    {
        const string localizationNamespace = "plugins.feature.split";
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var formatName = hasFormatLoss ? "Example format" : "SkyCD JSON";
            FileFormatDataLossItem[] losses = hasFormatLoss
                ? [new(FileFormatDataLossCategories.Entries, FileFormatDataLossFields.Status, 7)]
                : [];
            var request = SplitPlugin.BuildDataLossQuestion(
                new SplitDataLossPreview(formatName, losses, promotedCount), SplitTranslations.Provider);
            var dialog = new QuestionDialog(request);

            Assert.Equal(QuestionButtons.SaveAnywayCancel, request.Buttons);
            Assert.Equal(cultureName == "lt" ? "Peržiūrėkite skaidymo pakeitimus" : "Review Split changes", dialog.Title);
            var text = dialog.FindControl<TextBlock>("QuestionText")!.Text!;
            var hierarchyExplanation = cultureName == "lt" ? "Atidarius dalį atskirai" : "opened independently";
            var formatExplanation = cultureName == "lt" ? "negali išsaugoti" : "cannot store";
            Assert.Equal(promotedCount > 0, text.Contains(hierarchyExplanation, StringComparison.Ordinal));
            Assert.Equal(hasFormatLoss, text.Contains(formatExplanation, StringComparison.Ordinal));
            if (promotedCount > 0)
            {
                Assert.Contains("3", text, StringComparison.Ordinal);
            }

            if (hasFormatLoss)
            {
                Assert.Contains(formatName, text, StringComparison.Ordinal);
                Assert.Contains("7", Assert.Single(request.Details!), StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(formatName, text, StringComparison.Ordinal);
                Assert.Empty(request.Details!);
            }
        }
        finally
        {
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", "Details")]
    [InlineData("lt", "Išsami informacija")]
    public async Task SplitWarningDetailsCanBeReadWithTheKeyboardAndKeepCancelAsTheDefault(
        string cultureName, string detailsName)
    {
        const string localizationNamespace = "plugins.feature.split";
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        var owner = new Window();
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var losses = Enumerable.Range(1, 25).Select(index => new FileFormatDataLossItem(
                FileFormatDataLossCategories.Entries, $"Metadata field {index}", index)).ToArray();
            var request = SplitPlugin.BuildDataLossQuestion(
                new SplitDataLossPreview("Legacy SCD", losses, 0), SplitTranslations.Provider);
            Assert.Equal(25, request.Details!.Count);

            await InspectWarning(PhysicalKey.Escape);
            await InspectWarning(PhysicalKey.Enter);

            async Task InspectWarning(PhysicalKey dismissal)
            {
                var dialog = new QuestionDialog(request);
                var decision = dialog.ShowDialog<QuestionResult>(owner);
                Dispatcher.UIThread.RunJobs();

                var details = dialog.FindControl<ScrollViewer>("QuestionDetails")!;
                var buttons = dialog.FindControl<UniformGrid>("Actions")!.Children.OfType<Button>().ToArray();
                var cancel = Assert.Single(buttons, button => button.IsCancel && button.IsDefault);
                var save = Assert.Single(buttons, button => !button.IsCancel && !button.IsDefault);
                Assert.Equal(detailsName, ControlAutomationPeer.CreatePeerForElement(details).GetName());
                Assert.True(details.Extent.Height > details.Viewport.Height);
                Assert.True(cancel.Focus());

                Press(PhysicalKey.Tab);
                Assert.Same(details, dialog.FocusManager?.GetFocusedElement());
                Press(PhysicalKey.PageDown);
                Assert.True(details.Offset.Y > 0);
                Assert.False(decision.IsCompleted);

                Press(PhysicalKey.Tab);
                Assert.Same(save, dialog.FocusManager?.GetFocusedElement());
                if (dismissal == PhysicalKey.Enter)
                {
                    Press(PhysicalKey.Tab, RawInputModifiers.Shift);
                    Assert.Same(details, dialog.FocusManager?.GetFocusedElement());
                }

                dialog.KeyPressQwerty(dismissal, RawInputModifiers.None);
                Assert.Equal(QuestionResult.Cancel, await decision.WaitAsync(TimeSpan.FromSeconds(5)));

                void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    dialog.KeyPressQwerty(key, modifiers);
                    dialog.KeyReleaseQwerty(key, modifiers);
                    Dispatcher.UIThread.RunJobs();
                }
            }
        }
        finally
        {
            owner.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0, "en")]
    [InlineData(1.5, "en")]
    [InlineData(2.0, "lt")]
    public async Task WelcomeLimitsAndOutputKeepKeyboardNavigationInsideTheHostWindow(double scaling, string cultureName)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 12, workspace.CreateDirectory(new string('a', 100)),
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (_, _, _) => Task.FromResult(new SplitResult([], 0)))
        {
            EntriesPerPart = "invalid"
        };
        var editor = new SplitEditor { DataContext = viewModel };
        var owner = new Window();
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var host = new AvaloniaHostDialogService(() => owner);
            var showing = host.ShowAsync("Split", 480, 340, _ => editor);
            Dispatcher.UIThread.RunJobs();
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            window.SetRenderScaling(scaling);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(scaling, window.RenderScaling);
            var branding = GetWizard(editor).FindControl<Border>("ArtPanel")!;
            Assert.Equal(136, branding.Bounds.Width);
            AssertStepArtwork(editor, "Welcome");
            var cancel = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsCancel && button.IsEffectivelyVisible);
            var firstCancelPosition = cancel.TranslatePoint(default, window);
            var firstAction = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsDefault && button.IsEffectivelyVisible);
            Assert.Equal(localization.Get(UiKeys.Next), firstAction.Content);
            Assert.False(window.CanResize);
            Assert.True(viewModel.IsWelcomeStep);
            Assert.Contains("catalog", viewModel.WelcomeText);
            Assert.Contains("12", viewModel.WelcomeText);
            var welcomeBack = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "BackButton");
            Assert.False(welcomeBack.IsEnabled);
            Assert.True(firstAction.Focus());
            PressEnter(window);
            Assert.True(viewModel.IsLimitsStep);
            AssertStepArtwork(editor, "Limits");
            var entries = editor.FindControl<TextBox>("EntriesInput")!;
            var format = editor.FindControl<ComboBox>("FormatPicker")!;
            var size = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>(), control =>
                control.IsEffectivelyVisible && control != entries);
            var unit = Assert.Single(editor.GetVisualDescendants().OfType<ComboBox>(), control =>
                control.IsEffectivelyVisible);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(size)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(unit)));
            Assert.NotEqual(AutomationProperties.GetName(size), AutomationProperties.GetName(unit));

            Assert.True(firstAction.Focus());
            PressEnter(window);
            Assert.False(viewModel.IsOutputStep);
            Assert.Same(entries, window.FocusManager?.GetFocusedElement());
            Assert.Equal("invalid", entries.Text);
            Assert.NotEmpty(viewModel.ErrorText);
            var entriesPeer = ControlAutomationPeer.CreatePeerForElement(entries);
            Assert.Equal(viewModel.ErrorText, entriesPeer.GetHelpText());
            Assert.True(firstAction.Focus());
            PressEnter(window);
            Assert.Same(entries, window.FocusManager?.GetFocusedElement());
            Assert.Equal(viewModel.ErrorText, entriesPeer.GetHelpText());
            var error = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(), control =>
                control.IsEffectivelyVisible && control.Text == viewModel.ErrorText);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(error));
            AssertStepArtwork(editor, "Limits");

            entries.Text = "5";
            Assert.Empty(viewModel.ErrorText);
            Assert.True(string.IsNullOrEmpty(entriesPeer.GetHelpText()));
            size.Text = "invalid";
            PressEnter(window);
            Assert.False(viewModel.IsOutputStep);
            Assert.Same(size, window.FocusManager?.GetFocusedElement());
            Assert.Equal("invalid", size.Text);
            var sizePeer = ControlAutomationPeer.CreatePeerForElement(size);
            var sizeHint = SplitTranslations.Provider.Get(SplitKeys.PartSizeHint);
            Assert.Equal(viewModel.ErrorText + Environment.NewLine + sizeHint, sizePeer.GetHelpText());
            size.Text = string.Empty;
            Assert.Empty(viewModel.ErrorText);
            Assert.Equal(sizeHint, sizePeer.GetHelpText());
            PressEnter(window);
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewModel.IsOutputStep);
            AssertStepArtwork(editor, "Output");
            Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.Action), firstAction.Content);
            Assert.Same(format, window.FocusManager?.GetFocusedElement());
            Assert.Equal(firstCancelPosition, cancel.TranslatePoint(default, window));
            var visibleActions = editor.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible &&
                    (button.IsCancel || button.IsDefault || button.Name == "BackButton"))
                .ToArray();
            Assert.Equal(3, visibleActions.Length);
            foreach (var button in visibleActions)
            {
                var top = button.TranslatePoint(default, window)!.Value;
                var bottom = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                Assert.InRange(top.X, 0, bottom.X);
                Assert.InRange(top.Y, 0, bottom.Y);
                Assert.InRange(bottom.X, top.X, window.ClientSize.Width);
                Assert.InRange(bottom.Y, top.Y, window.ClientSize.Height);
            }

            var back = Assert.Single(visibleActions, button => button.Name == "BackButton");
            Assert.True(back.Focus());
            PressEnter(window);
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewModel.IsOutputStep);
            Assert.Same(entries, window.FocusManager?.GetFocusedElement());

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            owner.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", "generates an invalid file name", "full path is too long", "Choose another output folder or check its permissions")]
    [InlineData("lt", "sugeneruoja netinkamą failo pavadinimą", "kelias yra per ilgas", "Pasirinkite kitą išvesties aplanką arba patikrinkite jo teises")]
    public async Task GeneratedNamesAndFolderFailuresReportGuidanceInsideTheResultsArea(
        string cultureName, string invalidNameText, string longTargetText, string badFolderText)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        var blockedFolder = Path.Combine(workspace.CreateFile("block", "keep"), "parts");
        var planner = new SplitPlanner(new StagingFileFormats());
        CatalogRecord[] entries =
        [
            new("entry", "readme.txt", CatalogRecordKind.File) { Path = "/readme.txt", Size = 1 }
        ];
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));

            await AssertFailureAsync("{source}-{n}.json", "PatternInput", invalidNameText);
            Assert.Empty(Directory.GetFileSystemEntries(output));

            await AssertFailureAsync(new string('x', 5000) + "-{n}.json", "PatternInput", longTargetText);
            Assert.Empty(Directory.GetFileSystemEntries(output));

            await AssertFailureAsync("part-{n}.json", "OutputFolderInput", badFolderText, blockedFolder);
            Assert.Equal("keep", File.ReadAllText(Path.GetDirectoryName(blockedFolder)!));

            async Task AssertFailureAsync(string pattern, string fieldName, string expectedMessage, string? folder = null)
            {
                var viewModel = new SplitDialogViewModel(
                    SplitTranslations.Provider, "vol:1.json", entries.Length, folder ?? output,
                    [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
                    (request, progress, token) =>
                        planner.SplitAsync(entries, request, _ => Task.FromResult(true), progress, token))
                {
                    FileNamePattern = pattern
                };
                var editor = new SplitEditor { DataContext = viewModel };
                var window = new Window { Width = 480, Height = 340, Content = editor };
                window.Show();
                try
                {
                    viewModel.NextCommand.Execute(null);
                    viewModel.NextCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    var split = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                        button.IsEffectivelyVisible && button.Name == "NextButton");
                    Assert.True(split.Focus());
                    PressEnter(window);
                    var completion = viewModel.SplitCommand.ExecutionTask;
                    Assert.NotNull(completion);
                    await completion.WaitAsync(TimeSpan.FromSeconds(5));
                    Dispatcher.UIThread.RunJobs();

                    Assert.Contains(expectedMessage, viewModel.ErrorText, StringComparison.Ordinal);
                    Assert.True(viewModel.IsSummaryStep);
                    Assert.Equal(pattern, viewModel.FileNamePattern);
                    var field = editor.FindControl<TextBox>(fieldName)!;
                    Assert.StartsWith(viewModel.ErrorText,
                        ControlAutomationPeer.CreatePeerForElement(field).GetHelpText());
                    var counts = editor.FindControl<Border>("ResultCounts")!;
                    Assert.Contains(counts.GetVisualDescendants().OfType<SelectableTextBlock>(), block =>
                        block.IsEffectivelyVisible && block.Text == viewModel.FeedbackText);
                    Assert.False(viewModel.BackCommand.CanExecute(null));
                    Assert.False(viewModel.NextCommand.CanExecute(null));
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    private class StagingFileFormats : IFileFormatService
    {
        public IReadOnlyList<FileFormatDescriptor> WritableFormats => [];

        public IReadOnlyList<FileFormatDescriptor> ReadableFormats => [];

        public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => [];

        public string? DefaultWritingFormatId => "json";

        public string? DefaultExportFormatId => null;

        public IFileReader GetReader(string fileName) => throw new NotSupportedException();

        public IFileWriter GetWriter(string formatId) => new Writer(this, formatId);

        private sealed class Writer(StagingFileFormats formats, string formatId) : IFileWriter
        {
            public FileFormatDescriptor SupportedFormat { get; } =
                new(formatId, "JSON", [".json"], ["application/json"], false, true);

            public Task<long> WriteAsync(string destinationPath, IAsyncEnumerable<CatalogRecord> records,
                IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default) =>
                formats.WriteCatalogPartAsync(formatId, Path.GetFileName(destinationPath),
                    records, destinationPath, cancellationToken);
        }

        protected virtual async Task<long> WriteCatalogPartAsync(string formatId, string fileName,
            IAsyncEnumerable<CatalogRecord> records, string destinationPath, CancellationToken cancellationToken = default)
        {
            await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await target.WriteAsync(new byte[] { 1 }, cancellationToken);
            return target.Length;
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("lt")]
    public async Task ResizingTheHostedOutputStepKeepsEveryActionVisibleAndKeyboardReachable(string cultureName)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", 12, workspace.Root,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (_, _, _) => Task.FromResult(new SplitResult([], 0)));
        var editor = new SplitEditor { DataContext = viewModel };
        var owner = new Window();
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var host = new AvaloniaHostDialogService(() => owner);
            var showing = host.ShowAsync("Split", 480, 340, _ => editor);
            Dispatcher.UIThread.RunJobs();
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            var actions = editor.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)
                .ToArray();
            var back = Assert.Single(actions, button => button.Name == "BackButton");
            var split = Assert.Single(actions, button => button.Name == "NextButton");
            var cancel = Assert.Single(actions, button => button.IsCancel);

            foreach (var width in new[] { 480, 300, 280 })
            {
                window.Width = width;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(width, window.ClientSize.Width, 0);
                foreach (var button in new[] { back, split, cancel })
                {
                    var top = button.TranslatePoint(default, window)!.Value;
                    var bottom = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                    Assert.InRange(top.X, 0, bottom.X);
                    Assert.InRange(top.Y, 0, bottom.Y);
                    Assert.InRange(bottom.X, top.X, window.ClientSize.Width);
                    Assert.InRange(bottom.Y, top.Y, window.ClientSize.Height);
                }

                if (width == 480)
                {
                    Assert.True(Application.Current!.TryGetResource("SkyInsetLg", null, out var resource));
                    var inset = Assert.IsType<Thickness>(resource);
                    var cancelRight = cancel.TranslatePoint(new Point(cancel.Bounds.Width, 0), window)!.Value.X;
                    Assert.Equal(inset.Right, window.ClientSize.Width - cancelRight, 1);
                }
                else
                {
                    Assert.True(cancel.TranslatePoint(default, window)!.Value.Y >
                        back.TranslatePoint(default, window)!.Value.Y);
                }
            }

            Assert.True(back.Focus());
            Tab(RawInputModifiers.None);
            Assert.Same(split, window.FocusManager?.GetFocusedElement());
            Tab(RawInputModifiers.None);
            Assert.Same(cancel, window.FocusManager?.GetFocusedElement());
            Tab(RawInputModifiers.Shift);
            Assert.Same(split, window.FocusManager?.GetFocusedElement());
            Tab(RawInputModifiers.Shift);
            Assert.Same(back, window.FocusManager?.GetFocusedElement());
            PressEnter(window);
            Assert.False(viewModel.IsOutputStep);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await showing.WaitAsync(TimeSpan.FromSeconds(5));

            void Tab(RawInputModifiers modifiers)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            owner.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("lt")]
    public async Task HostedFormKeepsLabelsAndInputsUsableAtNarrowWidths(string cultureName)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 12, workspace.CreateDirectory(new string('a', 100)),
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (_, _, _) => Task.FromResult(new SplitResult([], 0)));
        var editor = new SplitEditor { DataContext = viewModel };
        var owner = new Window();
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var host = new AvaloniaHostDialogService(() => owner);
            var showing = host.ShowAsync("Split", 480, 340, _ => editor);
            Dispatcher.UIThread.RunJobs();
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            var brand = GetWizard(editor).FindControl<Border>("ArtPanel")!;
            var entries = editor.FindControl<TextBox>("EntriesInput")!;
            var size = editor.FindControl<TextBox>("SizeInput")!;
            var units = editor.FindControl<ComboBox>("SizeUnitPicker")!;
            var format = editor.FindControl<ComboBox>("FormatPicker")!;
            var folder = editor.FindControl<TextBox>("OutputFolderInput")!;
            var pattern = editor.FindControl<TextBox>("PatternInput")!;

            viewModel.NextCommand.Execute(null);
            foreach (var width in new[] { 480, 300, 280, 240, 480 })
            {
                window.Width = width;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(width, window.ClientSize.Width, 0);
                Assert.Equal(width == 480, brand.IsEffectivelyVisible);
                AssertField(entries, SplitKeys.EntriesPerPart);
                AssertField(size, SplitKeys.PartSize);
                Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.PartSizeUnit), AutomationProperties.GetName(units));
                AssertFitsHorizontally(units);

                viewModel.NextCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                var browse = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                    button.IsEffectivelyVisible && Equals(button.Content, localization.Get(UiKeys.Browse)));
                AssertField(format, SplitKeys.SavingFormat);
                AssertField(folder, SplitKeys.OutputFolder);
                AssertField(pattern, SplitKeys.FileNamePattern);
                AssertFitsHorizontally(browse);
                if (width != 480)
                {
                    var folderBottom = folder.TranslatePoint(new Point(0, folder.Bounds.Height), window)!.Value.Y;
                    var browseTop = browse.TranslatePoint(default, window)!.Value.Y;
                    Assert.True(browseTop >= folderBottom, "Browse should sit below the full-width folder field.");
                }

                if (width == 240)
                {
                    Assert.Same(format, window.FocusManager?.GetFocusedElement());
                    Tab();
                    Assert.Same(folder, window.FocusManager?.GetFocusedElement());
                    Tab();
                    Assert.Same(browse, window.FocusManager?.GetFocusedElement());
                    Tab();
                    Assert.Same(pattern, window.FocusManager?.GetFocusedElement());
                    pattern.Text = "bad.json";
                    await viewModel.SplitCommand.ExecuteAsync(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Same(pattern, window.FocusManager?.GetFocusedElement());
                    Assert.NotEmpty(viewModel.ErrorText);
                    Assert.StartsWith(viewModel.ErrorText, ControlAutomationPeer.CreatePeerForElement(pattern).GetHelpText());
                    AssertField(pattern, SplitKeys.FileNamePattern);
                    var error = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(), label =>
                        label.IsEffectivelyVisible && label.Text == viewModel.ErrorText);
                    AssertFitsHorizontally(error);
                    pattern.Text = "part #N.json";
                }

                viewModel.BackCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
            }

            window.Close();
            await showing.WaitAsync(TimeSpan.FromSeconds(5));

            void AssertField(Control control, string labelKey)
            {
                var name = SplitTranslations.Provider.Get(labelKey);
                Assert.Equal(name, AutomationProperties.GetName(control));
                Assert.True(control.Bounds.Width >= 80, $"Field '{name}' is only {control.Bounds.Width} pixels wide at {window.ClientSize.Width} pixels.");
                AssertFitsHorizontally(control);
                var label = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text == name);
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1, $"Label '{name}' overflows.");
                AssertFitsHorizontally(label);
            }

            void AssertFitsHorizontally(Control control)
            {
                Assert.True(control.IsEffectivelyVisible);
                var left = control.TranslatePoint(default, window)!.Value.X;
                var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
                Assert.InRange(left, 0, right);
                Assert.InRange(right, left, window.ClientSize.Width);
            }

            void Tab()
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            owner.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    private static void PressEnter(Window window)
    {
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        if (window.IsVisible)
        {
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        }

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task LithuanianOutputErrorsFocusTheFieldAndKeepLongFeedbackScrollable()
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var existingFile = workspace.CreateFile("catalog.json", "catalog");
        var conflictPath = Path.Combine(workspace.Root, new string('a', 500), "part 1.json");
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", 12, existingFile,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (_, _, _) => Task.FromException<SplitResult>(new SplitOutputConflictException(conflictPath)));
        var editor = new SplitEditor { DataContext = viewModel };
        var window = new Window { Width = 480, Height = 340, Content = editor };
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo("lt"));
            window.Show();
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var folder = editor.FindControl<TextBox>("OutputFolderInput")!;
            var pattern = editor.FindControl<TextBox>("PatternInput")!;
            var split = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "NextButton");

            Assert.True(split.Focus());
            PressEnter(window);
            Assert.Same(folder, window.FocusManager?.GetFocusedElement());
            Assert.Equal(existingFile, folder.Text);
            Assert.Contains("išvesties aplanko kelią", viewModel.ErrorText, StringComparison.Ordinal);
            var folderPeer = ControlAutomationPeer.CreatePeerForElement(folder);
            Assert.Equal(viewModel.ErrorText, folderPeer.GetHelpText());

            folder.Text = workspace.Root;
            Assert.Empty(viewModel.ErrorText);
            Assert.True(string.IsNullOrEmpty(folderPeer.GetHelpText()));
            pattern.Text = "bad.json";
            Assert.True(split.Focus());
            PressEnter(window);
            Assert.Same(pattern, window.FocusManager?.GetFocusedElement());
            Assert.Equal("bad.json", pattern.Text);
            Assert.Contains("Įveskite failo pavadinimą", viewModel.ErrorText, StringComparison.Ordinal);
            var patternPeer = ControlAutomationPeer.CreatePeerForElement(pattern);
            var patternHint = SplitTranslations.Provider.Get(SplitKeys.PatternHint);
            Assert.Equal(viewModel.ErrorText + Environment.NewLine + patternHint, patternPeer.GetHelpText());

            pattern.Text = "part {n}.json";
            Assert.Empty(viewModel.ErrorText);
            Assert.Equal(patternHint, patternPeer.GetHelpText());
            await viewModel.SplitCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Same(editor.FindControl<TextBlock>("SummaryHeading"), window.FocusManager?.GetFocusedElement());
            Assert.Contains("jau užimtas", viewModel.ErrorText, StringComparison.Ordinal);
            Assert.Contains(conflictPath, viewModel.ErrorText, StringComparison.Ordinal);
            var counts = editor.FindControl<Border>("ResultCounts")!;
            var message = editor.FindControl<SelectableTextBlock>("ResultMessage")!;
            Assert.True(message.IsEffectivelyVisible);
            Assert.Equal(viewModel.FeedbackText, message.Text);
            Assert.Same(counts, message.FindAncestorOfType<Border>());
            var messageScroll = message.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(messageScroll);
            Assert.True(messageScroll.Extent.Height > messageScroll.Viewport.Height);
            Assert.True(message.Focus());
            Assert.False(split.IsEnabled);
            Assert.False(viewModel.BackCommand.CanExecute(null));
            Assert.False(viewModel.NextCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", true, "Split could not remove these files:", "Split cancelled.")]
    [InlineData("lt", true, "Nepavyko pašalinti šių skaidymo failų:", "Skaidymas atšauktas.")]
    [InlineData("en", false, "Split could not remove these files:", "Split failed.")]
    [InlineData("lt", false, "Nepavyko pašalinti šių skaidymo failų:", "Skaidymas nepavyko.")]
    public async Task FailedCleanupShowsOnlyRemainingFilesAndPreservesTheOriginalFailure(
        string cultureName, bool cancel, string warning, string status)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        var unrelated = workspace.CreateFile(Path.Combine("parts", "keep.txt"), "keep");
        var firstPart = Path.Combine(output, "part #1.json");
        var secondPart = Path.Combine(output, "part #2.json");
        var writerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerFailure = new InvalidOperationException("The writer could not finish this part.");
        var deletionFailure = new IOException("The file is locked.");
        var planner = new SplitPlanner(
            new CleanupTestExportSnapshot(writerStarted, releaseWriter.Task, writerFailure), path =>
            {
                if (Path.GetFileName(path) == "part #3.json")
                {
                    throw deletionFailure;
                }

                File.Delete(path);
            });
        var entries = Enumerable.Range(1, 3).Select(index => new CatalogRecord(
            index.ToString(CultureInfo.InvariantCulture), $"file{index}", CatalogRecordKind.File)
        {
            Path = $"/file{index}",
            Size = 1
        }).ToArray();
        SplitCleanupException? observed = null;
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", entries.Length, output,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            async (request, progress, token) =>
            {
                try
                {
                    return await planner.SplitAsync(entries, request, _ => Task.FromResult(true), progress, token);
                }
                catch (SplitCleanupException exception)
                {
                    observed = exception;
                    throw;
                }
            })
        {
            EntriesPerPart = "1"
        };
        var editor = new SplitEditor { DataContext = viewModel };
        var window = new Window { Width = 480, Height = 340, Content = editor };
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            window.Show();
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            var run = viewModel.SplitCommand.ExecuteAsync(null);
            string stagingPath;
            try
            {
                await writerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                stagingPath = Path.Combine(Assert.Single(Directory.GetDirectories(output)), "part #3.json");
                Assert.True(File.Exists(stagingPath));
                Assert.False(File.Exists(firstPart));
                Assert.False(File.Exists(secondPart));
                if (cancel)
                {
                    window.Close();
                    Assert.True(window.IsVisible);
                }
            }
            finally
            {
                releaseWriter.TrySetResult();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
            }

            var failure = Assert.IsType<SplitCleanupException>(observed);
            if (cancel)
            {
                Assert.IsAssignableFrom<OperationCanceledException>(failure.OriginalFailure);
                Assert.DoesNotContain(writerFailure.Message, viewModel.ErrorText);
            }
            else
            {
                Assert.Same(writerFailure, failure.OriginalFailure);
                Assert.Contains(writerFailure.Message, viewModel.ErrorText);
            }

            Assert.Equal(status, viewModel.StatusText);
            Assert.Equal([stagingPath], failure.Failures.Select(item => item.Path));
            Assert.All(failure.Failures, item => Assert.Same(deletionFailure, item.Error));
            Assert.Contains(warning, viewModel.CleanupWarning);
            Assert.Contains(stagingPath, viewModel.CleanupWarning);
            Assert.DoesNotContain(firstPart, viewModel.CleanupWarning);
            Assert.DoesNotContain(secondPart, viewModel.CleanupWarning);
            Assert.DoesNotContain(unrelated, viewModel.CleanupWarning);
            Assert.Empty(failure.PublishedPaths);
            Assert.Equal([unrelated], Directory.GetFiles(output));
            Assert.Equal([stagingPath], Directory.GetFiles(Path.GetDirectoryName(stagingPath)!));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(editor.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.IsEffectivelyVisible && block.Text == viewModel.FeedbackText);
        }
        finally
        {
            window.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", "Split failed.", "full path is too long", "Split published these part files before stopping:")]
    [InlineData("lt", "Skaidymas nepavyko.", "kelias yra per ilgas", "Iki sustabdymo skaidymas paskelbė šiuos dalių failus:")]
    public async Task TargetLengthFailureShowsPublishedPartsInsideTheResultsArea(
        string cultureName, string status, string targetGuidance, string cleanupWarning)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory(Path.Combine("parts",
            Path.Combine(Enumerable.Repeat(new string('p', 92), 6).ToArray())));
        var firstPart = Path.Combine(output, "part #1.json");
        var secondPart = Path.Combine(output, "part #2.json");
        var targetFailure = new PathTooLongException("The destination exceeds the volume limit.");
        var planner = new SplitPlanner(new StagingFileFormats(), File.Delete, (source, target) =>
        {
            if (target == secondPart)
            {
                Assert.True(File.Exists(firstPart));
                Assert.True(File.Exists(source));
                throw targetFailure;
            }

            File.Move(source, target);
        });
        var entries = Enumerable.Range(1, 2).Select(index => new CatalogRecord(
            index.ToString(CultureInfo.InvariantCulture), $"file{index}", CatalogRecordKind.File)
        {
            Path = $"/file{index}",
            Size = 1
        }).ToArray();
        SplitCleanupException? observed = null;
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", entries.Length, output,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            async (request, progress, token) =>
            {
                try
                {
                    return await planner.SplitAsync(entries, request, _ => Task.FromResult(true), progress, token);
                }
                catch (SplitCleanupException exception)
                {
                    observed = exception;
                    throw;
                }
            })
        {
            EntriesPerPart = "1"
        };
        var editor = new SplitEditor { DataContext = viewModel };
        var theme = cultureName == "lt" ? ThemeVariant.Dark : ThemeVariant.Light;
        var window = new Window { Width = 480, Height = 340, Content = editor, RequestedThemeVariant = theme };
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            window.Show();
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var split = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "NextButton");
            Assert.True(split.Focus());
            PressEnter(window);
            var completion = viewModel.SplitCommand.ExecutionTask;
            Assert.NotNull(completion);
            await completion.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            var cleanup = Assert.IsType<SplitCleanupException>(observed);
            var original = Assert.IsType<SplitTargetPathTooLongException>(cleanup.OriginalFailure);
            Assert.Same(targetFailure, original.InnerException);
            Assert.Empty(cleanup.Failures);
            Assert.Equal(firstPart, Assert.Single(cleanup.PublishedPaths));
            Assert.Equal(firstPart, Assert.Single(Directory.GetFiles(output)));
            Assert.Equal(status, viewModel.StatusText);
            Assert.Contains(targetGuidance, viewModel.ErrorText);
            Assert.Contains(cleanupWarning, viewModel.CleanupWarning);
            Assert.Contains(firstPart, viewModel.CleanupWarning);
            Assert.True(viewModel.IsSummaryStep);
            Assert.Equal(SplitTranslations.Provider.Format(SplitKeys.GeneratedCount, 1), viewModel.GeneratedSummary);
            Assert.Equal(SplitTranslations.Provider.Format(SplitKeys.MissingCount, 1), viewModel.MissingSummary);
            var back = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "BackButton");
            var next = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "NextButton");
            Assert.False(back.IsEnabled);
            Assert.False(next.IsEnabled);

            var close = GetWizard(editor).FindControl<Button>("CancelButton")!;
            Assert.True(close.IsEffectivelyVisible);
            Assert.True(close.IsEnabled);
            Assert.True(close.IsDefault);

            var counts = editor.FindControl<Border>("ResultCounts")!;
            Assert.DoesNotContain("success", counts.Classes);
            var message = editor.FindControl<SelectableTextBlock>("ResultMessage")!;
            Assert.Same(counts, message.FindAncestorOfType<Border>());
            Assert.Equal(viewModel.FeedbackText, message.Text);
            Assert.Contains(targetGuidance, message.Text);
            Assert.Contains(firstPart, message.Text);
            Assert.Same(message, window.FocusManager?.GetFocusedElement());

            var pattern = editor.FindControl<TextBox>("PatternInput")!;
            var patternHint = SplitTranslations.Provider.Get(SplitKeys.PatternHint);
            Assert.Equal(viewModel.ErrorText + Environment.NewLine + patternHint,
                ControlAutomationPeer.CreatePeerForElement(pattern).GetHelpText());
            var feedbackRegionName = cultureName == "lt" ? "Skaidymo informacija" : "Split feedback";
            Assert.Equal(feedbackRegionName, AutomationProperties.GetName(message));
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(message));

            var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
            var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
            await AssertFeedbackCanBeCopiedAsync(viewModel.FeedbackText);

            window.Width = 240;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(240, window.ClientSize.Width, 0);
            var pageScroll = message.FindAncestorOfType<ScrollViewer>()!;
            Assert.True(message.Focus());
            Dispatcher.UIThread.RunJobs();
            var priorOffset = pageScroll.Offset.Y;
            PressKey(PhysicalKey.PageDown, RawInputModifiers.None);
            Assert.True(pageScroll.Offset.Y > priorOffset);
            foreach (var control in new Control[] { pageScroll, close })
            {
                var top = control.TranslatePoint(default, window)!.Value;
                var bottom = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
                Assert.InRange(top.Y, 0, bottom.Y);
                Assert.InRange(bottom.Y, top.Y + 1, window.ClientSize.Height);
            }

            PressKey(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Same(close, window.FocusManager?.GetFocusedElement());
            Assert.Equal(cultureName == "lt" ? "Uždaryti" : "Close", close.Content);
            if (cultureName == "lt")
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs();
            }
            else
            {
                PressEnter(window);
            }

            Assert.False(window.IsVisible);

            async Task AssertFeedbackCanBeCopiedAsync(string expected)
            {
                PressKey(PhysicalKey.A, GetShortcutModifier(hotkeys.SelectAll[0]));
                Assert.Equal(expected, message.SelectedText);
                Assert.Equal(theme, message.ActualThemeVariant);
                var selectionForeground = Assert.IsAssignableFrom<ISolidColorBrush>(message.SelectionForegroundBrush);
                var selectionBackground = Assert.IsAssignableFrom<ISolidColorBrush>(message.SelectionBrush);
                Assert.Equal(byte.MaxValue, selectionForeground.Color.A);
                Assert.Equal(byte.MaxValue, selectionBackground.Color.A);
                Assert.Equal(1d, selectionForeground.Opacity);
                Assert.Equal(1d, selectionBackground.Opacity);
                var foregroundLuminance = RelativeLuminance(selectionForeground.Color);
                var backgroundLuminance = RelativeLuminance(selectionBackground.Color);
                var contrast = (Math.Max(foregroundLuminance, backgroundLuminance) + 0.05)
                    / (Math.Min(foregroundLuminance, backgroundLuminance) + 0.05);
                Assert.True(contrast >= 4.5, $"Selected feedback contrast in {theme} was {contrast:F2}:1.");
                var priorClipboardText = await clipboard.TryGetTextAsync();
                try
                {
                    PressKey(PhysicalKey.C, GetShortcutModifier(hotkeys.Copy[0]));
                    Assert.Equal(expected, await clipboard.TryGetTextAsync());
                }
                finally
                {
                    await clipboard.SetTextAsync(priorClipboardText);
                }
            }

            void PressKey(PhysicalKey key, RawInputModifiers modifiers)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Dispatcher.UIThread.RunJobs();
            }

            static RawInputModifiers GetShortcutModifier(KeyGesture gesture) =>
                gesture.KeyModifiers.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : RawInputModifiers.Control;
        }
        finally
        {
            window.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    private sealed class CleanupTestExportSnapshot(TaskCompletionSource started, Task release, Exception writerFailure)
        : StagingFileFormats
    {
        private int parts;

        protected override async Task<long> WriteCatalogPartAsync(string formatId, string fileName,
            IAsyncEnumerable<CatalogRecord> records, string destinationPath, CancellationToken cancellationToken = default)
        {
            var length = await base.WriteCatalogPartAsync(formatId, fileName, records, destinationPath, cancellationToken);
            if (++parts == 3)
            {
                started.SetResult();
                await release;
                cancellationToken.ThrowIfCancellationRequested();
                throw writerFailure;
            }

            return length;
        }
    }

    [AvaloniaTheory]
    [InlineData("en", "Writing parts (0 of 1 complete)…", "Cancelling split…", "Split cancelled.")]
    [InlineData("lt", "Įrašomos dalys (baigta 0 iš 1)…", "Skaidymas atšaukiamas…", "Skaidymas atšauktas.")]
    public async Task FirstPartShowsWritingAndCancellationUntilTheStagedFileIsRemoved(
        string cultureName, string writingText, string cancellingText, string cancelledText)
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var output = workspace.CreateDirectory("parts");
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planner = new SplitPlanner(new GatedFileFormats(started, releaseWriter.Task));
        CatalogRecord[] entries =
        [
            new("entry", "readme.txt", CatalogRecordKind.File) { Path = "/readme.txt", Size = 1 }
        ];
        IProgress<SplitProgress>? runProgress = null;
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", entries.Length, output,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (request, progress, token) =>
            {
                runProgress = progress;
                return planner.SplitAsync(entries, request, _ => Task.FromResult(true), progress, token);
            });
        var editor = new SplitEditor { DataContext = viewModel };
        var owner = new Window();
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var host = new AvaloniaHostDialogService(() => owner);
            var showing = host.ShowAsync("Split", 480, 340, _ => editor);
            Dispatcher.UIThread.RunJobs();
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            window.RequestedThemeVariant = cultureName == "lt" ? ThemeVariant.Dark : ThemeVariant.Light;
            var brand = GetWizard(editor).FindControl<Border>("ArtPanel")!;
            var gradient = Assert.IsType<LinearGradientBrush>(brand.Background);
            Assert.All(gradient.GradientStops, stop => Assert.Equal(byte.MaxValue, stop.Color.A));
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            var run = viewModel.SplitCommand.ExecuteAsync(null);
            try
            {
                var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();

                var bar = Assert.Single(editor.GetVisualDescendants().OfType<ProgressBar>());
                Assert.True(bar.IsEffectivelyVisible);
                AssertStepArtwork(editor, "Progress");
                Assert.IsType<WizardProgressPage>(GetWizard(editor).CurrentPage);
                Assert.False(GetWizard(editor).FindControl<Button>("BackButton")!.IsEffectivelyVisible);
                Assert.False(GetWizard(editor).FindControl<Button>("NextButton")!.IsEffectivelyVisible);
                Assert.False(bar.IsIndeterminate);
                Assert.Equal(0, bar.Value);
                var status = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsEffectivelyVisible && block.Text == writingText);
                Assert.Equal("part #1.json",
                    Path.GetFileName(Assert.Single(Directory.GetFiles(Assert.Single(Directory.GetDirectories(output))))));

                window.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.True(token.IsCancellationRequested);
                Assert.True(window.IsVisible);
                Assert.True(viewModel.IsBusy);
                Assert.Equal(cancellingText, status.Text);

                runProgress!.Report(new SplitProgress(1, 1, 1, 1));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(cancellingText, status.Text);
                Assert.Equal(0, bar.Value);
            }
            finally
            {
                releaseWriter.TrySetResult();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
            }

            Assert.False(viewModel.IsBusy);
            Assert.StartsWith(cancelledText, viewModel.StatusText);
            Assert.Empty(Directory.GetFileSystemEntries(output));
            Assert.True(window.IsVisible);
            var counts = editor.FindControl<Border>("ResultCounts")!;
            Assert.True(counts.IsEffectivelyVisible);
            Assert.DoesNotContain("success", counts.Classes);
            Assert.Contains(counts.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.IsEffectivelyVisible && block.Text == SplitTranslations.Provider.Format(SplitKeys.MissingCount, 1));
            AssertStepArtwork(editor, "Summary");
            var back = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "BackButton");
            var next = Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && button.Name == "NextButton");
            Assert.False(back.IsEnabled);
            Assert.False(next.IsEnabled);
            PressEnter(window);
            await showing.WaitAsync(TimeSpan.FromSeconds(5));

            // The results step is terminal, so a successful run starts from a fresh wizard.
            var success = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", entries.Length, output,
                [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
                (request, progress, token) =>
                    planner.SplitAsync(entries, request, _ => Task.FromResult(true), progress, token));
            var successEditor = new SplitEditor { DataContext = success };
            var successWindow = new Window { Width = 480, Height = 340, Content = successEditor };
            try
            {
                successWindow.Show();
                success.NextCommand.Execute(null);
                success.NextCommand.Execute(null);
                await success.SplitCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();

                Assert.True(successWindow.IsVisible);
                Assert.True(success.IsSummaryStep);
                AssertStepArtwork(successEditor, "Summary");
                var successCounts = successEditor.FindControl<Border>("ResultCounts")!;
                Assert.Contains("success", successCounts.Classes);
                Assert.Contains(successCounts.GetVisualDescendants().OfType<TextBlock>(), block =>
                    block.IsEffectivelyVisible && block.Text == SplitTranslations.Provider.Format(SplitKeys.GeneratedCount, 1));
                Assert.Empty(success.MissingSummary);
                Assert.Single(Directory.GetFiles(output));
                var close = GetWizard(successEditor).FindControl<Button>("CancelButton")!;
                Assert.True(close.IsDefault);
                Assert.True(close.Focus());
                PressEnter(successWindow);
                Assert.False(successWindow.IsVisible);
            }
            finally
            {
                successWindow.Close();
            }
        }
        finally
        {
            owner.Close();
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
        }
    }

    private sealed class GatedFileFormats(TaskCompletionSource<CancellationToken> started, Task release)
        : StagingFileFormats
    {
        protected override async Task<long> WriteCatalogPartAsync(string formatId, string fileName,
            IAsyncEnumerable<CatalogRecord> records, string destinationPath, CancellationToken cancellationToken = default)
        {
            var length = await base.WriteCatalogPartAsync(formatId, fileName, records, destinationPath, cancellationToken);
            started.TrySetResult(cancellationToken);
            await release;
            cancellationToken.ThrowIfCancellationRequested();
            return length;
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheBusyWindowCancelsAndKeepsItOpenUntilCleanupFinishes()
    {
        using var workspace = new TestWorkspace();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new SplitDialogViewModel(
            SplitTranslations.Provider, "catalog", 1, workspace.CreateDirectory("parts"),
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            async (_, _, cancellationToken) =>
            {
                started.SetResult(cancellationToken);
                await finishCleanup.Task;
                cancellationToken.ThrowIfCancellationRequested();
                return new SplitResult([], 0);
            });
        var editor = new SplitEditor { DataContext = viewModel };
        var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.AttachedToVisualTree += (_, _) => attached.TrySetResult();
        var owner = new Window();
        owner.Show();
        try
        {
            var host = new AvaloniaHostDialogService(() => owner);
            var dialog = host.ShowAsync("Split", 600, 400, _ => editor);
            await attached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            var split = viewModel.SplitCommand.ExecuteAsync(null);
            try
            {
                var cancellationToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

                window.Close();

                Assert.True(cancellationToken.IsCancellationRequested);
                Assert.True(window.IsVisible);
                Assert.False(dialog.IsCompleted);
            }
            finally
            {
                finishCleanup.SetResult();
                await split;
            }

            Assert.False(viewModel.IsBusy);
            Assert.True(window.IsVisible);
            window.Close();
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task HostWindowDisablesMinimizeFromWelcomeThroughTheResultsStep()
    {
        const string localizationNamespace = "plugins.feature.split";
        using var workspace = new TestWorkspace();
        var viewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", 12, workspace.Root,
            [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
            (_, _, _) => Task.FromResult(new SplitResult([], 0)));
        var editor = new SplitEditor { DataContext = viewModel };
        var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.AttachedToVisualTree += (_, _) => attached.TrySetResult();
        var owner = new Window();
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        TranslationCatalogRegistration.Register(localization, localizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
        owner.Show();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo("en"));
            var host = new AvaloniaHostDialogService(() => owner);
            var showing = host.ShowAsync("Split", 480, 340, _ => editor);
            await attached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewModel.IsWelcomeStep);
            Assert.False(window.CanMinimize);
            Assert.False(window.CanResize);

            viewModel.NextCommand.Execute(null);
            viewModel.NextCommand.Execute(null);
            await viewModel.SplitCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            Assert.True(viewModel.IsSummaryStep);
            Assert.Same(window, TopLevel.GetTopLevel(editor));
            Assert.False(window.CanMinimize);
            Assert.False(window.CanResize);

            var dismiss = GetWizard(editor).FindControl<Button>("CancelButton")!;
            Assert.True(dismiss.IsDefault);
            Assert.True(dismiss.IsCancel);
            Assert.True(dismiss.Focus());
            PressEnter(window);
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            localization.SetCulture(previousCulture);
            localization.Unregister(localizationNamespace);
            owner.Close();
        }
    }
}
