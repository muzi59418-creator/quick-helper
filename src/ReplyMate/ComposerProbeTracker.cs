using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ReplyMate;

internal enum ComposerProbeState { Waiting, Unavailable, Completed }

internal readonly record struct ComposerProbeResult<T>(ComposerProbeState State, T? Composer = null) where T : class;

internal sealed class ComposerProbeTracker<T>(Func<TargetWindow, Task<T?>> startProbe, TimeSpan deadline) where T : class
{
    // UI Automation calls cannot be interrupted. Keep their slots until the actual
    // calls finish, including calls from windows selected manually.
    internal const int MaximumPendingProbes = 8;

    sealed class PendingProbe(Task<T?> operation)
    {
        public Task<T?> Operation { get; } = operation;
        public bool TimedOut { get; set; }
    }

    readonly Dictionary<int, PendingProbe> pending = new();
    readonly object gate = new();

    public async Task<ComposerProbeResult<T>> ObserveAsync(TargetWindow target)
    {
        PendingProbe probe;
        lock (gate)
        {
            foreach (var pair in pending.ToArray())
            {
                if (!pair.Value.TimedOut || !pair.Value.Operation.IsCompleted) continue;
                _ = pair.Value.Operation.Exception; // Observe any late provider failure.
                pending.Remove(pair.Key);
            }

            if (pending.TryGetValue(target.ProcessId, out var existing))
                return new(existing.TimedOut ? ComposerProbeState.Unavailable : ComposerProbeState.Waiting);
            if (pending.Count >= MaximumPendingProbes) return new(ComposerProbeState.Unavailable);

            probe = new PendingProbe(startProbe(target));
            pending.Add(target.ProcessId, probe);
        }

        try
        {
            var composer = await probe.Operation.WaitAsync(deadline).ConfigureAwait(false);
            lock (gate) pending.Remove(target.ProcessId);
            return new(ComposerProbeState.Completed, composer);
        }
        catch (TimeoutException)
        {
            lock (gate) probe.TimedOut = true;
            return new(ComposerProbeState.Unavailable);
        }
        catch
        {
            lock (gate) pending.Remove(target.ProcessId);
            return new(ComposerProbeState.Completed);
        }
    }
}
