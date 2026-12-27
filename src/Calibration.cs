namespace HDRPeakLock;

sealed class RollbackFailure(string message) : InvalidOperationException(message);

sealed class Calibration(Func<Reading> read, Action<string,int> write, Action settle)
{
    public const int Min = 1000, Max = 6000;
    readonly Dictionary<(string,int?,double), int> cache = new();

    static void Validate(Reading r, Reading expected)
    {
        if (r.Id != expected.Id || !r.Hdr || r.White is < Min or > Max ||
            !double.IsFinite(r.Peak) || r.Peak <= 0 || r.Brightness != expected.Brightness ||
            r.EdidPeak != expected.EdidPeak)
            throw new InvalidOperationException("内屏、亮度或 HDR 状态变化，已中止");
    }

    public void Restore(Reading original)
    {
        write(original.Id, original.White);
        settle();
        var r = read();
        if (r.Id != original.Id || r.White != original.White)
            throw new InvalidOperationException("无法确认白电平已恢复");
    }

    public Reading Run(Reading expected, double goal, CancellationToken token)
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
            for (int i = 0; i < 8; i++)
            {
                token.ThrowIfCancellationRequested();
                // Stop within half a raw white-level step under the proportional model.
                if (Error(current) <= current.Peak / (2 * current.White)) break;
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
                write(start.Id, next);
                settle();
                var sample = read();
                Validate(sample, start);
                if (sample.White != next) throw new InvalidOperationException("白电平回读不一致");
                if ((sample.Peak - current.Peak) * (next - current.White) <= 0)
                    throw new InvalidOperationException("DXGI 峰值没有按预期变化");
                current = sample;
                if (Error(sample) < Error(best)) best = sample;
            }
            token.ThrowIfCancellationRequested();
            if (!changed) return start;
            if (current.White != best.White) write(start.Id, best.White);
            settle();
            var check = read();
            Validate(check, start);
            token.ThrowIfCancellationRequested();
            if (check.White != best.White || Math.Abs(check.Peak - best.Peak) > best.Peak * 0.001
                || (check.White != start.White && Error(check) > Error(start)))
                throw new InvalidOperationException("峰值未稳定");
            if (start.Brightness != null) cache[key] = check.White;
            return check;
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
    (string, int, double)? pending, handled;
    public void Reset() => pending = handled = null;

    public bool Observe(Reading r, double? goal)
    {
        if (!r.Hdr || r.Brightness == null || goal == null)
        {
            Reset();
            return false;
        }
        var key = (r.Id, r.Brightness.Value, goal.Value);
        if (pending != key) { pending = key; return false; }
        if (handled == key) return false;
        handled = key;
        return true;
    }
}
