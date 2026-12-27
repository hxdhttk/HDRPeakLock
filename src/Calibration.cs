using System.Diagnostics;

namespace HDRPeakLock;

sealed class RollbackFailure(string message) : InvalidOperationException(message);

sealed class Calibration(Func<Reading> read, Action<string,int> write, Action<long>? waitUntil = null,
    Action? settle = null)
{
    public const int Min = 1000, Max = 6000;
    readonly Action<long> wait = waitUntil ?? FrameEvents.WaitUntil;
    readonly Dictionary<(string,int?,double), int> cache = new();

    static void Validate(Reading r, Reading expected)
    {
        if (r.Id != expected.Id || !r.Hdr || r.White is < Min or > Max ||
            !double.IsFinite(r.Peak) || r.Peak <= 0 || r.Brightness != expected.Brightness ||
            r.EdidPeak != expected.EdidPeak)
            throw new InvalidOperationException("内屏、亮度或 HDR 状态变化，已中止");
    }

    // Retry reads, never the write. A slow read already consumes part or all of a frame.
    Reading Apply(Reading previous, int level, CancellationToken token, bool restoring = false)
    {
        token.ThrowIfCancellationRequested();
        write(previous.Id, level);
        settle?.Invoke();
        long frame = FrameEvents.Interval(previous.RefreshHz);
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            long next = Stopwatch.GetTimestamp() + frame;
            var sample = read();
            token.ThrowIfCancellationRequested();
            if (sample.Id != previous.Id || !sample.Hdr)
                throw new InvalidOperationException("输出或 HDR 状态变化，已中止");
            if (!restoring) Validate(sample, previous);
            if (sample.White == level && (restoring ||
                (sample.Peak - previous.Peak) * (level - previous.White) > 0))
                return sample;
            if (settle != null || attempt >= 120 || next > deadline || Stopwatch.GetTimestamp() >= deadline)
                throw new InvalidOperationException(sample.White != level
                    ? "白电平回读不一致" : "DXGI 峰值没有按预期变化");
            wait(next);
        }
    }

    public Reading Restore(Reading original) => Apply(original, original.White, default, restoring: true);

    internal static bool SameSetting(Reading a, Reading b) =>
        a.Id == b.Id && b.Hdr && a.Brightness == b.Brightness && a.White == b.White && a.EdidPeak == b.EdidPeak;

    // Read-only worker. Only the owner of the current operation may accept or roll back a result.
    public Task<Reading> VerifyAsync(Reading applied, CancellationToken token)
    {
        long next = Stopwatch.GetTimestamp() + FrameEvents.Interval(applied.RefreshHz);
        return Task.Run(() =>
        {
            wait(next);
            token.ThrowIfCancellationRequested();
            var check = read();
            token.ThrowIfCancellationRequested();
            return check;
        }, token);
    }

    public bool Confirm(Reading before, Reading applied, Reading check, double goal)
    {
        if (!SameSetting(applied, check)) return false;
        if (!double.IsFinite(check.Peak) || Math.Abs(check.Peak - applied.Peak) > applied.Peak * 0.001 ||
            Math.Abs(check.Peak - goal) > Math.Abs(before.Peak - goal))
            return false;
        if (check.Brightness != null) cache[(check.Id, check.Brightness, goal)] = check.White;
        return true;
    }

    public Reading? RestoreIfCurrent(Reading before, Reading applied, CancellationToken token)
    {
        if (!SameSetting(applied, read())) return null;
        return Apply(before, before.White, token, restoring: true);
    }

    public Reading Run(Reading expected, double goal, CancellationToken token, bool automatic = false)
    {
        if (!double.IsFinite(goal) || goal is < 80 or > 10000)
            throw new InvalidOperationException("目标峰值无效");
        var start = read();
        Validate(start, expected);
        if (start.White != expected.White) throw new InvalidOperationException("白电平已变化，请刷新后重试");
        var key = (start.Id, start.Brightness, goal);
        var current = start;
        var best = start;
        Reading? below = null, above = null;
        double Error(Reading value) => Math.Abs(value.Peak - goal);
        bool changed = false;
        try
        {
            bool singleProbe = automatic && settle == null;
            for (int i = 0; i < (singleProbe ? 1 : 8); i++)
            {
                token.ThrowIfCancellationRequested();
                // Stop within half a raw white-level step under the proportional model.
                if (Error(current) <= current.Peak / (2 * current.White)) break;
                if (singleProbe && Error(current) <= goal * 0.001) break;
                if (current.Peak < goal) below = current;
                else above = current;
                int low = below?.White + 1 ?? Min;
                int high = above?.White - 1 ?? Max;
                if (low > high) break;
                double estimate = current.White * goal / current.Peak;
                if (below != null && above != null)
                    estimate = below.White + (goal - below.Peak) * (above.White - below.White)
                        / (above.Peak - below.Peak);
                int next = (int)Math.Clamp(Math.Round(estimate), low, high);
                if (i >= 4 && above != null && below != null) next = (low + high) / 2;
                if (i == 0 && cache.TryGetValue(key, out int saved) && saved >= low && saved <= high)
                    next = saved;
                changed = true;
                var sample = Apply(current, next, token);
                current = sample;
                if (Error(sample) < Error(best)) best = sample;
            }
            token.ThrowIfCancellationRequested();
            if (!changed) return start;
            if (settle != null)
            {
                if (current.White != best.White) write(start.Id, best.White);
                settle();
                var check = read();
                Validate(check, start);
                token.ThrowIfCancellationRequested();
                if (check.White != best.White || Math.Abs(check.Peak - best.Peak) > best.Peak * .001 ||
                    (check.White != start.White && Error(check) > Error(start)))
                    throw new InvalidOperationException("峰值未稳定");
                if (check.Brightness != null) cache[key] = check.White;
                return check;
            }
            if (current.White != best.White) best = Apply(current, best.White, token);
            token.ThrowIfCancellationRequested();
            return best;
        }
        catch (Exception error) when (changed)
        {
            try { Restore(start); }
            catch (Exception rollback)
            {
                throw new RollbackFailure($"{error.Message}。回滚失败，原白电平 {start.Nits:F2} nits。{rollback.Message}");
            }
            throw new InvalidOperationException($"{error.Message}。已恢复至 {start.Nits:F2} nits");
        }
    }
}

