using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Styling;
using OF_DL.Models.Config;

namespace OF_DL.Gui.Helpers;

internal enum FileNameFormatScope
{
    GlobalConfig,
    CreatorConfig
}

internal readonly record struct FileNameFormatSegment(string Text, string Foreground);

internal readonly record struct FileNameFormatPreviewResult(
    IReadOnlyList<FileNameFormatSegment> Segments,
    string UnknownVariablesMessage);

internal static partial class FileNameFormatHelper
{
    public const string UniqueTokenValidationMessage =
        "Format must include {mediaId} or {filename} to avoid file collisions.";

    public const string UniqueTokenHelpText =
        "Include {mediaId} or {filename} to avoid filename collisions.";

    private static readonly Regex s_fileNameVariableRegex = FileNameVariableRegex();

    private static readonly string[] s_postFileNameVariables =
        ["id", "postedAt", "mediaId", "mediaCreatedAt", "filename", "username", "text"];

    private static readonly string[] s_postFileNameVariablesWithRawText =
        ["id", "postedAt", "mediaId", "mediaCreatedAt", "filename", "username", "text", "rawText"];

    private static readonly string[] s_messageFileNameVariables =
        ["id", "createdAt", "mediaId", "mediaCreatedAt", "filename", "username", "text"];

    private static readonly Dictionary<string, string[]> s_globalConfigVariablesByProperty =
        new(StringComparer.Ordinal)
        {
            [nameof(Config.PaidPostFileNameFormat)] = s_postFileNameVariables,
            [nameof(Config.PostFileNameFormat)] = s_postFileNameVariablesWithRawText,
            [nameof(Config.PaidMessageFileNameFormat)] = s_messageFileNameVariables,
            [nameof(Config.MessageFileNameFormat)] = s_messageFileNameVariables
        };

    private static readonly IReadOnlyDictionary<string, string[]> s_creatorConfigVariablesByProperty =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [nameof(Config.PaidPostFileNameFormat)] = s_postFileNameVariables,
            [nameof(Config.PostFileNameFormat)] = s_postFileNameVariables,
            [nameof(Config.PaidMessageFileNameFormat)] = s_messageFileNameVariables,
            [nameof(Config.MessageFileNameFormat)] = s_messageFileNameVariables
        };

    public static bool IsSupportedFormatProperty(string propertyName) =>
        s_globalConfigVariablesByProperty.ContainsKey(propertyName);

    public static IReadOnlyList<string> GetAllowedVariables(string propertyName, FileNameFormatScope scope)
    {
        IReadOnlyDictionary<string, string[]> dictionary = scope == FileNameFormatScope.GlobalConfig
            ? s_globalConfigVariablesByProperty
            : s_creatorConfigVariablesByProperty;

        return dictionary.TryGetValue(propertyName, out string[]? variables)
            ? variables
            : [];
    }

    public static bool HasRequiredUniqueToken(string? format) =>
        !string.IsNullOrWhiteSpace(format) &&
        (format.Contains("{mediaId}", StringComparison.OrdinalIgnoreCase) ||
         format.Contains("{filename}", StringComparison.OrdinalIgnoreCase));

    public static FileNameFormatPreviewResult BuildPreview(
        string? format,
        IEnumerable<string> allowedVariables)
    {
        if (string.IsNullOrEmpty(format))
        {
            return new FileNameFormatPreviewResult([], string.Empty);
        }

        HashSet<string> allowedSet = new(allowedVariables, StringComparer.OrdinalIgnoreCase);
        HashSet<string> unknownVariables = new(StringComparer.OrdinalIgnoreCase);
        List<FileNameFormatSegment> segments = [];
        (string plainTextColor, string allowedVariableColor, string invalidVariableColor) = GetPreviewColors();

        MatchCollection matches = s_fileNameVariableRegex.Matches(format);
        int currentIndex = 0;

        foreach (Match match in matches)
        {
            if (match.Index > currentIndex)
            {
                segments.Add(new FileNameFormatSegment(format[currentIndex..match.Index], plainTextColor));
            }

            string variableName = match.Groups[1].Value;
            bool isAllowed = allowedSet.Contains(variableName);
            segments.Add(
                new FileNameFormatSegment(match.Value, isAllowed ? allowedVariableColor : invalidVariableColor));

            if (!isAllowed)
            {
                unknownVariables.Add(variableName);
            }

            currentIndex = match.Index + match.Length;
        }

        if (currentIndex < format.Length)
        {
            segments.Add(new FileNameFormatSegment(format[currentIndex..], plainTextColor));
        }

        string unknownMessage = unknownVariables.Count > 0
            ? $"Unknown variable(s): {string.Join(", ", unknownVariables.Select(variable => $"{{{variable}}}"))}"
            : string.Empty;

        return new FileNameFormatPreviewResult(segments, unknownMessage);
    }

    private static (string PlainTextColor, string AllowedVariableColor, string InvalidVariableColor) GetPreviewColors()
    {
        bool isDarkTheme = Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;
        return isDarkTheme
            ? ("#DCE6F7", "#66A6FF", "#FF8C8C")
            : ("#1F2A44", "#2E6EEA", "#D84E4E");
    }

    [GeneratedRegex(@"\{([^{}]+)\}", RegexOptions.Compiled)]
    private static partial Regex FileNameVariableRegex();
}
