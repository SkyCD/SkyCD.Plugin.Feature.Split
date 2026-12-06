using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Views;

/// <summary>
/// The split form, embedded in a host-owned window. The view runs the folder picker and closes that host
/// window; the view model owns the split options, validation and progress.
/// </summary>
public partial class SplitEditor : UserControl
{
    private SplitDialogViewModel? boundViewModel;
    private Window? hostWindow;
    private bool isPickingFolder;
    private long pickerGeneration;

    public SplitEditor()
    {
        InitializeComponent();
        SizeUnitPicker.DisplayMemberBinding = new MultiBinding
        {
            Bindings = { new Binding("."), TranslateExtension.CreateBinding(SplitKeys.Namespace, SplitKeys.Bytes) },
            Converter = new SizeUnitLabelConverter()
        };
        BindInputHelp(EntriesInput, nameof(SplitDialogViewModel.EntriesPerPart));
        BindInputHelp(SizeInput, nameof(SplitDialogViewModel.PartSize), SplitKeys.PartSizeHint);
        BindInputHelp(SizeUnitPicker, nameof(SplitDialogViewModel.PartSizeUnit));
        BindInputHelp(FormatPicker, nameof(SplitDialogViewModel.SelectedSplitFormat));
        BindInputHelp(OutputFolderInput, nameof(SplitDialogViewModel.OutputFolder));
        BindInputHelp(PatternInput, nameof(SplitDialogViewModel.FileNamePattern), SplitKeys.PatternHint);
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
            BrandColumn.IsVisible = !compact;
            OutputFolderFields.Classes.Set("stacked", compact);
            Grid.SetColumnSpan(OutputFolderInput, compact ? 2 : 1);
            Grid.SetColumnSpan(OutputFolderBrowse, compact ? 2 : 1);
            Grid.SetColumn(OutputFolderBrowse, compact ? 0 : 1);
            Grid.SetRow(OutputFolderBrowse, compact ? 1 : 0);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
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
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SplitDialogViewModel.IsOutputStep) or nameof(SplitDialogViewModel.IsBusy)
            or nameof(SplitDialogViewModel.OutputFolder))
        {
            pickerGeneration++;
        }

        if (e.PropertyName == nameof(SplitDialogViewModel.Page))
        {
            PageScroll.Offset = default;
            FeedbackScroll.Offset = default;
            Dispatcher.UIThread.Post(() =>
            {
                Control target = boundViewModel switch
                {
                    { IsWelcomeStep: true } => WelcomeHeading,
                    { IsLimitsStep: true } => EntriesInput,
                    { IsOutputStep: true } => FormatPicker,
                    { IsProgressStep: true } => ProgressHeading,
                    { RequiresCleanupAcknowledgment: true } => ResultMessage,
                    _ => SummaryHeading
                };
                target.Focus();
            }, DispatcherPriority.Loaded);
        }
    }

    private void FocusInvalidInput(string field) => Dispatcher.UIThread.Post(() =>
    {
        Control? input = field switch
        {
            nameof(SplitDialogViewModel.EntriesPerPart) => EntriesInput,
            nameof(SplitDialogViewModel.PartSize) => SizeInput,
            nameof(SplitDialogViewModel.PartSizeUnit) => SizeUnitPicker,
            nameof(SplitDialogViewModel.SelectedSplitFormat) => FormatPicker,
            nameof(SplitDialogViewModel.OutputFolder) => OutputFolderInput,
            nameof(SplitDialogViewModel.FileNamePattern) => PatternInput,
            _ => null
        };
        input?.Focus();
        input?.BringIntoView();
    }, DispatcherPriority.Loaded);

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
                            Title = SplitKeys.Text.Get(SplitKeys.OutputFolder),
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

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => CloseHostWindow();

    private void OnHostWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (boundViewModel is { IsBusy: true } viewModel)
        {
            e.Cancel = true;
            viewModel.CancelCommand.Execute(null);
        }
    }

    private void CloseHostWindow()
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Close();
        }
    }
}
