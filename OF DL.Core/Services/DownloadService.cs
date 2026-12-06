using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FFmpeg.NET;
using FFmpeg.NET.Events;
using OF_DL.Enumerations;
using OF_DL.Helpers;
using OF_DL.Models;
using OF_DL.Models.Downloads;
using OF_DL.Utils;
using Serilog;
using Serilog.Events;
using ArchivedEntities = OF_DL.Models.Entities.Archived;
using MessageEntities = OF_DL.Models.Entities.Messages;
using PostEntities = OF_DL.Models.Entities.Posts;
using PurchasedEntities = OF_DL.Models.Entities.Purchased;
using StreamEntities = OF_DL.Models.Entities.Streams;

namespace OF_DL.Services;

public partial class DownloadService(
    IAuthService authService,
    IConfigService configService,
    IDbService dbService,
    IFileNameService fileNameService,
    IApiService apiService)
    : IDownloadService
{

    /// <summary>
    /// Downloads profile avatar and header images for a creator.
    /// </summary>
    /// <param name="avatarUrl">The avatar URL.</param>
    /// <param name="headerUrl">The header URL.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="username">The creator username.</param>
    public async Task DownloadAvatarHeader(string? avatarUrl, string? headerUrl, string folder, string username,
        CancellationToken cancellationToken = default)
    {
        try
        {
            const string path = "/Profile";
            cancellationToken.ThrowIfCancellationRequested();

            if (!Directory.Exists(folder + path))
            {
                Directory.CreateDirectory(folder + path);
            }

            if (!string.IsNullOrEmpty(avatarUrl))
            {
                await DownloadProfileImage(avatarUrl, folder, $"{path}/Avatars", username, cancellationToken);
            }

            if (!string.IsNullOrEmpty(headerUrl))
            {
                await DownloadProfileImage(headerUrl, folder, $"{path}/Headers", username, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);

            Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);

            if (ex.InnerException != null)
            {
                Log.Error("Inner Exception: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);

                Console.WriteLine("\nInner Exception:");
                Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);
            }
        }
    }

    private static async Task DownloadProfileImage(string url, string folder, string subFolder, string username,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(folder + subFolder))
        {
            Directory.CreateDirectory(folder + subFolder);
        }

        List<string> md5Hashes = CalculateFolderMd5(folder + subFolder);

        Uri uri = new(url);
        string destinationPath = $"{folder}{subFolder}/";

        for (int attempt = 1; attempt <= Constants.DownloadRetryMaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using HttpClient client = new();
                HttpRequestMessage request = new() { Method = HttpMethod.Get, RequestUri = uri };
                using HttpResponseMessage response =
                    await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    if (IsTransientStatusCode(response.StatusCode) && attempt < Constants.DownloadRetryMaxAttempts)
                    {
                        Log.Warning(
                            "Transient response while downloading profile image. StatusCode={StatusCode}. Attempt {Attempt}/{MaxAttempts}.",
                            response.StatusCode,
                            attempt,
                            Constants.DownloadRetryMaxAttempts);
                        await Task.Delay(GetRetryDelay(attempt, Constants.DownloadRetryBaseDelayMs,
                            Constants.DownloadRetryMaxDelayMs), cancellationToken);
                        continue;
                    }

                    response.EnsureSuccessStatusCode();
                }

                using MemoryStream memoryStream = new();
                await response.Content.CopyToAsync(memoryStream, cancellationToken);
                memoryStream.Seek(0, SeekOrigin.Begin);

                MD5 md5 = MD5.Create();
                byte[] hash = await md5.ComputeHashAsync(memoryStream, cancellationToken);
                memoryStream.Seek(0, SeekOrigin.Begin);
                if (md5Hashes.Contains(Convert.ToHexStringLower(hash)))
                {
                    return;
                }

                destinationPath += $"{username} {(response.Content.Headers.LastModified.HasValue
                    ? response.Content.Headers.LastModified.Value.LocalDateTime.ToString("dd-MM-yyyy")
                    : DateTime.Now.ToString("dd-MM-yyyy"))}.jpg";

                await using (FileStream fileStream = File.Create(destinationPath))
                {
                    await memoryStream.CopyToAsync(fileStream, cancellationToken);
                }

                File.SetLastWriteTime(destinationPath,
                    response.Content.Headers.LastModified?.LocalDateTime ?? DateTime.Now);

                return;
            }
            catch (Exception ex)
                when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested) &&
                      IsTransientException(ex) && attempt < Constants.DownloadRetryMaxAttempts)
            {
                Log.Warning(ex,
                    "Transient exception while downloading profile image. Attempt {Attempt}/{MaxAttempts}.",
                    attempt,
                    Constants.DownloadRetryMaxAttempts);
                await Task.Delay(GetRetryDelay(attempt, Constants.DownloadRetryBaseDelayMs,
                    Constants.DownloadRetryMaxDelayMs), cancellationToken);
            }
        }
    }

    private async Task<bool> DownloadDrmMedia(
        string userAgent,
        string policy,
        string signature,
        string kvp,
        string sess,
        string url,
        string decryptionKey,
        string folder,
        DateTime lastModified,
        long mediaId,
        string apiType,
        IProgressReporter progressReporter,
        string customFileName,
        string filename,
        string path,
        double? expectedDurationSeconds,
        string? mediaType)
    {
        try
        {
            int pos1 = decryptionKey.IndexOf(':');
            string decKey = "";
            if (pos1 >= 0)
            {
                decKey = decryptionKey[(pos1 + 1)..];
            }

            const int streamIndex = 0;
            bool isAudioType = !string.IsNullOrEmpty(mediaType) &&
                               string.Equals(mediaType, "audio", StringComparison.OrdinalIgnoreCase);
            string outputExtension = isAudioType ? ".mp3" : ".mp4";
            string tempFilename = $"{folder}{path}/{filename}_source{outputExtension}";
            string finalFilePath = !string.IsNullOrEmpty(customFileName)
                ? $"{folder}{path}/{customFileName}{outputExtension}"
                : tempFilename;

            // Configure ffmpeg log level and optional report file location.
            string ffToolLogLevel = GetFfToolLogLevel();
            bool enableFfReport = string.Equals(ffToolLogLevel, "debug", StringComparison.OrdinalIgnoreCase);
            string logLevelArgs = enableFfReport
                ? "-loglevel debug -report"
                : $"-loglevel {ffToolLogLevel}";

            if (enableFfReport)
            {
                // Use a relative path so FFREPORT parsing works on Windows (drive-letter ':' breaks option parsing).
                string logDir = Path.Combine(Environment.CurrentDirectory, "logs");
                Directory.CreateDirectory(logDir);
                string ffReportPath = Path.Combine("logs", "ffmpeg-%p-%t.log").Replace("\\", "/");
                Environment.SetEnvironmentVariable("FFREPORT", $"file={ffReportPath}:level=32");
                Log.Debug("FFREPORT enabled at: {FFREPORT} (cwd: {Cwd})",
                    Environment.GetEnvironmentVariable("FFREPORT"), Environment.CurrentDirectory);
            }
            else
            {
                Environment.SetEnvironmentVariable("FFREPORT", null);
                Log.Debug("FFREPORT disabled (cwd: {Cwd})", Environment.CurrentDirectory);
            }

            string cookieHeader =
                "Cookie: " +
                $"CloudFront-Policy={policy}; " +
                $"CloudFront-Signature={signature}; " +
                $"CloudFront-Key-Pair-Id={kvp}; " +
                $"{sess}";

            if (expectedDurationSeconds.HasValue)
            {
                Log.Debug("Expected DRM media duration for media {MediaId}: {ExpectedDurationSeconds:F2}s", mediaId,
                    expectedDurationSeconds.Value);
            }
            else
            {
                Log.Warning("MPD media duration missing for media {MediaId}; skipping DRM duration validation.",
                    mediaId);
            }

            double threshold = configService.CurrentConfig.DrmVideoDurationMatchThreshold;
            for (int attempt = 1; attempt <= Constants.DrmDownloadMaxRetries; attempt++)
            {
                progressReporter.CancellationToken.ThrowIfCancellationRequested();
                TryDeleteFile(tempFilename);
                if (!string.Equals(finalFilePath, tempFilename, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(finalFilePath);
                }

                // One completion source per ffmpeg run, so several DRM downloads can run at the same time
                TaskCompletionSource<bool> completionSource =
                    new(TaskCreationOptions.RunContinuationsAsynchronously);

                string mediaMappingParameters = isAudioType
                    ? "-map 0:a:0? -vn -c:a libmp3lame -q:a 2"
                    : $"-map 0:v:{streamIndex} -map 0:a? -c copy";

                string parameters =
                    $"{logLevelArgs} " +
                    $"-cenc_decryption_key {decKey} " +
                    $"-headers \"{cookieHeader}\" " +
                    $"-user_agent \"{userAgent}\" " +
                    "-referer \"https://onlyfans.com\" " +
                    "-rw_timeout 20000000 " +
                    "-reconnect 1 -reconnect_streamed 1 -reconnect_on_network_error 1 -reconnect_delay_max 10 " +
                    "-y " +
                    $"-i \"{url}\" " +
                    $"{mediaMappingParameters} " +
                    $"\"{tempFilename}\"";

                Log.Debug("Calling FFmpeg with Parameters: {Parameters}", parameters);

                Engine ffmpeg = new(configService.CurrentConfig.FFmpegPath);
                ffmpeg.Error += (sender, e) =>
                {
                    OnError(sender, e);
                    completionSource.TrySetResult(false);
                };
                ffmpeg.Complete += (_, _) => { completionSource.TrySetResult(true); };
                await ffmpeg.ExecuteAsync(parameters, progressReporter.CancellationToken);

                bool ffmpegSuccess = await completionSource.Task;
                if (!ffmpegSuccess || !File.Exists(tempFilename))
                {
                    Log.Warning("DRM download attempt {Attempt}/{MaxAttempts} failed for media {MediaId}.", attempt,
                        Constants.DrmDownloadMaxRetries, mediaId);
                    continue;
                }

                if (!expectedDurationSeconds.HasValue)
                {
                    return await FinalizeDrmDownload(tempFilename, lastModified, folder, path, customFileName, filename,
                        mediaId, apiType, progressReporter, outputExtension);
                }

                double? actualDurationSeconds =
                    await TryGetVideoDurationSeconds(tempFilename, progressReporter.CancellationToken);
                if (!actualDurationSeconds.HasValue)
                {
                    Log.Warning(
                        "DRM download attempt {Attempt}/{MaxAttempts} could not determine output duration for media {MediaId}.",
                        attempt, Constants.DrmDownloadMaxRetries, mediaId);
                    continue;
                }

                double durationRatio = actualDurationSeconds.Value / expectedDurationSeconds.Value;
                Log.Debug("Expected duration: {ExpectedSeconds:F2}s Actual duration: {ActualSeconds:F2}s",
                    expectedDurationSeconds.Value, actualDurationSeconds.Value);
                Log.Debug("Ratio: {Ratio:P2} Threshold: {Threshold:P2}", durationRatio, threshold);
                if (durationRatio >= threshold)
                {
                    return await FinalizeDrmDownload(tempFilename, lastModified, folder, path, customFileName, filename,
                        mediaId, apiType, progressReporter, outputExtension);
                }

                Log.Warning(
                    "DRM download attempt {Attempt}/{MaxAttempts} produced a short file for media {MediaId}. Expected={ExpectedSeconds:F2}s Actual={ActualSeconds:F2}s Ratio={Ratio:P2} Threshold={Threshold:P2}.",
                    attempt, Constants.DrmDownloadMaxRetries, mediaId, expectedDurationSeconds.Value,
                    actualDurationSeconds.Value, durationRatio, threshold);
            }

            TryDeleteFile(tempFilename);
            Log.Error("DRM download failed validation after {MaxAttempts} attempts for media {MediaId}.",
                Constants.DrmDownloadMaxRetries, mediaId);
            Console.WriteLine($"DRM download failed validation after {Constants.DrmDownloadMaxRetries} attempts for media {mediaId}.");
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
            return false;
        }
    }

    private async Task<double?> TryGetVideoDurationSeconds(string filePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string ffprobePath = configService.CurrentConfig.FFprobePath
                                 ?? throw new InvalidOperationException("FFprobePath is not configured.");
            string ffprobeLogLevel = GetFfToolLogLevel();
            ProcessStartInfo startInfo = new()
            {
                FileName = ffprobePath,
                Arguments =
                    $"-v {ffprobeLogLevel} -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process process = new();
            process.StartInfo = startInfo;
            process.Start();

            Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            Task waitForExitTask = process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(outputTask, errorTask, waitForExitTask);

            string output = outputTask.Result;
            string error = errorTask.Result;

            if (process.ExitCode != 0)
            {
                Log.Warning("FFprobe failed for file {FilePath}. ExitCode={ExitCode} Error={Error}", filePath,
                    process.ExitCode, error);
                return null;
            }

            string[] outputLines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string outputLine in outputLines)
            {
                if (double.TryParse(outputLine.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double durationSeconds))
                {
                    return durationSeconds > 0 ? durationSeconds : null;
                }
            }

            Log.Warning("Unable to parse FFprobe duration for file {FilePath}. RawOutput={RawOutput}", filePath,
                output.Trim());
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to inspect downloaded video duration for {FilePath}", filePath);
            return null;
        }
    }

    private string GetFfToolLogLevel()
    {
        bool ffToolDebugLogging = Log.IsEnabled(LogEventLevel.Debug);
        if (ffToolDebugLogging ||
            configService.CurrentConfig.LoggingLevel is LoggingLevel.Verbose or LoggingLevel.Debug)
        {
            return "debug";
        }

        return configService.CurrentConfig.LoggingLevel switch
        {
            LoggingLevel.Information => "info",
            LoggingLevel.Warning => "warning",
            LoggingLevel.Error => "error",
            LoggingLevel.Fatal => "fatal",
            _ => "error"
        };
    }

    private async Task<bool> FinalizeDrmDownload(string tempFilename, DateTime lastModified, string folder, string path,
        string customFileName, string filename, long mediaId, string apiType, IProgressReporter progressReporter,
        string outputExtension)
    {
        try
        {
            if (!File.Exists(tempFilename))
            {
                return false;
            }

            File.SetLastWriteTime(tempFilename, lastModified);

            string finalPath = tempFilename;
            string finalName = filename + "_source" + outputExtension;
            if (!string.IsNullOrEmpty(customFileName))
            {
                finalPath = $"{folder}{path}/{customFileName}{outputExtension}";
                finalName = customFileName + outputExtension;

                if (!AreSamePath(tempFilename, finalPath))
                {
                    TryDeleteFile(finalPath);
                    File.Move(tempFilename, finalPath);
                }
            }

            long fileSizeInBytes = new FileInfo(finalPath).Length;
            ReportProgress(progressReporter, fileSizeInBytes);

            await dbService.UpdateMedia(folder, mediaId, apiType, folder + path, finalName, fileSizeInBytes, true,
                lastModified);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
            return false;
        }
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    private static bool AreSamePath(string firstPath, string secondPath)
    {
        try
        {
            string firstFullPath = Path.GetFullPath(firstPath);
            string secondFullPath = Path.GetFullPath(secondPath);
            StringComparison comparison = EnvironmentHelper.IsRunningOnWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(firstFullPath, secondFullPath, comparison);
        }
        catch
        {
            StringComparison comparison = EnvironmentHelper.IsRunningOnWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(firstPath, secondPath, comparison);
        }
    }

    private void OnError(object? sender, ConversionErrorEventArgs e)
    {
        // Guard all fields to avoid NullReference exceptions from FFmpeg.NET
        string input = e.Input?.Name ?? "<none>";
        string output = e.Output?.Name ?? "<none>";
        string exitCode = e.Exception?.ExitCode.ToString() ?? "<unknown>";
        string message = e.Exception?.Message ?? "<no message>";
        string inner = e.Exception?.InnerException?.Message ?? "<no inner>";

        Log.Error("FFmpeg failed. Input={Input} Output={Output} ExitCode={ExitCode} Message={Message} Inner={Inner}",
            input, output, exitCode, message, inner);
    }

    private static List<string> CalculateFolderMd5(string folder)
    {
        List<string> md5Hashes = [];
        if (!Directory.Exists(folder))
        {
            return md5Hashes;
        }

        string[] files = Directory.GetFiles(folder);

        md5Hashes.AddRange(files.Select(CalculateMd5));

        return md5Hashes;
    }

    private static string CalculateMd5(string filePath)
    {
        using MD5 md5 = MD5.Create();
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = md5.ComputeHash(stream);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// </summary>
    /// <param name="path"></param>
    /// <param name="url"></param>
    /// <param name="folder"></param>
    /// <param name="mediaId"></param>
    /// <param name="apiType"></param>
    /// <param name="progressReporter"></param>
    /// <param name="serverFileName"></param>
    /// <param name="resolvedFileName"></param>
    /// <returns></returns>
    private async Task<bool> CreateDirectoriesAndDownloadMedia(string path,
        string url,
        string folder,
        long mediaId,
        string apiType,
        IProgressReporter progressReporter,
        string serverFileName,
        string resolvedFileName)
    {
        try
        {
            if (!Directory.Exists(folder + path))
            {
                Directory.CreateDirectory(folder + path);
            }

            string extension = Path.GetExtension(url.Split("?")[0]);

            path = UpdatePathBasedOnExtension(folder, path, extension);

            return await ProcessMediaDownload(folder, mediaId, apiType, url, path, serverFileName, resolvedFileName,
                extension, progressReporter);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);

            Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);

            if (ex.InnerException != null)
            {
                Log.Error("Inner Exception: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);

                Console.WriteLine("\nInner Exception:");
                Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);
            }
        }

        return false;
    }


    /// <summary>
    ///     Updates the given path based on the file extension.
    /// </summary>
    /// <param name="folder">The parent folder.</param>
    /// <param name="path">The initial relative path.</param>
    /// <param name="extension">The file extension.</param>
    /// <returns>A string that represents the updated path based on the file extension.</returns>
    private static string UpdatePathBasedOnExtension(string folder, string path, string extension)
    {
        string subdirectory = "";

        switch (extension.ToLower())
        {
            case ".jpg":
            case ".jpeg":
            case ".png":
                subdirectory = "/Images";
                break;
            case ".mp4":
            case ".avi":
            case ".wmv":
            case ".gif":
            case ".mov":
                subdirectory = "/Videos";
                break;
            case ".mp3":
            case ".wav":
            case ".ogg":
                subdirectory = "/Audios";
                break;
        }

        if (!string.IsNullOrEmpty(subdirectory))
        {
            path += subdirectory;
            string fullPath = folder + path;

            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
            }
        }

        return path;
    }

    private static string ResolveDrmDownloadPath(string basePath, string? mediaType)
    {
        string normalizedBasePath = basePath.TrimEnd('/');
        string mediaFolder = string.Equals(mediaType, "audio", StringComparison.OrdinalIgnoreCase)
            ? "Audios"
            : "Videos";
        return $"{normalizedBasePath}/{mediaFolder}";
    }

    private static string GetUsernameFromFolderPath(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "";
        }

        string normalized = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return string.IsNullOrWhiteSpace(normalized) ? "" : Path.GetFileName(normalized);
    }

    // DRM manifests used to be served only from cdn3; they now also come from other cdnN hosts (e.g. cdn2),
    // so match any onlyfans.com CDN host instead of hard-coding cdn3.
    private static bool IsDrmDashUri(Uri uri) =>
        (uri.Host.Equals("onlyfans.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".onlyfans.com", StringComparison.OrdinalIgnoreCase)) &&
        (uri.LocalPath.Contains("/dash/files", StringComparison.OrdinalIgnoreCase) ||
         uri.LocalPath.Contains("/audio_dash/files", StringComparison.OrdinalIgnoreCase));

    // DRM entries are stored as "mpdUrl,policy,signature,keyPairId,mediaId,postId"
    private static bool IsDrmDashUrl(string url)
    {
        string first = url.Split(',', 2)[0];
        return Uri.TryCreate(first, UriKind.Absolute, out Uri? uri) && IsDrmDashUri(uri);
    }


    /// <summary>
    ///     Generates a custom filename based on the given format and properties.
    /// </summary>
    /// <param name="filename"></param>
    /// <param name="filenameFormat">The format string for the filename.</param>
    /// <param name="postInfo">General information about the post.</param>
    /// <param name="postMedia">Media associated with the post.</param>
    /// <param name="author">Author of the post.</param>
    /// <param name="username"></param>
    /// <param name="users">Dictionary containing user-related data.</param>
    /// <param name="fileNameService"></param>
    /// <param name="option"></param>
    /// <returns>A Task resulting in a string that represents the custom filename.</returns>
    private static async Task<string> GenerateCustomFileName(string filename,
        string? filenameFormat,
        object? postInfo,
        object? postMedia,
        object? author,
        string username,
        Dictionary<string, long> users,
        IFileNameService fileNameService,
        CustomFileNameOption option)
    {
        if (string.IsNullOrEmpty(filenameFormat) || postInfo == null || postMedia == null || author == null)
        {
            return option switch
            {
                CustomFileNameOption.ReturnOriginal => filename,
                CustomFileNameOption.ReturnEmpty => "",
                _ => filename
            };
        }

        List<string> properties = [];
        MatchCollection matches = FilenameFormatRegex().Matches(filenameFormat);
        properties.AddRange(matches.Select(match => match.Groups[1].Value));

        Dictionary<string, string> values =
            await fileNameService.GetFilename(postInfo, postMedia, author, properties, username, users);
        return await fileNameService.BuildFilename(filenameFormat, values);
    }


    private async Task<long> GetFileSizeAsync(string url, CancellationToken cancellationToken = default)
    {
        long fileSize = 0;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authService.CurrentAuth == null)
            {
                throw new Exception("No authentication information available.");
            }

            if (authService.CurrentAuth.Cookie == null)
            {
                throw new Exception("No authentication cookie available.");
            }

            if (authService.CurrentAuth.UserAgent == null)
            {
                throw new Exception("No user agent available.");
            }

            Uri uri = new(url);

            if (IsDrmDashUri(uri))
            {
                string[] messageUrlParsed = url.Split(',');
                string mpdUrl = messageUrlParsed[0];
                string policy = messageUrlParsed[1];
                string signature = messageUrlParsed[2];
                string kvp = messageUrlParsed[3];

                mpdUrl = mpdUrl.Replace(".mpd", "_source.mp4");

                using HttpClient client = new();
                client.DefaultRequestHeaders.Add("Cookie",
                    $"CloudFront-Policy={policy}; CloudFront-Signature={signature}; CloudFront-Key-Pair-Id={kvp}; {authService.CurrentAuth.Cookie}");
                client.DefaultRequestHeaders.Add("User-Agent", authService.CurrentAuth.UserAgent);

                using HttpResponseMessage response =
                    await client.GetAsync(mpdUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    fileSize = response.Content.Headers.ContentLength ?? 0;
                }
            }
            else
            {
                using HttpClient client = new();
                client.DefaultRequestHeaders.Add("User-Agent", authService.CurrentAuth.UserAgent);
                using HttpResponseMessage response =
                    await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    fileSize = response.Content.Headers.ContentLength ?? 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("Error getting file size for URL '{url}': {message}", url, ex.Message);
            Console.WriteLine($"Error getting file size for URL '{url}': {ex.Message}");
        }

        return fileSize;
    }

    /// <summary>
    /// Retrieves the last modified timestamp for a DRM media URL.
    /// </summary>
    /// <param name="url">The DRM media URL (including CloudFront tokens).</param>
    /// <param name="auth">The current auth context.</param>
    /// <returns>The last modified timestamp if available.</returns>
    public static async Task<DateTime> GetDrmVideoLastModified(string url, Auth auth)
    {
        string[] messageUrlParsed = url.Split(',');
        string mpdUrl = messageUrlParsed[0];
        string policy = messageUrlParsed[1];
        string signature = messageUrlParsed[2];
        string kvp = messageUrlParsed[3];

        mpdUrl = mpdUrl.Replace(".mpd", "_source.mp4");

        using HttpClient client = new();
        client.DefaultRequestHeaders.Add("Cookie",
            $"CloudFront-Policy={policy}; CloudFront-Signature={signature}; CloudFront-Key-Pair-Id={kvp}; {auth.Cookie}");
        client.DefaultRequestHeaders.Add("User-Agent", auth.UserAgent);

        using HttpResponseMessage response = await client.GetAsync(mpdUrl, HttpCompletionOption.ResponseHeadersRead);
        return response is { IsSuccessStatusCode: true, Content.Headers.LastModified: not null }
            ? response.Content.Headers.LastModified.Value.DateTime
            : DateTime.Now;
    }

    /// <summary>
    /// Retrieves the last modified timestamp for a media URL.
    /// </summary>
    /// <param name="url">The media URL.</param>
    /// <returns>The last modified timestamp if available.</returns>
    public static async Task<DateTime> GetMediaLastModified(string url)
    {
        using HttpClient client = new();

        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            return DateTime.Now;
        }

        return response.Content.Headers.LastModified?.DateTime ?? DateTime.Now;
    }

    /// <summary>
    ///     Processes the download and database update of media.
    /// </summary>
    /// <param name="folder">The folder where the media is stored.</param>
    /// <param name="mediaId">The ID of the media.</param>
    /// <param name="apiType"></param>
    /// <param name="url">The URL from where to download the media.</param>
    /// <param name="path">The relative path to the media.</param>
    /// <param name="serverFilename"></param>
    /// <param name="resolvedFilename">The filename after any required manipulations.</param>
    /// <param name="extension">The file extension.</param>
    /// <param name="progressReporter"></param>
    /// <returns>A Task resulting in a boolean indicating whether the media is newly downloaded or not.</returns>
    public async Task<bool> ProcessMediaDownload(string folder,
        long mediaId,
        string apiType,
        string url,
        string path,
        string serverFilename,
        string resolvedFilename,
        string extension,
        IProgressReporter progressReporter)
    {
        try
        {
            if (!await dbService.CheckDownloaded(folder, mediaId, apiType))
            {
                return await HandleNewMedia(folder,
                    mediaId,
                    apiType,
                    url,
                    path,
                    serverFilename,
                    resolvedFilename,
                    extension,
                    progressReporter);
            }

            bool status = await HandlePreviouslyDownloadedMediaAsync(folder, mediaId, apiType, progressReporter);
            if (configService.CurrentConfig.RenameExistingFilesWhenCustomFormatIsSelected &&
                serverFilename != resolvedFilename)
            {
                await HandleRenamingOfExistingFilesAsync(folder, mediaId, apiType, path, serverFilename,
                    resolvedFilename, extension);
            }

            return status;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Handle exception (e.g., log it)
            Log.Error("An error occurred: {message}", ex.Message);
            Console.WriteLine($"An error occurred: {ex.Message}");
            return false;
        }
    }


    private async Task HandleRenamingOfExistingFilesAsync(string folder,
        long mediaId,
        string apiType,
        string path,
        string serverFilename,
        string resolvedFilename,
        string extension)
    {
        string fullPathWithTheServerFileName = $"{folder}{path}/{serverFilename}{extension}";
        string fullPathWithTheNewFileName = $"{folder}{path}/{resolvedFilename}{extension}";
        if (!File.Exists(fullPathWithTheServerFileName))
        {
            return;
        }

        try
        {
            File.Move(fullPathWithTheServerFileName, fullPathWithTheNewFileName);
        }
        catch (Exception ex)
        {
            Log.Error("An error occurred: {message}", ex.Message);
            Console.WriteLine($"An error occurred: {ex.Message}");
            return;
        }

        long size = await dbService.GetStoredFileSize(folder, mediaId, apiType);
        DateTime lastModified = File.GetLastWriteTime(fullPathWithTheNewFileName);
        await dbService.UpdateMedia(folder, mediaId, apiType, folder + path, resolvedFilename + extension, size, true,
            lastModified);
    }


    /// <summary>
    ///     Handles new media by downloading and updating the database.
    /// </summary>
    /// <param name="folder"></param>
    /// <param name="mediaId"></param>
    /// <param name="apiType"></param>
    /// <param name="url"></param>
    /// <param name="path"></param>
    /// <param name="serverFilename"></param>
    /// <param name="resolvedFilename"></param>
    /// <param name="extension"></param>
    /// <param name="progressReporter"></param>
    /// <returns>A Task resulting in a boolean indicating whether the media is newly downloaded or not.</returns>
    private async Task<bool> HandleNewMedia(string folder,
        long mediaId,
        string apiType,
        string url,
        string path,
        string serverFilename,
        string resolvedFilename,
        string extension,
        IProgressReporter progressReporter)
    {
        long fileSizeInBytes;
        DateTime lastModified;
        bool status;

        string fullPathWithTheServerFileName = $"{folder}{path}/{serverFilename}{extension}";
        string fullPathWithTheNewFileName = $"{folder}{path}/{resolvedFilename}{extension}";

        //there are a few possibilities here.
        //1.file has been downloaded in the past but it has the server filename
        //    in that case it should be set as existing and it should be renamed
        //2.file has been downloaded in the past but it has custom filename.
        //    it should be set as existing and nothing else.
        // of coures 1 and 2 depends in the fact that there may be a difference in the resolved file name
        // (ie user has selected a custom format. If he doesn't then the resolved name will be the same as the server filename
        //3.file doesn't exist and it should be downloaded.

        // Handle the case where the file has been downloaded in the past with the server filename
        //but it has downloaded outsite of this application so it doesn't exist in the database
        if (File.Exists(fullPathWithTheServerFileName))
        {
            string finalPath;
            if (fullPathWithTheServerFileName != fullPathWithTheNewFileName)
            {
                finalPath = fullPathWithTheNewFileName;
                //rename.
                try
                {
                    File.Move(fullPathWithTheServerFileName, fullPathWithTheNewFileName);
                }
                catch (Exception ex)
                {
                    Log.Error("An error occurred: {message}", ex.Message);
                    Console.WriteLine($"An error occurred: {ex.Message}");
                }
            }
            else
            {
                finalPath = fullPathWithTheServerFileName;
            }

            fileSizeInBytes = GetLocalFileSize(finalPath);
            lastModified = File.GetLastWriteTime(finalPath);
            ReportProgress(progressReporter, fileSizeInBytes);

            status = false;
        }
        // Handle the case where the file has been downloaded in the past with a custom filename.
        // but it has downloaded outside of this application so it doesn't exist in the database
        // this is a bit improbable but we should check for that.
        else if (File.Exists(fullPathWithTheNewFileName))
        {
            fileSizeInBytes = GetLocalFileSize(fullPathWithTheNewFileName);
            lastModified = File.GetLastWriteTime(fullPathWithTheNewFileName);
            ReportProgress(progressReporter, fileSizeInBytes);

            status = false;
        }
        else //file doesn't exist and we should download it.
        {
            lastModified = await DownloadFile(url, fullPathWithTheNewFileName, progressReporter);
            fileSizeInBytes = GetLocalFileSize(fullPathWithTheNewFileName);
            status = true;
        }

        //finaly check which filename we should use. Custom or the server one.
        //if a custom is used, then the serverFilename will be different from the resolved filename.
        string finalName = serverFilename == resolvedFilename ? serverFilename : resolvedFilename;
        await dbService.UpdateMedia(folder, mediaId, apiType, folder + path, finalName + extension, fileSizeInBytes,
            true, lastModified);
        return status;
    }


    /// <summary>
    ///     Handles media that has been previously downloaded and updates the task accordingly.
    /// </summary>
    /// <param name="folder"></param>
    /// <param name="mediaId"></param>
    /// <param name="apiType"></param>
    /// <param name="progressReporter"></param>
    /// <returns>A boolean indicating whether the media is newly downloaded or not.</returns>
    private async Task<bool> HandlePreviouslyDownloadedMediaAsync(string folder, long mediaId, string apiType,
        IProgressReporter progressReporter)
    {
        long size = configService.CurrentConfig.ShowScrapeSize
            ? await dbService.GetStoredFileSize(folder, mediaId, apiType)
            : 1;
        ReportProgress(progressReporter, size);

        return false;
    }


    /// <summary>
    ///     Gets the file size of the media.
    /// </summary>
    /// <param name="filePath">The path to the file.</param>
    /// <returns>The file size in bytes.</returns>
    private static long GetLocalFileSize(string filePath) => new FileInfo(filePath).Length;


    /// <summary>
    ///     Downloads a file from the given URL and saves it to the specified destination path.
    /// </summary>
    /// <param name="url">The URL to download the file from.</param>
    /// <param name="destinationPath">The path where the downloaded file will be saved.</param>
    /// <param name="progressReporter"></param>
    /// <returns>A Task resulting in a DateTime indicating the last modified date of the downloaded file.</returns>
    private async Task<DateTime> DownloadFile(string url, string destinationPath, IProgressReporter progressReporter)
    {
        for (int attempt = 1; attempt <= Constants.DownloadRetryMaxAttempts; attempt++)
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1 && File.Exists(destinationPath))
            {
                TryDeleteFile(destinationPath);
            }

            try
            {
                using HttpClient client = new();
                HttpRequestMessage request = new() { Method = HttpMethod.Get, RequestUri = new Uri(url) };
                // Send browser-like headers: the media CDN may reject anonymous requests with 403
                if (!string.IsNullOrEmpty(authService.CurrentAuth?.UserAgent))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", authService.CurrentAuth.UserAgent);
                }

                request.Headers.TryAddWithoutValidation("Accept", "*/*");
                request.Headers.TryAddWithoutValidation("Referer", "https://onlyfans.com/");
                request.Headers.TryAddWithoutValidation("Origin", "https://onlyfans.com");

                using HttpResponseMessage response =
                    await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                        progressReporter.CancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Media download refused. StatusCode={StatusCode} Host={Host} Path={Path}",
                        (int)response.StatusCode, request.RequestUri?.Host, request.RequestUri?.AbsolutePath);
                    if (IsTransientStatusCode(response.StatusCode) && attempt < Constants.DownloadRetryMaxAttempts)
                    {
                        Log.Warning(
                            "Transient response while downloading media. StatusCode={StatusCode}. Attempt {Attempt}/{MaxAttempts}.",
                            response.StatusCode,
                            attempt,
                            Constants.DownloadRetryMaxAttempts);
                        await Task.Delay(GetRetryDelay(attempt, Constants.DownloadRetryBaseDelayMs,
                            Constants.DownloadRetryMaxDelayMs), progressReporter.CancellationToken);
                        continue;
                    }

                    response.EnsureSuccessStatusCode();
                }

                Stream body = await response.Content.ReadAsStreamAsync();

                // Wrap the body stream with the ThrottledStream to limit read rate.
                await using (ThrottledStream throttledStream = new(body,
                                 configService.CurrentConfig.DownloadLimitInMbPerSec * 1_000_000,
                                 configService.CurrentConfig.LimitDownloadRate))
                {
                    await using FileStream fileStream = new(destinationPath, FileMode.Create, FileAccess.Write,
                        FileShare.None,
                        16384,
                        true);
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = await throttledStream.ReadAsync(buffer, progressReporter.CancellationToken)) > 0)
                    {
                        if (configService.CurrentConfig.ShowScrapeSize)
                        {
                            progressReporter.ReportProgress(read);
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, read), progressReporter.CancellationToken);
                    }
                }

                File.SetLastWriteTime(destinationPath,
                    response.Content.Headers.LastModified?.LocalDateTime ?? DateTime.Now);
                if (!configService.CurrentConfig.ShowScrapeSize)
                {
                    progressReporter.ReportProgress(1);
                }

                return response.Content.Headers.LastModified?.LocalDateTime ?? DateTime.Now;
            }
            catch (Exception ex)
                when (!(ex is OperationCanceledException &&
                        progressReporter.CancellationToken.IsCancellationRequested) &&
                      IsTransientException(ex) &&
                      attempt < Constants.DownloadRetryMaxAttempts)
            {
                Log.Warning(ex,
                    "Transient exception while downloading media. Attempt {Attempt}/{MaxAttempts}.",
                    attempt,
                    Constants.DownloadRetryMaxAttempts);
                await Task.Delay(GetRetryDelay(attempt, Constants.DownloadRetryBaseDelayMs,
                    Constants.DownloadRetryMaxDelayMs), progressReporter.CancellationToken);
            }
        }

        throw new Exception($"Retry attempts exhausted while downloading {url}");
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout ||
        statusCode == HttpStatusCode.TooManyRequests ||
        (int)statusCode >= 500;

    private static bool IsTransientException(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or IOException or SocketException;

    private static TimeSpan GetRetryDelay(int attempt, int baseDelayMs, int maxDelayMs)
    {
        double backoffMs = Math.Min(maxDelayMs, baseDelayMs * Math.Pow(2, attempt - 1));
        double jitterFactor = 0.5 + Random.Shared.NextDouble();
        return TimeSpan.FromMilliseconds(backoffMs * jitterFactor);
    }

    /// <summary>
    /// Calculates the total size of a set of URLs by fetching their metadata.
    /// </summary>
    /// <param name="urls">The media URLs.</param>
    /// <returns>The total size in bytes.</returns>
    public async Task<long> CalculateTotalFileSize(List<string> urls, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long totalFileSize = 0;
        if (urls.Count > 250)
        {
            const int batchSize = 250;

            List<Task<long>> tasks = [];

            for (int i = 0; i < urls.Count; i += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<string> batchUrls = [.. urls.Skip(i).Take(batchSize)];

                Task<long>[] batchTasks = [.. batchUrls.Select(url => GetFileSizeAsync(url, cancellationToken))];
                tasks.AddRange(batchTasks);
                await Task.WhenAll(batchTasks);

                await Task.Delay(5000, cancellationToken);
            }

            long[] fileSizes = await Task.WhenAll(tasks);
            totalFileSize += fileSizes.Sum();
        }
        else
        {
            List<Task<long>> tasks = [];
            tasks.AddRange(urls.Select(url => GetFileSizeAsync(url, cancellationToken)));

            long[] fileSizes = await Task.WhenAll(tasks);
            totalFileSize += fileSizes.Sum();
        }

        return totalFileSize;
    }

    /// <summary>
    /// Downloads a single media item, applying filename formatting and folder rules.
    /// </summary>
    /// <param name="url">The media URL.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="mediaId">The media ID.</param>
    /// <param name="apiType">The API type label.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <param name="path">The relative folder path.</param>
    /// <param name="filenameFormat">Optional filename format.</param>
    /// <param name="postInfo">Post or message info.</param>
    /// <param name="postMedia">Media info.</param>
    /// <param name="author">Author info.</param>
    /// <param name="users">Known users map.</param>
    /// <returns>True when the media is newly downloaded.</returns>
    private async Task<bool> DownloadMedia(string url, string folder, long mediaId, string apiType,
        IProgressReporter progressReporter, string path,
        string? filenameFormat, object? postInfo, object? postMedia,
        object? author, Dictionary<string, long> users)
    {
        Uri uri = new(url);
        string filename = Path.GetFileNameWithoutExtension(uri.LocalPath);
        string creatorUsername = GetUsernameFromFolderPath(folder);
        string resolvedFilename = await GenerateCustomFileName(filename, filenameFormat, postInfo, postMedia, author,
            creatorUsername, users, fileNameService, CustomFileNameOption.ReturnOriginal);

        return await CreateDirectoriesAndDownloadMedia(path, url, folder, mediaId, apiType, progressReporter,
            filename, resolvedFilename);
    }

    /// <summary>
    /// Downloads DRM-protected media using the provided decryption key.
    /// </summary>
    /// <param name="policy">CloudFront policy token.</param>
    /// <param name="signature">CloudFront signature token.</param>
    /// <param name="kvp">CloudFront key pair ID.</param>
    /// <param name="url">The MPD URL.</param>
    /// <param name="decryptionKey">The decryption key.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="lastModified">The source last modified timestamp.</param>
    /// <param name="mediaId">The media ID.</param>
    /// <param name="apiType">The API type label.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <param name="path">The relative folder path.</param>
    /// <param name="filenameFormat">Optional filename format.</param>
    /// <param name="postInfo">Post or message info.</param>
    /// <param name="postMedia">Media info.</param>
    /// <param name="author">Author info.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="expectedDurationSeconds">The expected duration of the media in seconds.</param>
    /// <param name="mediaType">The media type label (for example, video or audio).</param>
    /// <returns>True when the media is newly downloaded.</returns>
    private async Task<bool> DownloadDrmItem(string policy, string signature, string kvp, string url,
        string decryptionKey, string folder, DateTime lastModified, long mediaId, string apiType,
        IProgressReporter progressReporter, string path,
        string? filenameFormat, object? postInfo, object? postMedia,
        object? author, Dictionary<string, long> users, double? expectedDurationSeconds, string? mediaType)
    {
        try
        {
            if (authService.CurrentAuth == null)
            {
                throw new Exception("No authentication information available.");
            }

            if (authService.CurrentAuth.Cookie == null)
            {
                throw new Exception("No authentication cookie available.");
            }

            if (authService.CurrentAuth.UserAgent == null)
            {
                throw new Exception("No user agent available.");
            }

            Uri uri = new(url);
            string filename = Path.GetFileName(uri.LocalPath).Split(".")[0];
            string outputExtension =
                string.Equals(mediaType, "audio", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".mp4";
            string creatorUsername = GetUsernameFromFolderPath(folder);

            if (!Directory.Exists(folder + path))
            {
                Directory.CreateDirectory(folder + path);
            }

            string customFileName = await GenerateCustomFileName(filename, filenameFormat, postInfo, postMedia, author,
                creatorUsername, users, fileNameService, CustomFileNameOption.ReturnEmpty);

            if (!await dbService.CheckDownloaded(folder, mediaId, apiType))
            {
                if (!string.IsNullOrEmpty(customFileName)
                        ? !File.Exists(folder + path + "/" + customFileName + outputExtension)
                        : !File.Exists(folder + path + "/" + filename + "_source" + outputExtension))
                {
                    return await DownloadDrmMedia(authService.CurrentAuth.UserAgent, policy, signature, kvp,
                        authService.CurrentAuth.Cookie, url, decryptionKey, folder, lastModified, mediaId, apiType,
                        progressReporter, customFileName, filename, path, expectedDurationSeconds, mediaType);
                }

                long fileSizeInBytes = new FileInfo(!string.IsNullOrEmpty(customFileName)
                    ? folder + path + "/" + customFileName + outputExtension
                    : folder + path + "/" + filename + "_source" + outputExtension).Length;
                ReportProgress(progressReporter, fileSizeInBytes);

                await dbService.UpdateMedia(folder, mediaId, apiType, folder + path,
                    !string.IsNullOrEmpty(customFileName)
                        ? customFileName + outputExtension
                        : filename + "_source" + outputExtension,
                    fileSizeInBytes, true, lastModified);
            }
            else
            {
                if (!string.IsNullOrEmpty(customFileName))
                {
                    if (configService.CurrentConfig.RenameExistingFilesWhenCustomFormatIsSelected &&
                        filename + "_source" != customFileName)
                    {
                        string fullPathWithTheServerFileName = $"{folder}{path}/{filename}_source{outputExtension}";
                        string fullPathWithTheNewFileName = $"{folder}{path}/{customFileName}{outputExtension}";
                        if (!File.Exists(fullPathWithTheServerFileName))
                        {
                            return false;
                        }

                        try
                        {
                            File.Move(fullPathWithTheServerFileName, fullPathWithTheNewFileName);
                        }
                        catch (Exception ex)
                        {
                            Log.Error("An error occurred: {message}", ex.Message);
                            Console.WriteLine($"An error occurred: {ex.Message}");
                            return false;
                        }

                        long storedFileSize = await dbService.GetStoredFileSize(folder, mediaId, apiType);
                        await dbService.UpdateMedia(folder, mediaId, apiType, folder + path,
                            customFileName + outputExtension,
                            storedFileSize, true, lastModified);
                    }
                }

                long progressSize = configService.CurrentConfig.ShowScrapeSize
                    ? await dbService.GetStoredFileSize(folder, mediaId, apiType)
                    : 1;
                ReportProgress(progressReporter, progressSize);
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return false;
    }

    private void ReportProgress(IProgressReporter reporter, long sizeOrCount) =>
        reporter.ReportProgress(configService.CurrentConfig.ShowScrapeSize ? sizeOrCount : 1);

    private static readonly SemaphoreSlim s_licenseLock = new(1, 1);

    /// <summary>
    ///     Runs <paramref name="body" /> for each item with at most MaxConcurrentDownloads (1-5) running at once.
    /// </summary>
    private async Task ForEachMediaAsync<T>(IEnumerable<T> items, IProgressReporter progressReporter,
        Func<T, Task> body)
    {
        int maxConcurrent = Math.Clamp(configService.CurrentConfig.MaxConcurrentDownloads, 1, 5);
        ParallelOptions options = new()
        {
            MaxDegreeOfParallelism = maxConcurrent, CancellationToken = progressReporter.CancellationToken
        };

        await Parallel.ForEachAsync(items, options, async (item, _) => await body(item));
    }

    /// <summary>
    /// Retrieves decryption information for a DRM media item.
    /// </summary>
    /// <param name="mpdUrl">The MPD URL.</param>
    /// <param name="policy">CloudFront policy token.</param>
    /// <param name="signature">CloudFront signature token.</param>
    /// <param name="kvp">CloudFront key pair ID.</param>
    /// <param name="mediaId">The media ID.</param>
    /// <param name="contentId">The content ID.</param>
    /// <param name="drmType">The DRM type.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The decryption key, last modified timestamp, and MPD duration seconds.</returns>
    public async Task<(string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)?> GetDecryptionInfo(
        string mpdUrl, string policy, string signature, string kvp,
        string mediaId, string contentId, string drmType,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string pssh, DateTime lastModified, double? durationSeconds) =
            await apiService.GetDrmMpdInfo(mpdUrl, policy, signature, kvp, cancellationToken);
        Dictionary<string, string> drmHeaders =
            apiService.GetDynamicHeaders($"/api2/v2/users/media/{mediaId}/drm/{drmType}/{contentId}",
                "?type=widevine");
        string licenseUrl =
            $"https://onlyfans.com/api2/v2/users/media/{mediaId}/drm/{drmType}/{contentId}?type=widevine";

        cancellationToken.ThrowIfCancellationRequested();
        // The CDM keeps its sessions in a static, non-thread-safe dictionary: fetch licenses one at a time.
        // Only this short step is serialized; the actual ffmpeg downloads still run in parallel.
        string decryptionKey;
        await s_licenseLock.WaitAsync(cancellationToken);
        try
        {
            decryptionKey = clientIdBlobMissing || devicePrivateKeyMissing
                ? await apiService.GetDecryptionKeyOfdl(drmHeaders, licenseUrl, pssh, cancellationToken)
                : await apiService.GetDecryptionKeyCdm(drmHeaders, licenseUrl, pssh, cancellationToken);
        }
        finally
        {
            s_licenseLock.Release();
        }

        return (decryptionKey, lastModified, durationSeconds);
    }

    /// <summary>
    /// Downloads highlight media for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="paidPostIds">Paid post media IDs.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadHighlights(string username, long userId, string path,
        HashSet<long> paidPostIds, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadHighlights - {username}");
        progressReporter.CancellationToken.ThrowIfCancellationRequested();

        Dictionary<long, string>? highlights = await apiService.GetMedia(MediaType.Highlights,
            $"/users/{userId}/stories/highlights", null, path, progressReporter.CancellationToken);

        if (highlights == null || highlights.Count == 0)
        {
            Log.Debug("Found 0 Highlights");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Highlights",
                Success = true
            };
        }

        Log.Debug($"Found {highlights.Count} Highlights");

        int oldHighlightsCount = 0;
        int newHighlightsCount = 0;

        foreach (KeyValuePair<long, string> highlightKvp in highlights)
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew =
                await DownloadMedia(highlightKvp.Value, path, highlightKvp.Key, "Stories", progressReporter,
                    "/Stories/Free", null, null, null, null, []);
            if (isNew)
            {
                newHighlightsCount++;
            }
            else
            {
                oldHighlightsCount++;
            }
        }

        Log.Debug(
            $"Highlights Media Already Downloaded: {oldHighlightsCount} New Highlights Media Downloaded: {newHighlightsCount}");

        return new DownloadResult
        {
            TotalCount = highlights.Count,
            NewDownloads = newHighlightsCount,
            ExistingDownloads = oldHighlightsCount,
            MediaType = "Highlights",
            Success = true
        };
    }

    /// <summary>
    /// Downloads story media for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="paidPostIds">Paid post media IDs.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadStories(string username, long userId, string path,
        HashSet<long> paidPostIds, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadStories - {username}");
        progressReporter.CancellationToken.ThrowIfCancellationRequested();

        Dictionary<long, string>? stories = await apiService.GetMedia(MediaType.Stories, $"/users/{userId}/stories",
            null, path, progressReporter.CancellationToken);

        if (stories == null || stories.Count == 0)
        {
            Log.Debug("Found 0 Stories");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Stories",
                Success = true
            };
        }

        Log.Debug($"Found {stories.Count} Stories");

        int oldStoriesCount = 0;
        int newStoriesCount = 0;

        foreach (KeyValuePair<long, string> storyKvp in stories)
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew = await DownloadMedia(storyKvp.Value, path, storyKvp.Key, "Stories", progressReporter,
                "/Stories/Free", null, null, null, null, []);
            if (isNew)
            {
                newStoriesCount++;
            }
            else
            {
                oldStoriesCount++;
            }
        }

        Log.Debug(
            "Stories Media Already Downloaded: {OldStoriesCount} New Stories Media Downloaded: {NewStoriesCount}",
            oldStoriesCount, newStoriesCount);

        return new DownloadResult
        {
            TotalCount = stories.Count,
            NewDownloads = newStoriesCount,
            ExistingDownloads = oldStoriesCount,
            MediaType = "Stories",
            Success = true
        };
    }

    /// <summary>
    /// Downloads archived posts for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="archived">The archived posts collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadArchived(string username, long userId, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        ArchivedEntities.ArchivedCollection archived, IProgressReporter progressReporter)
    {
        Log.Debug("Calling DownloadArchived - {Username}", username);

        if (archived.ArchivedPosts.Count == 0)
        {
            Log.Debug("Found 0 Archived Posts");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Archived Posts",
                Success = true
            };
        }

        Log.Debug(
            "Found {ArchivedPostsCount} Media from {Count} Archived Posts", archived.ArchivedPosts.Count,
            archived.ArchivedPostObjects.Count);

        int oldArchivedCount = 0;
        int newArchivedCount = 0;

        await ForEachMediaAsync(archived.ArchivedPosts, progressReporter, async archivedKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            ArchivedEntities.Medium? mediaInfo =
                archived.ArchivedPostMedia.FirstOrDefault(m => m.Id == archivedKvp.Key);
            ArchivedEntities.ListItem? postInfo = mediaInfo == null
                ? null
                : archived.ArchivedPostObjects.FirstOrDefault(p => p.Media?.Contains(mediaInfo) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PostFileNameFormat ?? "";

            if (IsDrmDashUrl(archivedKvp.Value))
            {
                string[] parsed = archivedKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, archivedKvp.Key, "Posts",
                    progressReporter, ResolveDrmDownloadPath("/Archived/Posts/Free", mediaInfo?.Type), filenameFormat,
                    postInfo, mediaInfo, postInfo?.Author, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(archivedKvp.Value, path, archivedKvp.Key, "Posts", progressReporter,
                    "/Archived/Posts/Free", filenameFormat, postInfo, mediaInfo, postInfo?.Author, users);
            }

            if (isNew)
            {
                newArchivedCount++;
            }
            else
            {
                oldArchivedCount++;
            }
        });

        Log.Debug(
            $"Archived Posts Media Already Downloaded: {oldArchivedCount} New Archived Posts Media Downloaded: {newArchivedCount}");

        return new DownloadResult
        {
            TotalCount = archived.ArchivedPosts.Count,
            NewDownloads = newArchivedCount,
            ExistingDownloads = oldArchivedCount,
            MediaType = "Archived Posts",
            Success = true
        };
    }

    /// <summary>
    /// Downloads free messages for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="messages">The messages collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadMessages(string username, long userId, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        MessageEntities.MessageCollection messages, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadMessages - {username}");

        if (messages.Messages.Count == 0)
        {
            Log.Debug("Found 0 Messages");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Messages",
                Success = true
            };
        }

        Log.Debug($"Found {messages.Messages.Count} Media from {messages.MessageObjects.Count} Messages");

        int oldMessagesCount = 0;
        int newMessagesCount = 0;

        await ForEachMediaAsync(messages.Messages, progressReporter, async messageKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            MessageEntities.Medium? mediaInfo = messages.MessageMedia.FirstOrDefault(m => m.Id == messageKvp.Key);
            MessageEntities.ListItem? messageInfo = messages.MessageObjects.FirstOrDefault(p =>
                p.Media?.Any(m => m.Id == messageKvp.Key) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).MessageFileNameFormat ?? "";
            string messagePath = configService.CurrentConfig.FolderPerMessage && messageInfo != null &&
                                 messageInfo.Id != 0 && messageInfo.CreatedAt is not null
                ? $"/Messages/Free/{messageInfo.Id} {messageInfo.CreatedAt.Value:yyyy-MM-dd HH-mm-ss}"
                : "/Messages/Free";

            if (IsDrmDashUrl(messageKvp.Value))
            {
                string[] parsed = messageKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "message", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, messageKvp.Key, "Messages",
                    progressReporter, ResolveDrmDownloadPath(messagePath, mediaInfo?.Type), filenameFormat,
                    messageInfo, mediaInfo, messageInfo?.FromUser, users, drmInfo.Value.mpdDurationSeconds,
                    mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(messageKvp.Value, path, messageKvp.Key, "Messages", progressReporter,
                    messagePath, filenameFormat, messageInfo, mediaInfo, messageInfo?.FromUser, users);
            }

            if (isNew)
            {
                newMessagesCount++;
            }
            else
            {
                oldMessagesCount++;
            }
        });

        Log.Debug(
            $"Messages Media Already Downloaded: {oldMessagesCount} New Messages Media Downloaded: {newMessagesCount}");

        return new DownloadResult
        {
            TotalCount = messages.Messages.Count,
            NewDownloads = newMessagesCount,
            ExistingDownloads = oldMessagesCount,
            MediaType = "Messages",
            Success = true
        };
    }


    /// <summary>
    /// Downloads paid messages for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="paidMessageCollection">The paid message collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadPaidMessages(string username, string path, Dictionary<string, long> users,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PurchasedEntities.PaidMessageCollection paidMessageCollection,
        IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadPaidMessages - {username}");

        if (paidMessageCollection.PaidMessages.Count == 0)
        {
            Log.Debug("Found 0 Paid Messages");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Paid Messages",
                Success = true
            };
        }

        Log.Debug(
            $"Found {paidMessageCollection.PaidMessages.Count} Media from {paidMessageCollection.PaidMessageObjects.Count} Paid Messages");

        int oldCount = 0;
        int newCount = 0;

        await ForEachMediaAsync(paidMessageCollection.PaidMessages, progressReporter, async kvpEntry =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            MessageEntities.Medium? mediaInfo =
                paidMessageCollection.PaidMessageMedia.FirstOrDefault(m => m.Id == kvpEntry.Key);
            PurchasedEntities.ListItem? messageInfo = paidMessageCollection.PaidMessageObjects.FirstOrDefault(p =>
                p.Media?.Any(m => m.Id == kvpEntry.Key) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PaidMessageFileNameFormat ?? "";
            string paidMsgPath = configService.CurrentConfig.FolderPerPaidMessage && messageInfo != null &&
                                 messageInfo.Id != 0 && messageInfo.CreatedAt is not null
                ? $"/Messages/Paid/{messageInfo.Id} {messageInfo.CreatedAt.Value:yyyy-MM-dd HH-mm-ss}"
                : "/Messages/Paid";
            object? messageAuthor = messageInfo?.FromUser ?? (object?)messageInfo?.Author;

            if (IsDrmDashUrl(kvpEntry.Value))
            {
                string[] parsed = kvpEntry.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "message", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, kvpEntry.Key, "Messages",
                    progressReporter, ResolveDrmDownloadPath(paidMsgPath, mediaInfo?.Type), filenameFormat,
                    messageInfo, mediaInfo, messageAuthor, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(kvpEntry.Value, path, kvpEntry.Key, "Messages", progressReporter,
                    paidMsgPath, filenameFormat, messageInfo, mediaInfo, messageAuthor, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Paid Messages Media Already Downloaded: {oldCount} New Paid Messages Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = paidMessageCollection.PaidMessages.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Paid Messages",
            Success = true
        };
    }

    /// <summary>
    /// Downloads stream posts for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="streams">The streams collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadStreams(string username, long userId, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        StreamEntities.StreamsCollection streams, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadStreams - {username}");

        if (streams.Streams.Count == 0)
        {
            Log.Debug("Found 0 Streams");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Streams",
                Success = true
            };
        }

        Log.Debug($"Found {streams.Streams.Count} Media from {streams.StreamObjects.Count} Streams");

        int oldCount = 0;
        int newCount = 0;

        await ForEachMediaAsync(streams.Streams, progressReporter, async kvpEntry =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            StreamEntities.Medium? mediaInfo = streams.StreamMedia.FirstOrDefault(m => m.Id == kvpEntry.Key);
            StreamEntities.ListItem? streamInfo = mediaInfo == null
                ? null
                : streams.StreamObjects.FirstOrDefault(p => p.Media?.Contains(mediaInfo) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PostFileNameFormat ?? "";
            string streamPath = configService.CurrentConfig.FolderPerPost && streamInfo != null && streamInfo.Id != 0
                ? $"/Posts/Free/{streamInfo.Id} {streamInfo.PostedAt:yyyy-MM-dd HH-mm-ss}"
                : "/Posts/Free";

            if (IsDrmDashUrl(kvpEntry.Value))
            {
                string[] parsed = kvpEntry.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, kvpEntry.Key, "Streams",
                    progressReporter, ResolveDrmDownloadPath(streamPath, mediaInfo?.Type), filenameFormat,
                    streamInfo, mediaInfo, streamInfo?.Author, users, drmInfo.Value.mpdDurationSeconds,
                    mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(kvpEntry.Value, path, kvpEntry.Key, "Streams", progressReporter,
                    streamPath, filenameFormat, streamInfo, mediaInfo, streamInfo?.Author, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Streams Media Already Downloaded: {oldCount} New Streams Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = streams.Streams.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Streams",
            Success = true
        };
    }

    /// <summary>
    /// Downloads free posts for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="posts">The posts collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadFreePosts(string username, long userId, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PostEntities.PostCollection posts,
        IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadFreePosts - {username}");

        if (posts.Posts.Count == 0)
        {
            Log.Debug("Found 0 Posts");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Posts",
                Success = true
            };
        }

        Log.Debug($"Found {posts.Posts.Count} Media from {posts.PostObjects.Count} Posts");

        int oldCount = 0, newCount = 0;

        await ForEachMediaAsync(posts.Posts, progressReporter, async postKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            PostEntities.Medium? mediaInfo = posts.PostMedia.FirstOrDefault(m => m.Id == postKvp.Key);
            PostEntities.ListItem? postInfo = mediaInfo == null
                ? null
                : posts.PostObjects.FirstOrDefault(p => p.Media?.Contains(mediaInfo) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PostFileNameFormat ?? "";
            string postPath = configService.CurrentConfig.FolderPerPost && postInfo != null && postInfo.Id != 0
                ? $"/Posts/Free/{postInfo.Id} {postInfo.PostedAt:yyyy-MM-dd HH-mm-ss}"
                : "/Posts/Free";

            if (IsDrmDashUrl(postKvp.Value))
            {
                string[] parsed = postKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, postKvp.Key, "Posts",
                    progressReporter, ResolveDrmDownloadPath(postPath, mediaInfo?.Type), filenameFormat,
                    postInfo, mediaInfo, postInfo?.Author, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(postKvp.Value, path, postKvp.Key, "Posts", progressReporter,
                    postPath, filenameFormat, postInfo, mediaInfo, postInfo?.Author, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Posts Media Already Downloaded: {oldCount} New Posts Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = posts.Posts.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Posts",
            Success = true
        };
    }

    /// <summary>
    /// Downloads paid posts for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="purchasedPosts">The paid post collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadPaidPosts(string username, long userId, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PurchasedEntities.PaidPostCollection purchasedPosts, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadPaidPosts - {username}");

        if (purchasedPosts.PaidPosts.Count == 0)
        {
            Log.Debug("Found 0 Paid Posts");
            return new DownloadResult
            {
                TotalCount = 0,
                NewDownloads = 0,
                ExistingDownloads = 0,
                MediaType = "Paid Posts",
                Success = true
            };
        }

        Log.Debug(
            $"Found {purchasedPosts.PaidPosts.Count} Media from {purchasedPosts.PaidPostObjects.Count} Paid Posts");

        int oldCount = 0, newCount = 0;

        await ForEachMediaAsync(purchasedPosts.PaidPosts, progressReporter, async postKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            MessageEntities.Medium? mediaInfo =
                purchasedPosts.PaidPostMedia.FirstOrDefault(m => m.Id == postKvp.Key);
            PurchasedEntities.ListItem? postInfo =
                purchasedPosts.PaidPostObjects.FirstOrDefault(p => p.Media?.Any(m => m.Id == postKvp.Key) == true);
            string filenameFormat =
                configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PaidPostFileNameFormat ?? "";
            string paidPostPath = configService.CurrentConfig.FolderPerPaidPost && postInfo != null &&
                                  postInfo.Id != 0 && postInfo.PostedAt is not null
                ? $"/Posts/Paid/{postInfo.Id} {postInfo.PostedAt.Value:yyyy-MM-dd HH-mm-ss}"
                : "/Posts/Paid";
            object? postAuthor = postInfo?.FromUser ?? (object?)postInfo?.Author;

            if (IsDrmDashUrl(postKvp.Value))
            {
                string[] parsed = postKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1],
                        parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, postKvp.Key, "Posts",
                    progressReporter, ResolveDrmDownloadPath(paidPostPath, mediaInfo?.Type), filenameFormat,
                    postInfo, mediaInfo, postAuthor, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(postKvp.Value, path, postKvp.Key, "Posts", progressReporter,
                    paidPostPath, filenameFormat, postInfo, mediaInfo, postAuthor, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Paid Posts Media Already Downloaded: {oldCount} New Paid Posts Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = purchasedPosts.PaidPosts.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Paid Posts",
            Success = true
        };
    }

    /// <summary>
    /// Downloads paid posts sourced from the Purchased tab.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="purchasedPosts">The paid post collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadPaidPostsPurchasedTab(string username, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PurchasedEntities.PaidPostCollection purchasedPosts, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadPaidPostsPurchasedTab - {username}");

        if (purchasedPosts.PaidPosts.Count == 0)
        {
            Log.Debug("Found 0 Paid Posts");
            return new DownloadResult { TotalCount = 0, MediaType = "Paid Posts", Success = true };
        }

        int oldCount = 0, newCount = 0;

        await ForEachMediaAsync(purchasedPosts.PaidPosts, progressReporter, async purchasedPostKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            MessageEntities.Medium? mediaInfo =
                purchasedPosts?.PaidPostMedia?.FirstOrDefault(m => m.Id == purchasedPostKvp.Key);
            PurchasedEntities.ListItem? postInfo = mediaInfo != null
                ? purchasedPosts?.PaidPostObjects?.FirstOrDefault(p =>
                    p.Media?.Any(m => m.Id == purchasedPostKvp.Key) == true)
                : null;
            string filenameFormat = configService.CurrentConfig.GetCreatorFileNameFormatConfig(username)
                .PaidPostFileNameFormat ?? "";
            string paidPostPath = configService.CurrentConfig.FolderPerPaidPost && postInfo != null &&
                                  postInfo.Id != 0 && postInfo.PostedAt is not null
                ? $"/Posts/Paid/{postInfo.Id} {postInfo.PostedAt.Value:yyyy-MM-dd HH-mm-ss}"
                : "/Posts/Paid";
            object? postAuthor = postInfo?.FromUser ?? (object?)postInfo?.Author;

            if (IsDrmDashUrl(purchasedPostKvp.Value))
            {
                string[] parsed = purchasedPostKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1], parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, purchasedPostKvp.Key,
                    "Posts", progressReporter, ResolveDrmDownloadPath(paidPostPath, mediaInfo?.Type), filenameFormat,
                    postInfo, mediaInfo, postAuthor, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(purchasedPostKvp.Value, path,
                    purchasedPostKvp.Key, "Posts", progressReporter,
                    paidPostPath, filenameFormat, postInfo, mediaInfo, postAuthor, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Paid Posts Media Already Downloaded: {oldCount} New Paid Posts Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = purchasedPosts?.PaidPosts.Count ?? 0,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Paid Posts",
            Success = true
        };
    }

    /// <summary>
    /// Downloads paid messages sourced from the Purchased tab.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="paidMessageCollection">The paid message collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadPaidMessagesPurchasedTab(string username, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PurchasedEntities.PaidMessageCollection paidMessageCollection, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadPaidMessagesPurchasedTab - {username}");

        if (paidMessageCollection.PaidMessages.Count == 0)
        {
            Log.Debug("Found 0 Paid Messages");
            return new DownloadResult { TotalCount = 0, MediaType = "Paid Messages", Success = true };
        }

        int oldCount = 0, newCount = 0;

        await ForEachMediaAsync(paidMessageCollection.PaidMessages, progressReporter, async paidMessageKvp =>
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            bool isNew;
            MessageEntities.Medium? mediaInfo =
                paidMessageCollection.PaidMessageMedia.FirstOrDefault(m => m.Id == paidMessageKvp.Key);
            PurchasedEntities.ListItem? messageInfo =
                paidMessageCollection.PaidMessageObjects.FirstOrDefault(p =>
                    p.Media?.Any(m => m.Id == paidMessageKvp.Key) == true);
            string filenameFormat = configService.CurrentConfig.GetCreatorFileNameFormatConfig(username)
                .PaidMessageFileNameFormat ?? "";
            string paidMsgPath = configService.CurrentConfig.FolderPerPaidMessage && messageInfo != null &&
                                 messageInfo.Id != 0 && messageInfo.CreatedAt is not null
                ? $"/Messages/Paid/{messageInfo.Id} {messageInfo.CreatedAt.Value:yyyy-MM-dd HH-mm-ss}"
                : "/Messages/Paid";
            object? messageAuthor = messageInfo?.FromUser ?? (object?)messageInfo?.Author;

            if (IsDrmDashUrl(paidMessageKvp.Value))
            {
                string[] parsed = paidMessageKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1], parsed[2], parsed[3],
                        parsed[4], parsed[5], "message", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    return;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, paidMessageKvp.Key,
                    "Messages", progressReporter, ResolveDrmDownloadPath(paidMsgPath, mediaInfo?.Type), filenameFormat,
                    messageInfo, mediaInfo, messageAuthor, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                isNew = await DownloadMedia(paidMessageKvp.Value, path,
                    paidMessageKvp.Key, "Messages", progressReporter,
                    paidMsgPath, filenameFormat, messageInfo, mediaInfo, messageAuthor, users);
            }

            if (isNew)
            {
                Interlocked.Increment(ref newCount);
            }
            else
            {
                Interlocked.Increment(ref oldCount);
            }
        });

        Log.Debug($"Paid Messages Media Already Downloaded: {oldCount} New Paid Messages Media Downloaded: {newCount}");
        return new DownloadResult
        {
            TotalCount = paidMessageCollection.PaidMessages.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = "Paid Messages",
            Success = true
        };
    }

    /// <summary>
    /// Downloads a single post collection.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="post">The single post collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadSinglePost(string username, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PostEntities.SinglePostCollection post, IProgressReporter progressReporter)
    {
        Log.Debug($"Calling DownloadSinglePost - {username}");

        if (post.SinglePosts.Count == 0)
        {
            Log.Debug("Couldn't find post");
            return new DownloadResult { TotalCount = 0, MediaType = "Posts", Success = true };
        }

        int oldCount = 0, newCount = 0;
        bool hasPaidPostMedia = false;

        foreach (KeyValuePair<long, string> postKvp in post.SinglePosts)
        {
            progressReporter.CancellationToken.ThrowIfCancellationRequested();
            PostEntities.Medium? mediaInfo = post.SinglePostMedia.FirstOrDefault(m => m.Id == postKvp.Key);
            PostEntities.SinglePost? postInfo = mediaInfo == null
                ? null
                : post.SinglePostObjects.FirstOrDefault(p => p.Media?.Contains(mediaInfo) == true);

            bool isPaidPost = IsPaidSinglePost(postInfo);
            if (isPaidPost)
            {
                hasPaidPostMedia = true;
            }

            string filenameFormat = hasPaidPostMedia
                ? configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PaidPostFileNameFormat ?? ""
                : configService.CurrentConfig.GetCreatorFileNameFormatConfig(username).PostFileNameFormat ?? "";
            string postPath = hasPaidPostMedia
                ? configService.CurrentConfig.FolderPerPaidPost && postInfo != null && postInfo.Id != 0
                    ? $"/Posts/Paid/{postInfo.Id} {postInfo.PostedAt:yyyy-MM-dd HH-mm-ss}"
                    : "/Posts/Paid"
                : configService.CurrentConfig.FolderPerPost && postInfo != null && postInfo.Id != 0
                    ? $"/Posts/Free/{postInfo.Id} {postInfo.PostedAt:yyyy-MM-dd HH-mm-ss}"
                    : "/Posts/Free";

            bool isNew;
            if (IsDrmDashUrl(postKvp.Value))
            {
                string[] parsed = postKvp.Value.Split(',');
                (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                    await GetDecryptionInfo(parsed[0], parsed[1], parsed[2], parsed[3],
                        parsed[4], parsed[5], "post", clientIdBlobMissing, devicePrivateKeyMissing,
                        progressReporter.CancellationToken);
                if (drmInfo == null)
                {
                    continue;
                }

                isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                    drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, postKvp.Key, "Posts",
                    progressReporter, ResolveDrmDownloadPath(postPath, mediaInfo?.Type), filenameFormat,
                    postInfo, mediaInfo, postInfo?.Author, users, drmInfo.Value.mpdDurationSeconds, mediaInfo?.Type);
            }
            else
            {
                try
                {
                    isNew = await DownloadMedia(postKvp.Value, path,
                        postKvp.Key, "Posts", progressReporter,
                        postPath, filenameFormat, postInfo, mediaInfo, postInfo?.Author, users);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    Log.Warning("Media was null");
                    continue;
                }
            }

            if (isNew)
            {
                newCount++;
            }
            else
            {
                oldCount++;
            }
        }

        return new DownloadResult
        {
            TotalCount = post.SinglePosts.Count,
            NewDownloads = newCount,
            ExistingDownloads = oldCount,
            MediaType = hasPaidPostMedia ? "Paid Posts" : "Posts",
            Success = true
        };
    }

    private static bool IsPaidSinglePost(PostEntities.SinglePost? postInfo)
    {
        if (postInfo == null || !postInfo.IsOpened)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(postInfo.Price))
        {
            return false;
        }

        string normalizedPrice = postInfo.Price.Trim();
        if (decimal.TryParse(normalizedPrice, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal amount))
        {
            return amount > 0;
        }

        return !string.Equals(normalizedPrice, "0", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(normalizedPrice, "0.0", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(normalizedPrice, "0.00", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Downloads a single paid message collection (including previews).
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="singlePaidMessageCollection">The single paid message collection.</param>
    /// <param name="progressReporter">Progress reporter.</param>
    /// <returns>The download result.</returns>
    public async Task<DownloadResult> DownloadSinglePaidMessage(string username, string path,
        Dictionary<string, long> users, bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        PurchasedEntities.SinglePaidMessageCollection singlePaidMessageCollection,
        IProgressReporter progressReporter)
    {
        Log.Debug("Calling DownloadSinglePaidMessage - {Username}", username);

        int totalNew = 0, totalOld = 0;

        // Download preview messages
        if (singlePaidMessageCollection.PreviewSingleMessages.Count > 0)
        {
            foreach (KeyValuePair<long, string> paidMessageKvp in singlePaidMessageCollection.PreviewSingleMessages)
            {
                progressReporter.CancellationToken.ThrowIfCancellationRequested();
                MessageEntities.Medium? mediaInfo =
                    singlePaidMessageCollection.PreviewSingleMessageMedia.FirstOrDefault(m =>
                        m.Id == paidMessageKvp.Key);
                MessageEntities.SingleMessage? messageInfo =
                    singlePaidMessageCollection.SingleMessageObjects.FirstOrDefault(p =>
                        p.Media?.Any(m => m.Id == paidMessageKvp.Key) == true);
                string filenameFormat = configService.CurrentConfig.GetCreatorFileNameFormatConfig(username)
                    .PaidMessageFileNameFormat ?? "";
                string previewMsgPath = configService.CurrentConfig.FolderPerMessage && messageInfo != null &&
                                        messageInfo.Id != 0 && messageInfo.CreatedAt is not null
                    ? $"/Messages/Free/{messageInfo.Id} {messageInfo.CreatedAt.Value:yyyy-MM-dd HH-mm-ss}"
                    : "/Messages/Free";

                bool isNew;
                if (IsDrmDashUrl(paidMessageKvp.Value))
                {
                    string[] parsed = paidMessageKvp.Value.Split(',');
                    (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                        await GetDecryptionInfo(parsed[0], parsed[1], parsed[2], parsed[3],
                            parsed[4], parsed[5], "message", clientIdBlobMissing, devicePrivateKeyMissing,
                            progressReporter.CancellationToken);
                    if (drmInfo == null)
                    {
                        continue;
                    }

                    isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                        drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, paidMessageKvp.Key,
                        "Messages", progressReporter, ResolveDrmDownloadPath(previewMsgPath, mediaInfo?.Type),
                        filenameFormat,
                        messageInfo, mediaInfo, messageInfo?.FromUser, users, drmInfo.Value.mpdDurationSeconds,
                        mediaInfo?.Type);
                }
                else
                {
                    isNew = await DownloadMedia(paidMessageKvp.Value, path,
                        paidMessageKvp.Key, "Messages", progressReporter,
                        previewMsgPath, filenameFormat, messageInfo, mediaInfo, messageInfo?.FromUser, users);
                }

                if (isNew)
                {
                    totalNew++;
                }
                else
                {
                    totalOld++;
                }
            }
        }

        // Download actual paid messages
        if (singlePaidMessageCollection.SingleMessages.Count > 0)
        {
            foreach (KeyValuePair<long, string> paidMessageKvp in singlePaidMessageCollection.SingleMessages)
            {
                progressReporter.CancellationToken.ThrowIfCancellationRequested();
                MessageEntities.Medium? mediaInfo =
                    singlePaidMessageCollection.SingleMessageMedia.FirstOrDefault(m =>
                        m.Id == paidMessageKvp.Key);
                MessageEntities.SingleMessage? messageInfo =
                    singlePaidMessageCollection.SingleMessageObjects.FirstOrDefault(p =>
                        p.Media?.Any(m => m.Id == paidMessageKvp.Key) == true);
                string filenameFormat = configService.CurrentConfig.GetCreatorFileNameFormatConfig(username)
                    .PaidMessageFileNameFormat ?? "";
                string singlePaidMsgPath = configService.CurrentConfig.FolderPerPaidMessage &&
                                           messageInfo != null && messageInfo.Id != 0 &&
                                           messageInfo.CreatedAt is not null
                    ? $"/Messages/Paid/{messageInfo.Id} {messageInfo.CreatedAt.Value:yyyy-MM-dd HH-mm-ss}"
                    : "/Messages/Paid";

                bool isNew;
                if (IsDrmDashUrl(paidMessageKvp.Value))
                {
                    string[] parsed = paidMessageKvp.Value.Split(',');
                    (string decryptionKey, DateTime lastModified, double? mpdDurationSeconds)? drmInfo =
                        await GetDecryptionInfo(parsed[0], parsed[1], parsed[2], parsed[3],
                            parsed[4], parsed[5], "message", clientIdBlobMissing, devicePrivateKeyMissing,
                            progressReporter.CancellationToken);
                    if (drmInfo == null)
                    {
                        continue;
                    }

                    isNew = await DownloadDrmItem(parsed[1], parsed[2], parsed[3], parsed[0],
                        drmInfo.Value.decryptionKey, path, drmInfo.Value.lastModified, paidMessageKvp.Key,
                        "Messages", progressReporter, ResolveDrmDownloadPath(singlePaidMsgPath, mediaInfo?.Type),
                        filenameFormat,
                        messageInfo, mediaInfo, messageInfo?.FromUser, users, drmInfo.Value.mpdDurationSeconds,
                        mediaInfo?.Type);
                }
                else
                {
                    isNew = await DownloadMedia(paidMessageKvp.Value, path,
                        paidMessageKvp.Key, "Messages", progressReporter,
                        singlePaidMsgPath, filenameFormat, messageInfo, mediaInfo, messageInfo?.FromUser, users);
                }

                if (isNew)
                {
                    totalNew++;
                }
                else
                {
                    totalOld++;
                }
            }
        }

        int totalCount = singlePaidMessageCollection.PreviewSingleMessages.Count +
                         singlePaidMessageCollection.SingleMessages.Count;
        Log.Debug($"Paid Messages Media Already Downloaded: {totalOld} New Paid Messages Media Downloaded: {totalNew}");
        return new DownloadResult
        {
            TotalCount = totalCount,
            NewDownloads = totalNew,
            ExistingDownloads = totalOld,
            MediaType = "Paid Messages",
            Success = true
        };
    }

    [GeneratedRegex(@"\{(.*?)\}")]
    private static partial Regex FilenameFormatRegex();
}
