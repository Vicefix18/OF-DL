using OF_DL.Services;
using Spectre.Console;

namespace OF_DL.CLI;

/// <summary>
///     Implementation of IProgressReporter that uses Spectre.Console's ProgressTask for CLI output.
/// </summary>
public class SpectreProgressReporter(ProgressTask task, CancellationToken cancellationToken = default)
    : IProgressReporter
{
    private readonly ProgressTask _task = task ?? throw new ArgumentNullException(nameof(task));
    private readonly Lock _incrementLock = new();

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public void ReportProgress(long increment)
    {
        if (increment <= 0)
        {
            return;
        }

        lock (_incrementLock)
        {
            _task.Increment(increment);
        }
    }
}
