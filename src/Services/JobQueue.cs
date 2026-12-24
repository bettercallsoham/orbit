using System.Threading;
using Orbit.Models;

namespace Orbit.Services;

/// <summary>Conservative process-wide scheduling: one heavy job, including Office and Guetzli, at a time.</summary>
internal static class JobQueue
{
    private static readonly SemaphoreSlim Slot = new(1);
    private static readonly object Sync = new();
    private static readonly HashSet<CancellationTokenSource> Pending = new();
    internal static int ActiveCount { get { lock (Sync) return Pending.Count; } }
    internal static void CancelAll() { lock (Sync) foreach (var job in Pending) job.Cancel(); }

    internal static async Task<ConversionJob> RunAsync(Func<CancellationToken, Task<ConversionJob>> execute,
        CancellationToken token, Action<JobState>? state)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (Sync) Pending.Add(cancellation);
        bool entered = false;
        try
        {
            state?.Invoke(JobState.Queued);
            await Slot.WaitAsync(cancellation.Token);
            entered = true;
            cancellation.Token.ThrowIfCancellationRequested();
            state?.Invoke(JobState.Running);
            return await execute(cancellation.Token);
        }
        finally
        {
            if (entered) Slot.Release();
            lock (Sync) Pending.Remove(cancellation);
        }
    }
}
