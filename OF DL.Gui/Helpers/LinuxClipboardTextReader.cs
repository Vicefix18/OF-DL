using System.ComponentModel;
using System.Diagnostics;
using Serilog;

namespace OF_DL.Gui.Helpers;

public static class LinuxClipboardTextReader
{
    private const int CommandTimeoutMilliseconds = 200;

    private static readonly string[][] s_readCommands =
    [
        ["xclip", "-selection", "clipboard", "-out"],
        ["xclip", "-selection", "primary", "-out"],
        ["xsel", "--clipboard", "--output"],
        ["xsel", "--primary", "--output"],
        ["wl-paste", "--no-newline"]
    ];

    private static readonly Lock s_syncRoot = new();
    private static int s_preferredCommandIndex = -1;

    public sealed record ReadResult(string? Text, string? SourceCommand, string Diagnostics)
    {
        public bool HasText => !string.IsNullOrEmpty(Text);
    }

    private readonly record struct CommandAttemptResult(bool Success, string? Text, string Outcome);

    public static string? TryReadText()
    {
        ReadResult result = TryReadTextWithDiagnostics();
        return result.Text;
    }

    public static ReadResult TryReadTextWithDiagnostics()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new ReadResult(null, null, "Not running on Linux.");
        }

        int preferredCommandIndex;
        lock (s_syncRoot)
        {
            preferredCommandIndex = s_preferredCommandIndex;
        }

        List<string> diagnostics = [];

        if (preferredCommandIndex >= 0 &&
            preferredCommandIndex < s_readCommands.Length)
        {
            string[] preferredCommand = s_readCommands[preferredCommandIndex];
            CommandAttemptResult preferredAttempt = TryReadWithCommand(preferredCommand);
            diagnostics.Add($"{FormatCommand(preferredCommand)} => {preferredAttempt.Outcome}");
            if (preferredAttempt is { Success: true, Text: { Length: > 0 } preferredClipboardText })
            {
                return new ReadResult(preferredClipboardText,
                    preferredCommand[0],
                    $"Read succeeded via preferred command index {preferredCommandIndex}. Attempts: {string.Join(" | ", diagnostics)}");
            }
        }

        for (int i = 0; i < s_readCommands.Length; i++)
        {
            if (i == preferredCommandIndex)
            {
                continue;
            }

            string[] readCommand = s_readCommands[i];
            CommandAttemptResult attempt = TryReadWithCommand(readCommand);
            diagnostics.Add($"{FormatCommand(readCommand)} => {attempt.Outcome}");
            if (!attempt.Success || string.IsNullOrEmpty(attempt.Text))
            {
                continue;
            }

            lock (s_syncRoot)
            {
                s_preferredCommandIndex = i;
            }

            return new ReadResult(attempt.Text,
                readCommand[0],
                $"Read succeeded and preferred command index updated to {i}. Attempts: {string.Join(" | ", diagnostics)}");
        }

        return new ReadResult(null, null,
            $"No clipboard command returned text. Attempts: {string.Join(" | ", diagnostics)}");
    }

    private static CommandAttemptResult TryReadWithCommand(string[] command)
    {
        if (command.Length == 0)
        {
            return new CommandAttemptResult(false, null, "Command definition is empty.");
        }

        try
        {
            using Process process = new();
            process.StartInfo.FileName = command[0];
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.CreateNoWindow = true;

            for (int i = 1; i < command.Length; i++)
            {
                process.StartInfo.ArgumentList.Add(command[i]);
            }

            if (!process.Start())
            {
                return new CommandAttemptResult(false, null, "Failed to start process.");
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(CommandTimeoutMilliseconds))
            {
                TryKillProcess(process);
                return new CommandAttemptResult(false, null, $"Timed out after {CommandTimeoutMilliseconds} ms.");
            }

            if (!Task.WaitAll([stdoutTask, stderrTask], CommandTimeoutMilliseconds))
            {
                return new CommandAttemptResult(false, null,
                    $"Timed out waiting for stdout/stderr tasks after process exit. Timeout={CommandTimeoutMilliseconds} ms.");
            }

            string standardOutput = stdoutTask.Result;
            string standardError = stderrTask.Result;

            if (process.ExitCode != 0)
            {
                return new CommandAttemptResult(false,
                    null,
                    $"ExitCode={process.ExitCode}; stderr='{SummarizeForLog(standardError)}'.");
            }

            if (string.IsNullOrEmpty(standardOutput))
            {
                return new CommandAttemptResult(false,
                    null,
                    $"ExitCode=0 but output was empty; stderr='{SummarizeForLog(standardError)}'.");
            }

            return new CommandAttemptResult(true,
                standardOutput,
                $"Success; textLength={standardOutput.Length}; stderr='{SummarizeForLog(standardError)}'.");
        }
        catch (Win32Exception e)
        {
            return new CommandAttemptResult(false,
                null,
                $"Command not available or failed to launch. NativeErrorCode={e.NativeErrorCode}; message='{SummarizeForLog(e.Message)}'.");
        }
        catch (InvalidOperationException e)
        {
            return new CommandAttemptResult(false,
                null,
                $"Invalid operation while executing process. message='{SummarizeForLog(e.Message)}'.");
        }
        catch (Exception e)
        {
            Log.Debug(e, "Failed to read Linux clipboard using command {CommandName}", command[0]);
            return new CommandAttemptResult(false,
                null,
                $"Unexpected exception: {e.GetType().Name}; message='{SummarizeForLog(e.Message)}'.");
        }
    }

    private static string FormatCommand(string[] command) => string.Join(' ', command);

    private static string SummarizeForLog(string? value, int maxLength = 180)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "<empty>";
        }

        string normalized = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized.Length <= maxLength ? normalized : $"{normalized[..maxLength]}...";
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            process.Kill(true);
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }
}
