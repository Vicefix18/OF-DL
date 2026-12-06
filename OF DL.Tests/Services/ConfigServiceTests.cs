using OF_DL.Enumerations;
using OF_DL.Models.Config;
using OF_DL.Services;

namespace OF_DL.Tests.Services;

[Collection("NonParallel")]
public class ConfigServiceTests
{
    [Fact]
    public async Task LoadConfigurationAsync_CreatesDefaultConfigWhenMissing()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.True(File.Exists("config.conf"));
        Assert.True(loggingService.UpdateCount > 0);
        Assert.Equal(service.CurrentConfig.LoggingLevel, loggingService.LastLevel);
        Assert.Equal("", service.CurrentConfig.FFprobePath);
        Assert.Equal(0.98, service.CurrentConfig.DrmVideoDurationMatchThreshold, 3);
        Assert.Equal(Theme.dark, service.CurrentConfig.Theme);
        Assert.False(service.CurrentConfig.HideMissingCdmKeysWarning);
        Assert.False(service.CurrentConfig.HideShowScrapeSizeWarning);
    }

    [Fact]
    public async Task LoadConfigurationAsync_OverridesNonInteractiveFromCli()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        bool result = await service.LoadConfigurationAsync(["--non-interactive"]);

        Assert.True(result);
        Assert.True(service.IsCliNonInteractive);
        Assert.True(service.CurrentConfig.NonInteractiveMode);
    }

    [Fact]
    public async Task LoadConfigurationAsync_ReturnsFalseWhenInvalidFilenameFormat()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        hocon = hocon.Replace("PaidPostFileNameFormat = \"\"",
            "PaidPostFileNameFormat = \"invalid-format\"");
        await File.WriteAllTextAsync("config.conf", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.False(result);
    }

    [Fact]
    public async Task LoadConfigurationAsync_ParsesDrmVideoDurationMatchThreshold()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        hocon = hocon.Replace("DrmVideoDurationMatchThreshold = 0.98",
            "DrmVideoDurationMatchThreshold = 0.95");
        await File.WriteAllTextAsync("config.conf", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.Equal(0.95, service.CurrentConfig.DrmVideoDurationMatchThreshold, 3);
    }

    [Fact]
    public async Task LoadConfigurationAsync_ParsesAppearanceTheme()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        hocon = hocon.Replace("Theme = \"light\"", "Theme = \"dark\"");
        await File.WriteAllTextAsync("config.conf", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.Equal(Theme.dark, service.CurrentConfig.Theme);
    }

    [Fact]
    public async Task LoadConfigurationAsync_ParsesHideMissingCdmKeysWarning()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        hocon = hocon.Replace("HideMissingCdmKeysWarning = false", "HideMissingCdmKeysWarning = true");
        await File.WriteAllTextAsync("config.conf", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.True(service.CurrentConfig.HideMissingCdmKeysWarning);
    }

    [Fact]
    public async Task LoadConfigurationAsync_ParsesHideShowScrapeSizeWarning()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        hocon = hocon.Replace("HideShowScrapeSizeWarning = false", "HideShowScrapeSizeWarning = true");
        await File.WriteAllTextAsync("config.conf", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.True(service.CurrentConfig.HideShowScrapeSizeWarning);
    }

    [Fact]
    public async Task SaveConfigurationAsync_EscapesWindowsPathsAndRoundTripsThem()
    {
        using TempFolder temp = new();
        using CurrentDirectoryScope _ = new(temp.Path);
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        Config config = new()
        {
            FFmpegPath = @"C:\ffmpeg\bin\ffmpeg.exe",
            FFprobePath = @"C:\ffmpeg\bin\ffprobe.exe",
            DownloadPath = @"C:\Users\Test\Downloads"
        };

        service.UpdateConfig(config);
        await service.SaveConfigurationAsync();

        string hocon = await File.ReadAllTextAsync("config.conf");
        Assert.Contains("FFmpegPath = \"C:\\\\ffmpeg\\\\bin\\\\ffmpeg.exe\"", hocon);
        Assert.Contains("FFprobePath = \"C:\\\\ffmpeg\\\\bin\\\\ffprobe.exe\"", hocon);
        Assert.Contains("DownloadPath = \"C:\\\\Users\\\\Test\\\\Downloads\"", hocon);

        bool result = await service.LoadConfigurationAsync([]);

        Assert.True(result);
        Assert.Equal(@"C:\ffmpeg\bin\ffmpeg.exe", service.CurrentConfig.FFmpegPath);
        Assert.Equal(@"C:\ffmpeg\bin\ffprobe.exe", service.CurrentConfig.FFprobePath);
        Assert.Equal(@"C:\Users\Test\Downloads", service.CurrentConfig.DownloadPath);
    }

    [Fact]
    public void ApplyToggleableSelections_UpdatesConfigAndReturnsChange()
    {
        FakeLoggingService loggingService = new();
        ConfigService service = new(loggingService);
        Config initialConfig = new()
        {
            DownloadPosts = true,
            DownloadMessages = true,
            DownloadPath = "/downloads",
            LoggingLevel = LoggingLevel.Warning
        };
        service.UpdateConfig(initialConfig);

        bool changed = service.ApplyToggleableSelections(["DownloadPosts"]);

        Assert.True(changed);
        Assert.True(service.CurrentConfig.DownloadPosts);
        Assert.False(service.CurrentConfig.DownloadMessages);
        Assert.Equal("/downloads", service.CurrentConfig.DownloadPath);
        Assert.Equal(LoggingLevel.Warning, loggingService.LastLevel);
    }
}