sealed class MonitorTrigger
{
    public const int StableMs = 250;
    public const int PollMs = 2000;
    public const int CooldownMs = 5000;
    long resumeAt;
    public void AfterStall(long now) => resumeAt = now + CooldownMs;
    long since;
    double peak;
    int white;
    (string, int, double)? pending, handled;
    public bool NeedsCheck => pending != null && pending != handled;
    public void Reset() => pending = handled = null;

    public bool Observe(Reading r, double? goal, long now, bool immediate = false, bool delayed = false)
    {
        if (!r.Hdr || r.Brightness == null || goal == null || !double.IsFinite(r.Peak) || r.Peak <= 0)
        {
            Reset();
            return false;
        }
        var key = (r.Id, r.Brightness.Value, goal.Value);
        // Keep sampling during cooldown. Only the latest stable setting can run.
        if (!delayed && immediate && now >= resumeAt)
        {
            pending = null;
            if (handled == key) return false;
            handled = key;
            return true;
        }
        // WMI can report the new brightness before DXGI updates its metadata.
        if (pending != key || (!delayed && (r.White != white || Math.Abs(r.Peak - peak) > peak * 0.001)))
        {
            pending = key;
            peak = r.Peak;
            white = r.White;
            since = now;
            return false;
        }
        if (handled == key || now < resumeAt || (!delayed && now - since < StableMs)) return false;
        handled = key;
        return true;
    }
}
