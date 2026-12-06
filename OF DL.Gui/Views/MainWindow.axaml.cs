using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OF_DL.Gui.Helpers;
using OF_DL.Gui.ViewModels;
using OF_DL.Helpers;
using Serilog;

namespace OF_DL.Gui.Views;

public partial class MainWindow : Window
{
    private bool _hasInitialized;
    private bool _activityLogAutoScroll = true;
    private bool _activityLogUserInteracted;
    private bool _isActivityLogProgrammaticScroll;
    private ScrollViewer? _activityLogScrollViewer;
    private CancellationTokenSource? _copyToastCancellationTokenSource;
    public MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    public MainWindow()
    {
        InitializeComponent();
        Icon = WindowIconHelper.CreateDefaultIcon();

        // Start maximized if running in Docker
        if (EnvironmentHelper.IsRunningInDocker())
        {
            WindowState = WindowState.Maximized;
        }

        AddHandler(TextBox.PastingFromClipboardEvent,
            OnTextBoxPastingFromClipboard,
            RoutingStrategies.Bubble | RoutingStrategies.Direct,
            true);
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (_hasInitialized)
        {
            return;
        }

        _hasInitialized = true;
        InitializeActivityLogAutoScroll();

        if (DataContext is MainWindowViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.ActivityLog.CollectionChanged -= OnActivityLogCollectionChanged;
        }

        if (_activityLogScrollViewer != null)
        {
            _activityLogScrollViewer.ScrollChanged -= OnActivityLogScrollChanged;
        }

        ActivityLogListBox.PointerWheelChanged -= OnActivityLogPointerInteracted;
        ActivityLogListBox.PointerPressed -= OnActivityLogPointerInteracted;

        _copyToastCancellationTokenSource?.Cancel();
        _copyToastCancellationTokenSource?.Dispose();
        _copyToastCancellationTokenSource = null;
    }

    private async void OnBrowseFfmpegPathClick(object? sender, RoutedEventArgs e)
    {
        MainWindowViewModel? vm = ViewModel;
        if (vm == null)
        {
            return;
        }

        string? selectedPath = await PickFilePathAsync("Select FFmpeg executable");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        vm.SetFfmpegPath(selectedPath);
    }

    private async void OnBrowseFfprobePathClick(object? sender, RoutedEventArgs e)
    {
        MainWindowViewModel? vm = ViewModel;
        if (vm == null)
        {
            return;
        }

        string? selectedPath = await PickFilePathAsync("Select FFprobe executable");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        vm.SetFfprobePath(selectedPath);
    }

    private async void OnBrowseDownloadPathClick(object? sender, RoutedEventArgs e)
    {
        MainWindowViewModel? vm = ViewModel;
        if (vm == null)
        {
            return;
        }

        string? selectedPath = await PickFolderPathAsync("Select download folder");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        vm.SetDownloadPath(selectedPath);
    }

    private async void OnDocumentationClick(object? sender, RoutedEventArgs e) =>
        await OpenExternalLinkAsync(Constants.DocumentationUrl, ShowCopyToastAsync);

    private async void OnAuthLegacyMethodsClick(object? sender, RoutedEventArgs e) =>
        await OpenExternalLinkAsync(Constants.LegacyAuthDocumentationUrl, ShowCopyToastAsync);

    private void OnFaqClick(object? sender, RoutedEventArgs e)
    {
        FaqWindow faqWindow = new() { WindowStartupLocation = WindowStartupLocation.CenterOwner };
        faqWindow.Show(this);
    }

