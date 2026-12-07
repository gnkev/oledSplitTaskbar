using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Performs work-area changes (<see cref="WorkArea.Set"/>) on a dedicated background thread.
///
/// Re-fitting maximized windows enumerates and moves windows of other processes; doing
/// it here keeps the UI thread (tray menu, cursor polling) responsive. Requests for the
/// same monitor are coalesced: only the most recent target rect is applied.
/// </summary>
internal sealed class WorkAreaWriter : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WinRect> _pending = [];
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private volatile bool _stopping;

    public WorkAreaWriter()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "WorkAreaWriter" };
        _thread.Start();
    }

    /// <param name="monitorBounds">Identifies the monitor (coalescing key).</param>
    /// <param name="workArea">The work area to apply on that monitor.</param>
    public void Request(WinRect monitorBounds, WinRect workArea)
    {
        lock (_gate) _pending[monitorBounds.ToString()] = workArea;
        _signal.Set();
    }

    /// <summary>Drop queued writes for a monitor (e.g. right before a synchronous restore).</summary>
    public void Cancel(WinRect monitorBounds)
    {
        lock (_gate) _pending.Remove(monitorBounds.ToString());
    }

    private void Run()
    {
        while (!_stopping)
        {
            _signal.WaitOne();
            if (_stopping) break;

            List<WinRect> batch;
            lock (_gate)
            {
                batch = [.. _pending.Values];
                _pending.Clear();
            }

            foreach (var r in batch)
            {
                try
                {
                    WorkArea.Set(r);
                }
                catch (Exception ex)
                {
                    Log.Error("SPI_SETWORKAREA threw", ex);
                }
            }
        }
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        lock (_gate) _pending.Clear();
        _signal.Set();
        // If a broadcast is stuck on a hung app, don't wait forever. The event is
        // deliberately not disposed: the thread may still touch it if Join times out.
        _thread.Join(1500);
    }
}
