using System.Text.RegularExpressions;

namespace OF_DL.Helpers;

public static partial class Constants
{
    public const string ProjectName = "vicefix";

    public const string ProjectUrl = "https://github.com/Vicefix18/OF-DL";

    public const string Credits = "vicefix: fork basado en OF-DL de sim0n00ps";

    public const string DocumentationUrl = ProjectUrl + "#readme";

    public const string LegacyAuthDocumentationUrl = ProjectUrl + "#autenticación";

    public const string ApiUrl = "https://onlyfans.com/api2/v2";

    public const int ApiPageSize = 50;

    public const int ApiHighlightsPageSize = 5;

    public const int WidevineRetryDelay = 10;

    public const int WidevineMaxRetries = 3;

    public const int DrmDownloadMaxRetries = 3;

    public const int ApiRetryMaxAttempts = 5;

    public const int ApiRetryBaseDelayMs = 500;

    public const int ApiRetryMaxDelayMs = 8000;

    public const int DownloadRetryMaxAttempts = 4;

    public const int DownloadRetryBaseDelayMs = 1000;

    public const int DownloadRetryMaxDelayMs = 15000;

    public static readonly Regex SinglePostUrlRegex = singlePostUrlRegex();

    public static readonly Regex SinglePaidMessageUrlRegex = singlePaidMessageUrlRegex();

    [GeneratedRegex(@"^https://onlyfans\.com/(?<postId>\d+)/(?<username>[A-Za-z0-9_.-]+)/?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, "en-US")]
    // ReSharper disable once InconsistentNaming
    private static partial Regex singlePostUrlRegex();

    [GeneratedRegex(@"^https://onlyfans\.com/my/chats/chat/(?<userId>\d+)/?\?firstId=(?<messageId>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, "en-US")]
    // ReSharper disable once InconsistentNaming
    private static partial Regex singlePaidMessageUrlRegex();
}
