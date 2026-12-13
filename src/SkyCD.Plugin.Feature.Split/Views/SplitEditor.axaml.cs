using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.UI.Controls.Wizards;
using SkyCD.UI.Components.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Views;

/// <summary>
/// The split form, embedded in a host-owned window. The view runs the folder picker and closes that host
/// window; the view model owns the split options, validation and progress.
/// </summary>
public partial class SplitEditor : UserControl
{
    private readonly ScrollViewer feedbackPanel;
    private SplitDialogViewModel? boundViewModel;
    private Window? hostWindow;
    private bool isPickingFolder;
    private bool isNavigating;
    private long pickerGeneration;

    public SplitEditor()
    {
        InitializeComponent();
        // The wizard moves content in and out of its visual tree. Keep form bindings
        // active while detached, including field help after an execution failure.
        foreach (var page in Wizard.Pages)
        {
            page.Bind(DataContextProperty, new Binding(nameof(DataContext)) { Source = this });
            if (page.Content is Control content)
            {
                content.Bind(DataContextProperty, new Binding(nameof(DataContext)) { Source = this });
            }
        }
        feedbackPanel = (ScrollViewer)Resources["FeedbackPanel"]!;
        // Keep feedback below the scrolling form so it stays visible while focus
        // moves to an invalid field. The pinned WizardView owns the surrounding chrome.
        var pageScroll = Wizard.FindControl<ScrollViewer>("PageScroll")!;
        var body = (Grid)pageScroll.Parent!;
        body.RowDefinitions = new RowDefinitions("*,Auto");
        var artworkPanel = Wizard.FindControl<Border>("ArtPanel")!;
        var artwork = Wizard.FindControl<Image>("ArtImage")!;
        RenderOptions.SetBitmapInterpolationMode(artwork, BitmapInterpolationMode.HighQuality);
        artworkPanel.SizeChanged += (_, _) =>
        {
            if (artwork.Source is { Size.Width: > 0, Size.Height: > 0 } source && artworkPanel.Bounds.Height > 0)
            {
                artworkPanel.Width = Math.Min(artworkPanel.Bounds.Height * source.Size.Width / source.Size.Height,
                    Bounds.Width * 0.28);
            }
        };
        Grid.SetRowSpan(artworkPanel, 2);
        Grid.SetRow(feedbackPanel, 1);
        Grid.SetColumn(feedbackPanel, 1);
        body.Children.Add(feedbackPanel);

        Wizard.Navigating += OnWizardNavigating;
        Wizard.PageChanged += (_, _) => UpdateWizardPage();
        UpdateWizardPage();
        SizeUnitPicker.DisplayMemberBinding = new MultiBinding
        {
            Bindings = { new Binding("."), TranslateExtension.CreateBinding(SplitKeys.Namespace, SplitKeys.Bytes) },
            Converter = new SizeUnitLabelConverter()
        };
        SizeInput.Bind(AutomationProperties.HelpTextProperty, new MultiBinding
        {
            Bindings =
            {
                new Binding(nameof(SplitDialogViewModel.SizeValidationMessage)),
                TranslateExtension.CreateBinding(SplitKeys.Namespace, SplitKeys.PartSizeHint)
            },
            Converter = new LimitHelpConverter()
        });
        BindInputHelp(SizeUnitPicker, nameof(SplitDialogViewModel.PartSizeUnit));
        BindInputHelp(FormatPicker, nameof(SplitDialogViewModel.SelectedSplitFormat));
        PatternInput.Bind(AutomationProperties.HelpTextProperty, new MultiBinding
        {
            Bindings =
            {
                new Binding(nameof(SplitDialogViewModel.PatternValidationMessage)),
                TranslateExtension.CreateBinding(SplitKeys.Namespace, SplitKeys.PatternHint)
            },
            Converter = new LimitHelpConverter()
        });
    }

    private static void BindInputHelp(Control input, string field, string? hintKey = null)
    {
        var binding = new MultiBinding
        {
            Bindings = { new Binding(nameof(SplitDialogViewModel.FieldValidation)) },
            Converter = new InputHelpConverter(field)
        };
        if (hintKey is not null)
        {
            binding.Bindings.Add(TranslateExtension.CreateBinding(SplitKeys.Namespace, hintKey));
        }

        input.Bind(AutomationProperties.HelpTextProperty, binding);
    }

    private sealed class SizeUnitLabelConverter : IMultiValueConverter
    {
        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
        {
            var unit = values[0] as string;
            return unit == "Bytes" ? values[1] as string ?? unit : unit;
        }
    }

