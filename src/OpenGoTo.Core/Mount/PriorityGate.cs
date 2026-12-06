namespace OpenGoTo.Core.Mount;

/// <summary>
/// Lets one caller in at a time, like a <see cref="SemaphoreSlim"/> of one, but callers marked urgent
/// go ahead of everyone else waiting. The mount's connection carries one request at a time, and on a
/// slow WiFi link an arrow button's move or stop shouldn't queue behind the routine position reads.
/// Callers of the same priority keep their order.
/// </summary>
public sealed class PriorityGate
{
    private readonly Lock _sync = new();
    private readonly LinkedList<TaskCompletionSource> _urgent = new();
    private readonly LinkedList<TaskCompletionSource> _normal = new();
    private bool _busy;

    /// <summary>Waits until this caller holds the gate. Every successful wait must be followed by one <see cref="Release"/>.</summary>
    public Task WaitAsync(bool urgent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource tcs;
        LinkedListNode<TaskCompletionSource> node;
        lock (_sync)
        {
            if (!_busy)
            {
                _busy = true;
                return Task.CompletedTask;
            }
            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            node = (urgent ? _urgent : _normal).AddLast(tcs);
        }
        if (!ct.CanBeCanceled) return tcs.Task;
        var registration = ct.Register(() =>
        {
            bool removed;
            lock (_sync)
            {
                removed = node.List is not null;
                if (removed) node.List!.Remove(node);
            }
            // Not in a queue any more means Release handed it the gate: it keeps it, and its caller releases.
            if (removed) tcs.TrySetCanceled(ct);
        });
        tcs.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return tcs.Task;
    }

    /// <summary>Hands the gate to the next waiter, urgent ones first.</summary>
    public void Release()
    {
        TaskCompletionSource? next;
        lock (_sync)
        {
            var queue = _urgent.First is not null ? _urgent : _normal.First is not null ? _normal : null;
            if (queue is null)
            {
                _busy = false;
                return;
            }
            next = queue.First!.Value;
            queue.RemoveFirst();
        }
        next.TrySetResult();
    }
}
