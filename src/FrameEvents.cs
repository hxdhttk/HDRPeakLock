using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HDRPeakLock;

// UI-thread state. A burst has one leading sample and at most one pending sample.
// Later notifications never push the next deadline farther into the future.
sealed class FrameEvents
{
    long? lastStart;
    public bool Pending { get; private set; }
    public void Notify() => Pending = true;

    public static long Interval(double hz) =>
        (long)Math.Ceiling(Stopwatch.Frequency / (hz is >= 1 and <= 2000 ? hz : 60));

    public long Remaining(long now, double hz) =>
        lastStart is long start ? Math.Max(0, start + Interval(hz) - now) : 0;

    public void Begin(long now)
    {
        Pending = false;
        lastStart = now;
    }

    // WM_TIMER has a 10 ms minimum. Use a one-shot high-resolution timer only
    // for collisions, without changing the system timer resolution.
    [DllImport("kernel32")]
    static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32")]
    static extern int SetWaitableTimer(SafeWaitHandle timer, in long due, int period, nint callback, nint arg, int resume);
    [DllImport("kernel32")]
    static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);

    public static void WaitUntil(long deadline)
    {
        using var timer = CreateWaitableTimerExW(0, 0, 2, 0x100002);
        long left = deadline - Stopwatch.GetTimestamp();
        if (left <= 0) return;
        long due = -(long)Math.Ceiling(left * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        int ms = (int)Math.Ceiling(left * 1000d / Stopwatch.Frequency);
        if (timer.IsInvalid || SetWaitableTimer(timer, due, 0, 0, 0, 0) == 0)
            Thread.Sleep(ms);
        else
            WaitForSingleObject(timer, (uint)ms + 10);
    }
}