    private sealed class LimitHelpConverter : IMultiValueConverter
    {
        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
        {
            var error = values[0] as string;
            var hint = values[1] as string;
            return string.IsNullOrEmpty(error) ? hint : error + Environment.NewLine + hint;
        }
    }

    private sealed class InputHelpConverter(string field) : IMultiValueConverter
    {
        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
        {
            var hint = values.Count > 1 ? values[1] as string : null;
            if (values[0] is not ValueTuple<string, string> failure || failure.Item1 != field)
            {
                return hint;
            }

            return string.IsNullOrEmpty(hint) ? failure.Item2 : failure.Item2 + Environment.NewLine + hint;
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (this.TryFindResource("SkyWizardCompactWidth", out var resource) && resource is double compactWidth)
        {
            var compact = e.NewSize.Width < compactWidth;
            UpdateArtVisibility(e.NewSize.Width);
            OutputFolderPicker.BrowseBelow = compact;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateWizardPage();
        hostWindow = TopLevel.GetTopLevel(this) as Window;
        if (hostWindow is not null)
        {
            hostWindow.CanResize = false;
            hostWindow.CanMinimize = false;
            hostWindow.Closing += OnHostWindowClosing;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        pickerGeneration++;
        if (hostWindow is not null)
        {
            hostWindow.Closing -= OnHostWindowClosing;
            hostWindow = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ReferenceEquals(boundViewModel, DataContext))
        {
            return;
        }

        pickerGeneration++;

        if (boundViewModel is not null)
        {
            boundViewModel.ValidationFailed -= FocusInvalidInput;
            boundViewModel.PropertyChanged -= OnStepChanged;
        }

        boundViewModel = DataContext as SplitDialogViewModel;
        if (boundViewModel is not null)
        {
            boundViewModel.ValidationFailed += FocusInvalidInput;
            boundViewModel.PropertyChanged += OnStepChanged;
        }

        SyncWizardPage();
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SplitDialogViewModel.IsOutputStep) or nameof(SplitDialogViewModel.IsBusy)
            or nameof(SplitDialogViewModel.OutputFolder))
        {
            pickerGeneration++;
        }

        if (e.PropertyName == nameof(SplitDialogViewModel.Page) && !isNavigating)
        {
            SyncWizardPage();
        }
    }

    private void OnWizardNavigating(object? sender, WizardNavigatingEventArgs e)
    {
        if (boundViewModel is not { } viewModel)
        {
            e.Cancel = true;
            return;
        }

        if (viewModel.IsOutputStep && e.Direction == WizardNavigationDirection.Forward)
        {
            // A valid request enters Progress, then finishes on Summary. A validation
            // failure keeps Output current, so the view model drives this transition.
            e.Cancel = true;
            viewModel.SplitCommand.Execute(null);
            return;
        }

        var previousPage = viewModel.Page;
        isNavigating = true;
        try
        {
            var command = e.Direction == WizardNavigationDirection.Backward
                ? viewModel.BackCommand
                : viewModel.NextCommand;
            command.Execute(null);
        }
        finally
        {
            isNavigating = false;
        }

        e.Cancel = viewModel.Page == previousPage;
        e.TargetPage = PageFor(viewModel.Page);
    }

    private WizardPage PageFor(SplitDialogViewModel.WizardPage page) => page switch
    {
        SplitDialogViewModel.WizardPage.Limits => LimitsPage,
        SplitDialogViewModel.WizardPage.Output => OutputPage,
        SplitDialogViewModel.WizardPage.Progress => ProgressPage,
        SplitDialogViewModel.WizardPage.Summary => SummaryPage,
        _ => WelcomePage
    };

    private void SyncWizardPage()
    {
        var page = PageFor(boundViewModel?.Page ?? SplitDialogViewModel.WizardPage.Welcome);
        if (!ReferenceEquals(Wizard.CurrentPage, page))
        {
            Wizard.GoToPage(page);
        }
        else
        {
            UpdateWizardPage();
        }
    }

    private void UpdateArtVisibility(double width)
    {
        var compact = this.TryFindResource("SkyWizardCompactWidth", out var resource) &&
                      resource is double compactWidth && width < compactWidth;
        Wizard.FindControl<Border>("ArtPanel")!.IsVisible = !compact && Wizard.CurrentPage?.Image is not null;
    }

