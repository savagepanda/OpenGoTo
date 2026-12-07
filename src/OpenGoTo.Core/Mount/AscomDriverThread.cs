using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;

namespace OpenGoTo.Core.Mount;

/// <summary>
/// Runs every call into an ASCOM driver on one thread, in order. COM drivers must be called from the
/// single-threaded apartment that created them; .NET's blocking waits on an STA thread pump COM messages.
/// Used by the mount and the camera.
/// </summary>
internal sealed class AscomDriverThread : IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly string _notConnected;

    public AscomDriverThread(string name, bool sta, string notConnected = "The telescope is not connected.")
    {
        _notConnected = notConnected;
        var thread = new Thread(() => { foreach (var work in _queue.GetConsumingEnumerable()) work(); })
        {
            IsBackground = true,
            Name = name,
        };
        if (sta && OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> RunAsync<T>(Func<T> call)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try { tcs.SetResult(call()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
        }
        catch (InvalidOperationException)
        {
            tcs.SetException(new IOException(_notConnected));
        }
        return tcs.Task;
    }

    public void Dispose() => _queue.CompleteAdding();

    /// <summary>Turns driver exceptions into the ones the app handles: IOException for lost contact, InvalidOperationException for refusals.</summary>
    public static async Task<T> Translate<T>(Task<T> task, string deviceName)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (InvalidOperationException or IOException or TimeoutException or OperationCanceledException))
        {
            if (ex is HttpRequestException or SocketException or ASCOM.NotConnectedException or System.Runtime.InteropServices.COMException)
                throw new IOException(ex.Message, ex);
            throw new InvalidOperationException($"{deviceName}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new TimeoutException($"{deviceName} didn't answer in time.", ex); // HTTP timeouts in the Alpaca client
        }
    }
}