    private void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        AboutWindow aboutWindow = new(MainWindowViewModel.ProgramVersion, vm.FfmpegVersion, vm.FfprobeVersion)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        aboutWindow.Show(this);
    }

    private async Task ShowCopyToastAsync(string message)
    {
        if (_copyToastCancellationTokenSource != null)
        {
            await _copyToastCancellationTokenSource.CancelAsync();
            _copyToastCancellationTokenSource.Dispose();
        }

        CancellationTokenSource cancellationTokenSource = new();
        _copyToastCancellationTokenSource = cancellationTokenSource;

        CopyToastTextBlock.Text = message;
        CopyToastBorder.Opacity = 0;
        CopyToastBorder.IsVisible = true;
        CopyToastBorder.Opacity = 1;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        CopyToastBorder.Opacity = 0;

        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(180), cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cancellationTokenSource.IsCancellationRequested)
        {
            CopyToastBorder.IsVisible = false;
        }
    }

    private void OnModalOverlayClicked(object? sender, PointerPressedEventArgs e)
    {
        // Only handle clicks on the overlay itself (the Grid background)
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        // Execute cancel command on any open modal
        vm.CreatorConfigEditor.ModalViewModel.CancelCommand.Execute(null);
        vm.CancelSinglePostOrMessageCommand.Execute(null);
        vm.CancelDownloadSelectionWarningCommand.Execute(null);
        vm.CloseListSelectionWarningCommand.Execute(null);
        vm.CancelMissingCdmWarningCommand.Execute(null);
        vm.CancelShowScrapeSizeWarningCommand.Execute(null);
    }

    private void OnModalContentClicked(object? sender, PointerPressedEventArgs e) =>
        // Stop the event from bubbling up to the overlay
        e.Handled = true;

    private void InitializeActivityLogAutoScroll()
    {
        if (ViewModel != null)
        {
            ViewModel.ActivityLog.CollectionChanged -= OnActivityLogCollectionChanged;
            ViewModel.ActivityLog.CollectionChanged += OnActivityLogCollectionChanged;
        }

        _activityLogScrollViewer = ActivityLogListBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_activityLogScrollViewer != null)
        {
            _activityLogScrollViewer.ScrollChanged -= OnActivityLogScrollChanged;
            _activityLogScrollViewer.ScrollChanged += OnActivityLogScrollChanged;
        }

        ActivityLogListBox.PointerWheelChanged -= OnActivityLogPointerInteracted;
        ActivityLogListBox.PointerWheelChanged += OnActivityLogPointerInteracted;
        ActivityLogListBox.PointerPressed -= OnActivityLogPointerInteracted;
        ActivityLogListBox.PointerPressed += OnActivityLogPointerInteracted;
    }

    private void OnActivityLogCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_activityLogAutoScroll)
        {
            return;
        }

        Dispatcher.UIThread.Post(ScrollActivityLogToBottom);
    }

    private void OnActivityLogPointerInteracted(object? sender, PointerEventArgs e) =>
        _activityLogUserInteracted = true;

    private void OnActivityLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isActivityLogProgrammaticScroll || _activityLogScrollViewer == null || !_activityLogUserInteracted)
        {
            return;
        }

        _activityLogAutoScroll = IsAtBottom(_activityLogScrollViewer);
        _activityLogUserInteracted = false;
    }

    private void ScrollActivityLogToBottom()
    {
        if (ViewModel == null || ViewModel.ActivityLog.Count == 0)
        {
            return;
        }

        _isActivityLogProgrammaticScroll = true;
        try
        {
            ActivityLogListBox.ScrollIntoView(ViewModel.ActivityLog[^1]);
        }
        finally
        {
            _isActivityLogProgrammaticScroll = false;
        }
    }

    private static bool IsAtBottom(ScrollViewer scrollViewer, double tolerance = 2) =>
        scrollViewer.Offset.Y + scrollViewer.Viewport.Height >= scrollViewer.Extent.Height - tolerance;

    private async Task OpenExternalLinkAsync(string url, Func<string, Task>? dockerFeedbackAsync = null)
    {
        try
        {
            await WebLinkHelper.OpenOrCopyAsync(this, url, dockerFeedbackAsync: dockerFeedbackAsync);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to handle link click event. {ErrorMessage}", exception.Message);
        }
    }

    private void OnTextBoxPastingFromClipboard(object? sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (e.Source is not TextBox textBox || textBox.IsReadOnly || !textBox.IsEnabled)
        {
            Log.Warning(
                "Clipboard paste event skipped. Linux fallback requires an enabled editable TextBox. SourceType={SourceType}, IsReadOnly={IsReadOnly}, IsEnabled={IsEnabled}",
                e.Source?.GetType().FullName ?? "<null>",
                e.Source is TextBox sourceTextBox && sourceTextBox.IsReadOnly,
                e.Source is TextBox sourceTextBox2 && sourceTextBox2.IsEnabled);
            return;
        }

        Log.Debug(
            "Clipboard paste event received. TextBoxName={TextBoxName}, AcceptsReturn={AcceptsReturn}, ExistingTextLength={ExistingTextLength}",
            textBox.Name ?? "<unnamed>",
            textBox.AcceptsReturn,
            textBox.Text?.Length ?? 0);

        LinuxClipboardTextReader.ReadResult clipboardReadResult = LinuxClipboardTextReader.TryReadTextWithDiagnostics();
        if (!clipboardReadResult.HasText || string.IsNullOrEmpty(clipboardReadResult.Text))
        {
            Log.Warning("Linux clipboard fallback returned no text. Diagnostics={Diagnostics}",
                clipboardReadResult.Diagnostics);
            return;
        }

        e.Handled = true;
        textBox.SelectedText = clipboardReadResult.Text;

        Log.Debug(
            "Linux clipboard fallback paste applied. SourceCommand={SourceCommand}, InsertedTextLength={InsertedTextLength}, Diagnostics={Diagnostics}",
            clipboardReadResult.SourceCommand ?? "<unknown>",
            clipboardReadResult.Text.Length,
            clipboardReadResult.Diagnostics);

        _ = SyncAvaloniaClipboardAsync(clipboardReadResult.Text, clipboardReadResult.SourceCommand);
    }

    private async Task SyncAvaloniaClipboardAsync(string clipboardText, string? sourceCommand)
    {
        try
        {
            TopLevel? topLevel = GetTopLevel(this);
            if (topLevel?.Clipboard == null)
            {
                Log.Warning(
                    "Unable to sync fallback clipboard text into Avalonia clipboard because TopLevel clipboard is null. SourceCommand={SourceCommand}",
                    sourceCommand ?? "<unknown>");
                return;
            }

            await topLevel.Clipboard.SetTextAsync(clipboardText);

            Log.Debug(
                "Synced fallback clipboard text into Avalonia clipboard. SourceCommand={SourceCommand}, TextLength={TextLength}",
                sourceCommand ?? "<unknown>",
                clipboardText.Length);
        }
        catch (Exception exception)
        {
            Log.Warning(exception,
                "Failed to sync Linux clipboard fallback text into Avalonia clipboard. SourceCommand={SourceCommand}, TextLength={TextLength}",
                sourceCommand ?? "<unknown>",
                clipboardText.Length);
        }
    }

    private async Task<string?> PickFilePathAsync(string title)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel?.StorageProvider == null)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> selectedFiles = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        if (selectedFiles.Count == 0)
        {
            return null;
        }

        IStorageFile selectedFile = selectedFiles[0];
        string? localPath = selectedFile.TryGetLocalPath();
        return !string.IsNullOrWhiteSpace(localPath) ? localPath : selectedFile.Name;
    }

    private async Task<string?> PickFolderPathAsync(string title)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel?.StorageProvider == null)
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> selectedFolders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        if (selectedFolders.Count == 0)
        {
            return null;
        }

        IStorageFolder selectedFolder = selectedFolders[0];
        string? localPath = selectedFolder.TryGetLocalPath();
        return !string.IsNullOrWhiteSpace(localPath) ? localPath : selectedFolder.Name;
    }
}
