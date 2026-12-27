using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HDRPeakLock;

// A successful DisplayConfigSetDeviceInfo can precede a long delay in presentation.
// Observe presentation off the UI thread and stop automatic writes on a slow response.
sealed class DisplayGuard(Action<string, int> write, Func<int>? flush = null)
{
    [DllImport("dwmapi", ExactSpelling = true)]
    static extern int DwmFlush();

    internal const int LimitMs = 250;
    readonly Func<int> present = flush ?? DwmFlush;
    Task<bool>? probe;
    bool slowWrite;

    public void Write(string id, int level)
    {
        long start = Stopwatch.GetTimestamp();
        try { write(id, level); }
        finally
        {
            slowWrite |= Stopwatch.GetElapsedTime(start).TotalMilliseconds >= LimitMs;
            probe ??= Task.Run(() =>
            {
                long began = Stopwatch.GetTimestamp();
                for (int i = 0; i < 2; i++)
                {
                    if (present() < 0) return false;
                    if (Stopwatch.GetElapsedTime(began).TotalMilliseconds >= LimitMs) return true;
                }
                return false;
            });
        }
    }

    // Called by the single writer after each operation, including failed operations.
    public async Task<bool> WasSlowAsync()
    {
        var pending = probe;
        bool slow = slowWrite;
        probe = null;
        slowWrite = false;
        if (pending == null || slow) return slow;
        try { return await pending.WaitAsync(TimeSpan.FromMilliseconds(LimitMs)).ConfigureAwait(false); }
        catch (TimeoutException) { return true; }
    }
}