    private void UpdateWizardPage()
    {
        feedbackPanel.Offset = default;
        var summary = Wizard.CurrentPage == SummaryPage;
        var next = Wizard.FindControl<Button>("NextButton")!;
        next.IsEnabled = !summary && (Wizard.CurrentPage != OutputPage || boundViewModel?.EntryCount > 0);
        next.IsDefault = !summary && Wizard.CurrentPage != ProgressPage;
        if (summary)
        {
            Wizard.FindControl<Button>("BackButton")!.IsEnabled = false;
        }

        var cancel = Wizard.FindControl<Button>("CancelButton")!;
        cancel.Content = LocalizationService.Current.Get(summary ? UiKeys.Close : UiKeys.Cancel);
        cancel.IsDefault = summary;
        UpdateArtVisibility(Bounds.Width);
        Dispatcher.UIThread.Post(() =>
        {
            Control? target = boundViewModel switch
            {
                { IsWelcomeStep: true } => WelcomeHeading,
                { IsLimitsStep: true } => GetEntriesFocusTarget(),
                { IsOutputStep: true } => FormatPicker,
                { IsProgressStep: true } => ProgressPage.FindControl<TextBlock>("TitleHost"),
                { RequiresCleanupAcknowledgment: true } => ResultMessage,
                { IsSummaryStep: true } => SummaryHeading,
                _ => null
            };
            target?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void FocusInvalidInput(string field) => Dispatcher.UIThread.Post(() =>
    {
        if (field == nameof(SplitDialogViewModel.OutputFolder))
        {
            OutputFolderPicker.FocusPath();
            OutputFolderPicker.BringIntoView();
            return;
        }

        Control? input = field switch
        {
            nameof(SplitDialogViewModel.EntriesPerPart) => GetEntriesFocusTarget(),
            nameof(SplitDialogViewModel.PartSize) => SizeInput,
            nameof(SplitDialogViewModel.PartSizeUnit) => SizeUnitPicker,
            nameof(SplitDialogViewModel.SelectedSplitFormat) => FormatPicker,
            nameof(SplitDialogViewModel.FileNamePattern) => PatternInput,
            _ => null
        };
        input?.Focus();
        input?.BringIntoView();
    }, DispatcherPriority.Loaded);

    private Control GetEntriesFocusTarget()
    {
        EntriesInput.ApplyTemplate();
        return EntriesInput.GetVisualDescendants().FirstOrDefault(child => child is TextBox { Name: "PART_TextBox" })
            as Control ?? EntriesInput;
    }

    private async void OnBrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (isPickingFolder || DataContext is not SplitDialogViewModel viewModel)
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        var originalFolder = viewModel.OutputFolder;
        var generation = pickerGeneration;
        bool IsCurrent() => ReferenceEquals(hostWindow, topLevel) && topLevel is { IsVisible: true } &&
                            ReferenceEquals(DataContext, viewModel) && viewModel.IsOutputStep && !viewModel.IsBusy &&
                            viewModel.OutputFolder == originalFolder && generation == pickerGeneration;

        isPickingFolder = true;
        try
        {
            await viewModel.ChooseOutputFolderAsync(async () =>
            {
                try
                {
                    var picker = topLevel?.StorageProvider;
                    if (picker is null || !picker.CanPickFolder)
                    {
                        throw new InvalidOperationException("The folder picker is unavailable.");
                    }

                    var suggestedStartLocation = await SuggestedFolderLocator.FindAsync(originalFolder,
                        picker.TryGetFolderFromPathAsync);
                    try
                    {
                        if (!IsCurrent()) return (false, null);
                        var folders = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions
                        {
                            Title = viewModel.Translations.Get(SplitKeys.OutputFolder),
                            AllowMultiple = false,
                            SuggestedStartLocation = suggestedStartLocation
                        });
                        try
                        {
                            return folders.Count == 0 || !IsCurrent()
                                ? (false, null)
                                : (true, folders[0].TryGetLocalPath());
                        }
                        finally
                        {
                            foreach (var selectedFolder in folders)
                            {
                                if (!ReferenceEquals(selectedFolder, suggestedStartLocation)) selectedFolder.Dispose();
                            }
                        }
                    }
                    finally
                    {
                        suggestedStartLocation?.Dispose();
                    }
                }
                catch (Exception) when (!IsCurrent())
                {
                    return (false, null);
                }
            });
        }
        finally
        {
            isPickingFolder = false;
        }
    }

    private void OnHostWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (boundViewModel is { IsBusy: true } viewModel)
        {
            e.Cancel = true;
            viewModel.CancelCommand.Execute(null);
        }
    }
}
