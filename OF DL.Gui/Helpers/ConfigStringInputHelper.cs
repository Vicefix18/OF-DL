namespace OF_DL.Gui.Helpers;

internal static class ConfigStringInputHelper
{
    public static string NormalizeEscapedBackslashes(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains(@"\\", StringComparison.Ordinal))
        {
            return value ?? string.Empty;
        }

        return value.Replace(@"\\", @"\");
    }
}
