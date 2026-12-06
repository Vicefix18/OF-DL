using Avalonia.Controls;
using Avalonia.Interactivity;
using OF_DL.Gui.Helpers;
using Serilog;

namespace OF_DL.Gui.Views;

public partial class AboutWindow : Window
{
    private const string UnknownValue = "Unknown";
    private const string UnknownToolVersion = "Not detected";

    public string ProgramVersion { get; }
    public string FfmpegVersion { get; }
    public string FfprobeVersion { get; }

    public string SourceCodeUrl { get; } = OF_DL.Helpers.Constants.ProjectUrl;
    public string FfmpegLicenseUrl { get; } = "https://ffmpeg.org/legal.html";
    public string FfprobeLicenseUrl { get; } = "https://ffmpeg.org/legal.html";

    public AboutWindow()
        : this(UnknownValue, UnknownToolVersion, UnknownToolVersion)
    {
    }

    public AboutWindow(
        string programVersion,
        string ffmpegVersion,
        string ffprobeVersion)
    {
        ProgramVersion = programVersion;
        FfmpegVersion = ffmpegVersion;
        FfprobeVersion = ffprobeVersion;

        InitializeComponent();
        Icon = WindowIconHelper.CreateDefaultIcon();
        DataContext = this;
    }

    private async void OnOpenSourceCodeClick(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync(SourceCodeUrl, sender);

    private async void OnOpenFfmpegLicenseClick(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync(FfmpegLicenseUrl, sender);

    private async void OnOpenFfprobeLicenseClick(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync(FfprobeLicenseUrl, sender);

    private async Task OpenLinkAsync(string url, object? sender)
    {
        try
        {
            await WebLinkHelper.OpenOrCopyAsync(this, url, sender as Control);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to handle link click event. {ErrorMessage}", exception.Message);
        }
    }
}
