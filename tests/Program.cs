using HDRPeakLock;
using Microsoft.Win32;

static class Tests
{
    static int count;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine($"PASS {++count} {name}");
    }

    static void Fails(Action run, string text)
    {
        try { run(); }
        catch (InvalidOperationException e) when (e.Message.Contains(text)) { Check(true, text); return; }
        throw new Exception("Expected failure " + text);
    }

    static void Checksum(byte[] data, int start, int end) =>
        data[end] = unchecked((byte)-data[start..end].Sum(b => b));

    [STAThread]
    static void Main(string[] args)
    {
        var command = LoginStartup.Command(@"C:\HDR 工具\HDRPeakLock.exe");
        Check(command == "\"C:\\HDR 工具\\HDRPeakLock.exe\" --watch", "quoted watch command");
        string testKey = $@"Software\HDRPeakLock-Test-{Guid.NewGuid():N}";
        using (var key = Registry.CurrentUser.CreateSubKey(testKey, true, RegistryOptions.Volatile))
        {
            try
            {
                Check(!LoginStartup.Matches(key, command), "startup initially unchecked");
                key.SetValue("Other", "keep");
                LoginStartup.Set(key, command, true);
                Check(key.GetValue("HDRPeakLock") as string == command, "register --watch");
                Check(LoginStartup.Matches(key, command.ToUpperInvariant()), "startup path case");
                LoginStartup.Set(key, command, false);
                Check(key.GetValue("HDRPeakLock") == null && key.GetValue("Other") as string == "keep", "unregister only this app");
                key.SetValue("HDRPeakLock", "old");
                LoginStartup.Set(key, command, false);
                Check(key.GetValue("HDRPeakLock") as string == "old", "preserve different registration");
                LoginStartup.Set(key, command, true);
                Check(LoginStartup.Matches(key, command), "update moved executable");
                Fails(() => LoginStartup.Set(key, new string('x', 261), true), "启动命令过长");
            }
            finally { Registry.CurrentUser.DeleteSubKey(testKey); }
        }
        byte[] data = new byte[256];
        Array.Fill(data, (byte)255, 1, 6);
        data[126] = 2;
        Checksum(data, 0, 127);
        byte[] hdr = [0xe6,6,5,1,143,106,2];
        data[128] = 2;
        data[130] = 11;
        hdr.CopyTo(data, 132);
        Checksum(data, 128, 255);
        Check(Edid.Peak(data) is > 1107 and < 1108, "CTA");
        data[135]++;
        Check(Edid.Peak(data) == null, "invalid checksum");
        Array.Clear(data, 128, 128);
        new byte[] {0x70,32,121,2,0,129,0,7}.CopyTo(data,128);
        hdr.CopyTo(data,136);
        Checksum(data,129,254);
        Checksum(data,128,255);
        Check(Edid.Peak(data) is > 1107 and < 1108, "padded DisplayID");
        data[135] = 255;
        Checksum(data,129,254);
        Checksum(data,128,255);
        Check(Edid.Peak(data) == null, "invalid nested length");

        var start = new Reading("test", "display", 100, true, 1062.89, 1107.13, 6000, true);
        var r = start;
        int writes = 0;
        void Set(string id, int w)
        {
            writes++;
            r = r with { White = w, Peak = start.Peak * w / start.White };
        }
        var engine = new Calibration(() => r, Set, _ => throw new Exception("unexpected frame wait"));
        Reading Run(double goal) => engine.Run(r, goal, default);
        Check(Run(1107) == start, "already at closest upper bound");
        Check(Run(1063) == start && writes == 0, "limit and tolerance avoid writes");
        Check(Math.Abs(Run(975).Peak - 975) < 1 && writes == 1, "proportional correction");
        engine.Restore(start);
        Check(r == start, "undo");
        Set(start.Id, 5675);
        Check(Run(1107).White == 6000 && r.White == 6000, "keep 480 nits when EDID is unreachable");
        Check(Run(1060).White < 6000 && Math.Abs(r.Peak - 1060) < .1, "refine inside one percent");
        Check(Run(80).White == 1000 && r.White == 1000, "keep closest lower bound");
        var gap = new Calibration(() => r, (_,w) => r = start with
            { White = w, Peak = w < 4000 ? 700 + (w - 3999) * .1 : 870 + (w - 4000) * .1 }, _ => {});
        r = start with { White = 3998, Peak = 699.9 };
        Check(gap.Run(r, 750, default).White == 3999 && r.White == 3999, "retain best across a discontinuity");
        r = start with { Hdr = false };
        Fails(() => Run(900), "已中止");
        r = start;
        using var cancel = new CancellationTokenSource();
        var abort = new Calibration(() => r, (id, w) => { Set(id,w); cancel.Cancel(); });
        Fails(() => abort.Run(start, 900, cancel.Token), "已恢复");
        Check(r == start, "cancel rolls back");
        var changed = new Calibration(() => r, (id,w) => { Set(id,w); r = r with {Brightness = 80}; }, _ => {});
        Fails(() => changed.Run(start, 900, default), "已恢复");
        Check(r.White == start.White, "brightness change rolls back");
        r = start;
        var stuck = new Calibration(() => r, (_,w) => r = r with { White = w }, _ => {});
        Fails(() => stuck.Run(start, 900, default), "没有按预期变化");
        var broken = new Calibration(() => r, (_,_) => throw new InvalidOperationException("write"), _ => {});
        Fails(() => broken.Run(start, 900, default), "回滚失败");
        var nonlinear = new Calibration(() => r, (_,w) => r = start with { White = w, Peak = start.Peak * Math.Pow(w / 6000d, 2) }, _ => {});
        Check(Math.Abs(nonlinear.Run(start, 800, default).Peak - 800) <= 8, "binary fallback");
        r = start;
        int autoWrites = 0;
        var automatic = new Calibration(() => r, (_, w) =>
        {
            autoWrites++;
            r = start with { White = w, Peak = start.Peak * Math.Pow(w / 6000d, 1.1) };
        });
        automatic.Run(start, 1062.5, default, true);
        Check(autoWrites == 0, "avoid tiny automatic corrections");
        var oneStep = automatic.Run(start, 800, default, true);
        Check(autoWrites == 1 && Math.Abs(oneStep.Peak - 800) < Math.Abs(start.Peak - 800), "one automatic probe");
        r = start;
        int settled = 0, slowWrites = 0;
        var pollingEngine = new Calibration(() => r, (_, w) =>
        {
            slowWrites++;
            r = start with { White = w, Peak = start.Peak * Math.Pow(w / 6000d, 1.1) };
        }, settle: () => settled++);
        var refined = pollingEngine.Run(start,800,default,true);
        Check(slowWrites > 1 && Math.Abs(refined.Peak - 800) < .2, "pollingEngine auto refines nonlinear peak");
        Check(settled >= slowWrites && settled >= 2, "pollingEngine reads and final confirmation");
        r = oneStep;
        using var blocked = new ManualResetEventSlim();
        var guard = new DisplayGuard((_, _) => {}, () => { blocked.Wait(1500); return 0; });
        guard.Write("test", 5000);
        Check(guard.WasSlowAsync().GetAwaiter().GetResult(), "compositor timeout pauses writes");
        blocked.Set();
        Check(!guard.WasSlowAsync().GetAwaiter().GetResult(), "no probe without writes");
        guard.Write("test", 5000);
        Check(!guard.WasSlowAsync().GetAwaiter().GetResult(), "responsive compositor");
        var low = start with { White = 5950, Peak = 1054.03, RefreshHz = 240 };
        r = low;
        int probes = 0, framesWaited = 0;
        var delayed = new Calibration(() => r, (_, w) =>
        {
            probes++;
            Check(w == 6000, "one target write");
        }, _ =>
        {
            framesWaited++;
            r = framesWaited == 1 ? low with { White = 6000 } : start;
        });
        var applied = delayed.Run(low, 1107, default);
        Check(applied == start && probes == 1 && framesWaited == 2, "retry stale white then stale DXGI without rewriting");
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var verifier = new Calibration(() => r, Set, _ => { entered.Set(); release.Wait(2000); });
        var verifying = verifier.VerifyAsync(applied, default);
        Check(entered.Wait(1000) && !verifying.IsCompleted, "verification does not block caller");
        release.Set();
        Check(verifier.Confirm(low, applied, verifying.GetAwaiter().GetResult(), 1107), "stable verification");
        Check(!verifier.Confirm(low, applied, applied with { Peak = 1040 }, 1107), "reject drift");
        int beforeWrites = writes;
        r = start with { White = 5700 };
        Check(verifier.RestoreIfCurrent(low, applied, default) == null && writes == beforeWrites, "preserve later white change");
        r = start with { Brightness = 90 };
        Check(verifier.RestoreIfCurrent(low, applied, default) == null && writes == beforeWrites, "preserve later brightness");
        r = start with { Peak = 1040 };
        Check(verifier.RestoreIfCurrent(low, applied, default)?.White == low.White, "guarded rollback");
        using var superseded = new CancellationTokenSource();
        var stale = new Calibration(() => r, Set, _ => superseded.Cancel());
        try { stale.VerifyAsync(applied, superseded.Token).GetAwaiter().GetResult(); throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { Check(true, "superseded verification"); }
        var monitor = new MonitorTrigger();
        Check(!monitor.Observe(start,1107,0) && monitor.NeedsCheck, "schedule fast confirmation");
        Check(!monitor.Observe(start,1107,249) && monitor.Observe(start,1107,250) && !monitor.Observe(start,1107,600), "one attempt per stable state");
        Check(!monitor.Observe(start,1107,650,true) && !monitor.NeedsCheck, "duplicate notification");
        var next = start with { Brightness = 50 };
        var polling = new MonitorTrigger();
        Check(!polling.Observe(start,1107,0,delayed:true) && !polling.Observe(next,1107,2000,delayed:true),
            "delayed mode waits through brightness changes");
        Check(polling.Observe(next with { Peak = 1250 },1107,4000,delayed:true) &&
            !polling.Observe(next,1107,6000,delayed:true), "two matching brightness polls trigger once");
        Check(monitor.Observe(next,1107,700,true) && !monitor.NeedsCheck, "first event triggers immediately");
        Check(!monitor.Observe(next,1107,701,true), "same brightness does not repeat");
        var frames = new FrameEvents();
        frames.Notify();
        Check(frames.Pending && frames.Remaining(0,240) == 0, "no initial frame delay");
        frames.Begin(0);
        long interval = FrameEvents.Interval(240);
        Check(Math.Abs(interval * 1000d / System.Diagnostics.Stopwatch.Frequency - 4.166667) < .001, "240 Hz frame");
        Check(FrameEvents.Interval(0) == FrameEvents.Interval(60) &&
            FrameEvents.Interval(59.94) > FrameEvents.Interval(60), "fractional and unknown refresh");
        for (int i = 0; i < 50; i++) frames.Notify();
        Check(frames.Pending && frames.Remaining(interval - 1,240) == 1 &&
            frames.Remaining(interval,240) == 0, "burst does not extend frame");
        frames.Begin(interval);
        Check(!frames.Pending && frames.Remaining(2 * interval,60) > 0, "consume latest and adapt refresh");
        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + interval;
        FrameEvents.WaitUntil(deadline);
        Check(System.Diagnostics.Stopwatch.GetTimestamp() >= deadline, "frame timer");
        Check(!monitor.Observe(next with { Brightness = null },1107,1500) && !monitor.NeedsCheck, "missing WMI");
        Check(!monitor.Observe(next,1107,2000) && monitor.Observe(next,1107,4000), "polling fallback");
        Check(!monitor.Observe(start,1107,4200) &&
            !monitor.Observe(start with { Peak = 1200 },1107,4450) &&
            !monitor.Observe(start,1107,4700) && monitor.Observe(start,1107,4950), "wait for DXGI transition");
        monitor.AfterStall(5000);
        Check(!monitor.Observe(next,1107,5100,true) && monitor.NeedsCheck, "slow write defers new event");
        var latest = next with { Brightness = 60 };
        Check(!monitor.Observe(latest,1107,6000,true) && !monitor.Observe(latest,1107,9999),
            "cooldown blocks events and polling");
        Check(monitor.Observe(latest,1107,10000) && !monitor.Observe(latest,1107,10001,true),
            "resume once with latest stable brightness");
        monitor.AfterStall(11000);
        Check(!monitor.Observe(latest,1107,16000,true) && monitor.Observe(start,1107,16001,true),
            "stall preserves handled setting and future events");
        Check(Tray.Labels(start) == ("100", "100"), "tray maximum");
        Check(Tray.Labels(next with { Hdr = false }) == ("50", "--"), "HDR off");
        Check(Tray.Labels(null) == ("--", "--"), "missing display");
        Check(Tray.Labels(start with { Brightness = null, White = 1000 }) == ("--", "0"), "slider minimum");
        Check(Tray.Labels(next with { White = 3500 }) == ("50", "50"), "slider midpoint");
        Check(Tray.Labels(next with { White = 5675 }) == ("50", "94"), "round half step up");
        Check(Tray.Labels(next with { White = 5674 }) == ("50", "93"), "round below half down");
        string tip = Tray.Tooltip(start, true, "已保留最接近值（超出 ±1%）\n额外信息", start.EdidPeak);
        Console.WriteLine(tip);
        Check(tip.Contains("系统亮度 100%") && tip.Contains("HDR 内容亮度 100") &&
            tip.Contains("EDID 目标") && tip.Contains("偏差") && tip.EndsWith("已保留最接近值"), "multiline status");
        Check(Tray.Tooltip(next, false, "只读", 900).Contains("自定义"), "custom goal");
        Check(Tray.Tooltip(next with { Hdr = false }, true, "等待", 900).Contains("HDR 已关闭"), "HDR off tooltip");
        unsafe
        {
            var packet = Tray.Packet(1, 2, tip);
            Check(packet.Size == 952 && (byte*)packet.Tip - (byte*)&packet == 40, "x64 NOTIFYICONDATAW v2 layout");
            Check(new string(packet.Tip) == tip, "native UTF-16 tooltip");
            string longTip = Tray.Tooltip(null, true, new string('测', 200), null);
            var full = Tray.Packet(1, 2, longTip);
            Check(longTip.Length == 127 && full.Tip[127] == 0 && new string(full.Tip) == longTip, "terminated full tooltip");
        }
        if (args is ["--display"])
        {
            try
            {
                var panel = HDRPeakLock.Panel.Read();
                Check(!string.IsNullOrWhiteSpace(panel.Adapter), $"panel adapter {panel.Adapter}");
                var samples = Enumerable.Range(0, 8).AsParallel().Select(_ => HDRPeakLock.Panel.Read()).ToArray();
                Check(samples.All(s => s.Id == panel.Id && s.Adapter == panel.Adapter && s.Device == panel.Device),
                    "concurrent panel queries stay on the same adapter");
                Dxgi.Invalidate();
                var again = HDRPeakLock.Panel.Read();
                Check(again.Id == panel.Id && again.Adapter == panel.Adapter, "rebind after display notification");
            }
            finally { Dxgi.Close(); }
        }
        if (args is ["--preview", var path])
        {
            using var image = new Bitmap(540, 180);
            using var g = Graphics.FromImage(image);
            g.Clear(Color.FromArgb(225,230,235));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            int x = 12;
            foreach (var (size, top, bottom) in new[] { (16,"100","100"), (20,"65","94"), (24,"80","50"), (32,"5","--") })
            {
                nint handle = Tray.MakeIcon(size,top,bottom);
                using var icon = Icon.FromHandle(handle);
                using var bmp = icon.ToBitmap();
                g.DrawImage(bmp,x,12,120,120);
                g.DrawImageUnscaled(bmp,x+50,140);
                x += 132;
                Tray.DestroyIcon(handle);
            }
            image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }

    }
}
