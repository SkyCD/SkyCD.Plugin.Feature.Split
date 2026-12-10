using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkyCD.Plugin.Feature.Split;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.Plugin.Feature.Split.Views;
using SkyCD.TestSupport;
using SkyCD.UI.Localization;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitPickerLifecycleTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [AvaloniaFact]
    public async Task ReturningToTheSamePathDoesNotRevivePendingLookup()
    {
        using var workspace = new TestWorkspace();
        var original = workspace.CreateDirectory("original");
        var other = workspace.CreateDirectory("other");
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completeLookup = new TaskCompletionSource<IStorageFolder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var openCalls = 0;
        var disposed = false;
        var folder = CreateFolder(original, () => disposed = true);
        using var dialog = new PickerDialog(original,
            () =>
            {
                lookupStarted.TrySetResult();
                return completeLookup.Task;
            },
            () =>
            {
                openCalls++;
                return Task.FromResult<IReadOnlyList<IStorageFolder>>([]);
            });

        dialog.Browse();
        await lookupStarted.Task.WaitAsync(TestTimeout);
        dialog.ViewModel.OutputFolder = other;
        dialog.ViewModel.OutputFolder = original;
        completeLookup.SetResult(folder);
        await dialog.WaitForBrowseAsync();

        Assert.Equal(0, openCalls);
        Assert.True(disposed);
        Assert.Equal(original, dialog.ViewModel.OutputFolder);
        Assert.Empty(dialog.ViewModel.ErrorText);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADelayedFailureOnlyChangesValidationWhileRequestIsCurrent(bool leaveOutputStep)
    {
        using var workspace = new TestWorkspace();
        var original = workspace.CreateDirectory("original");
        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completePicker = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var folder = CreateFolder(original, static () => { });
        using var dialog = new PickerDialog(original, () => Task.FromResult<IStorageFolder?>(folder),
            () =>
            {
                pickerStarted.TrySetResult();
                return completePicker.Task;
            });

        dialog.Browse();
        await pickerStarted.Task.WaitAsync(TestTimeout);
        if (leaveOutputStep)
        {
            dialog.ViewModel.BackCommand.Execute(null);
            dialog.ViewModel.EntriesPerPart = "invalid";
            dialog.ViewModel.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }

        var priorError = dialog.ViewModel.ErrorText;
        var priorFocus = dialog.Window.FocusManager?.GetFocusedElement();
        completePicker.SetException(new IOException("The provider failed."));
        await dialog.WaitForBrowseAsync();

        Assert.Equal(original, dialog.ViewModel.OutputFolder);
        if (leaveOutputStep)
        {
            Assert.NotEmpty(priorError);
            Assert.Equal(priorError, dialog.ViewModel.ErrorText);
            Assert.Same(dialog.Editor.FindControl<TextBox>("EntriesInput"), priorFocus);
            Assert.Same(priorFocus, dialog.Window.FocusManager?.GetFocusedElement());
        }
        else
        {
            Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.FolderPickerUnavailable), dialog.ViewModel.ErrorText);
            Assert.Same(dialog.Editor.FindControl<TextBox>("OutputFolderInput"),
                dialog.Window.FocusManager?.GetFocusedElement());
        }
    }

    private static IStorageFolder CreateFolder(string path, Action onDispose)
    {
        var folder = DispatchProxy.Create<IStorageFolder, StorageProxy>();
        ((StorageProxy)(object)folder).Call = (method, _) => method.Name switch
        {
            "get_Path" => new Uri(path),
            "Dispose" => DisposeFolder(),
            _ => throw new NotSupportedException(method.Name)
        };
        return folder;

        object? DisposeFolder()
        {
            onDispose();
            return null;
        }
    }

    public class StorageProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Call(targetMethod!, args);
    }

    private sealed class PickerDialog : IDisposable
    {
        private const string LocalizationNamespace = "plugins.feature.split";
        private static readonly FieldInfo StorageProviderField = typeof(TopLevel)
            .GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly FieldInfo PickingField = typeof(SplitEditor)
            .GetField("isPickingFolder", BindingFlags.Instance | BindingFlags.NonPublic)!;

        private readonly LocalizationService localization = LocalizationService.Current;

        internal PickerDialog(string path, Func<Task<IStorageFolder?>> lookup,
            Func<Task<IReadOnlyList<IStorageFolder>>> open)
        {
            var provider = DispatchProxy.Create<IStorageProvider, StorageProxy>();
            ((StorageProxy)(object)provider).Call = (method, _) => method.Name switch
            {
                "get_CanPickFolder" => true,
                "TryGetFolderFromPathAsync" => lookup(),
                "OpenFolderPickerAsync" => open(),
                _ => throw new NotSupportedException(method.Name)
            };
            TranslationCatalogRegistration.Register(localization, LocalizationNamespace,
                TestTranslationRegistry.Collect(registry => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance, registry: registry)));
            ViewModel = new SplitDialogViewModel(SplitTranslations.Provider, "catalog", 1, path,
                [new SplitFormatOption("json", "JSON", "json", [".json"])], "json",
                (_, _, _) => throw new InvalidOperationException("The test does not write parts."));
            Editor = new SplitEditor { DataContext = ViewModel };
            Window = new Window { Width = 480, Height = 340, Content = Editor };
            StorageProviderField.SetValue(Window, provider);
            Window.Show();
            ViewModel.NextCommand.Execute(null);
            ViewModel.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }

        internal SplitDialogViewModel ViewModel { get; }
        internal SplitEditor Editor { get; }
        internal Window Window { get; }

        internal void Browse()
        {
            var browse = Editor.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && Equals(button.Content, localization.Get(UiKeys.Browse)));
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        internal async Task WaitForBrowseAsync()
        {
            var deadline = DateTime.UtcNow + TestTimeout;
            while (PickingField.GetValue(Editor) is true && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            Assert.False(PickingField.GetValue(Editor) is true);
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            Window.Close();
            localization.Unregister(LocalizationNamespace);
        }
    }
}
