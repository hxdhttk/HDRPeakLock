using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static HDRPeakLock.Native;

namespace HDRPeakLock;

sealed class Dashboard : SynchronizationContext
{
    const string Title = "HDR Peak Lock";
    const uint BrightnessChanged = 0x8003;
    const int PollTimer = 1, RefreshTimer = 2;
    readonly FrameEvents events = new();
    bool waitingForFrame, verifyEvent;
    const int Manual = 101, Auto = 102, Undo = 103, Hide = 104, Custom = 105, Target = 106,
        Open = 107, Exit = 108, Startup = 109, Immediate = 110;
    const string Settings = @"HKEY_CURRENT_USER\Software\HDRPeakLock";
    bool immediate;
    readonly DisplayGuard guard = new(Panel.Write);
    readonly Calibration engine, delayedEngine;
    Dashboard()
    {
        engine = new(Panel.Read, guard.Write);
        delayedEngine = new(() => { Dxgi.Invalidate(); return Panel.Read(); }, guard.Write,
            settle: () => Thread.Sleep(300));
    }
    readonly MonitorTrigger trigger = new();
    readonly SystemTheme theme = new();
    readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
    readonly Dictionary<int,nint> controls = new();
    readonly uint taskbar = RegisterWindowMessageW("TaskbarCreated");
    static Dashboard instance = null!;
    nint window, normal, large;
    Tray tray = null!;
    Reading? last, original, authorized;
    CancellationTokenSource? job, verification;
    bool enabled, sampling, confirming, quitting;
    string status = "只读监测中。校准会修改 Windows SDR 白电平。";
    string error = "正在读取内屏…";
    bool IsCustom => SendMessageW(controls[Custom], 0xf0, 0, 0) == 1;
    double? Goal => IsCustom ? GetDlgItemInt(window, Target, out _, 0) : last?.EdidPeak;
    string AutoLabel => enabled ? "暂停自动校准" : "启用自动校准";

    public override void Post(SendOrPostCallback d, object? state)
    {
        queue.Enqueue((d, state));
        PostMessageW(window, Dispatch, 0, 0);
    }

    public static int Run(bool watch)
    {
        instance = new();
        return instance.Start(watch);
    }

    unsafe int Start(bool watch)
    {
        const string cls = "HDRPeakLockDashboard";
        nint module = GetModuleHandleW(0);
        fixed (char* name = cls)
        {
            var wc = new WindowClass { Name = name, Instance = module, Proc = &Proc,
                Background = 16, Cursor = LoadCursorW(0,32512) };
            if (RegisterClassW(ref wc) == 0) return 4;
        }
        int dpi = GetDpiForSystem();
        int Px(int x) => (x * dpi + 48) / 96;
        const uint style = 0x00CA0000; // caption, system menu, minimize
        var rect = new Rect { Right = Px(540), Bottom = Px(365) };
        AdjustWindowRect(ref rect, style, 0);
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        window = CreateWindowExW(0, cls, Title, style, (GetSystemMetrics(0)-width)/2,
            (GetSystemMetrics(1)-height)/2, width, height, 0, 0, module, 0);
        if (window == 0) return 4;
        // The .NET compiler embeds ApplicationIcon as group resource 32512.
        nint SetIcon(int kind, int metric)
        {
            int size = GetSystemMetrics(metric);
            nint handle = LoadImageW(module, 32512, 1, size, size, 0);
            if (handle != 0) SendMessageW(window, 0x80, kind, handle); // WM_SETICON
            return handle;
        }
        nint smallIcon = SetIcon(0, 49); // SM_CXSMICON
        nint largeIcon = SetIcon(1, 11); // SM_CXICON
        normal = CreateFontW(-Px(14),0,0,0,400,0,0,0,1,0,0,5,0,"Microsoft YaHei UI");
        large = CreateFontW(-Px(34),0,0,0,700,0,0,0,1,0,0,5,0,"Segoe UI");
        void Add(int id, string type, string text, int x, int y, int w, int h, uint extra = 0)
        {
            nint child = CreateWindowExW(0,type,text,0x50000000 | extra,Px(x),Px(y),Px(w),Px(h),
                window,id,module,0);
            controls[id] = child;
            SendMessageW(child, 0x30, id == 2 ? large : normal, 0);
        }
        Add(1,"STATIC","",24,18,496,24);
        Add(2,"STATIC","",22,46,314,52);
        Add(3,"STATIC","",334,61,182,24,2);
        Add(4,"STATIC","",24,105,496,54);
        Add(Custom,"BUTTON","自定义目标 (nits)",24,164,165,28,0x10003);
        Add(Target,"EDIT","1100",200,164,108,27,0x812002 | 0x10000);
        Add(Immediate,"BUTTON","立即响应",340,164,170,28,0x10002);
        SendMessageW(controls[Target], 0xc5, 5, 0);
        Add(5,"STATIC","",24,207,490,81);
        Add(Manual,"BUTTON","立即校准",24,302,110,39,0x10001);
        Add(Auto,"BUTTON",AutoLabel,142,302,138,39,0x10000);
        Add(Undo,"BUTTON","恢复初始值",288,302,114,39,0x10000);
        Add(Hide,"BUTTON","收至托盘",410,302,106,39,0x10000);

        SetSynchronizationContext(this);
        using var icon = new Tray(window);
        tray = icon;
        theme.Apply(window, controls.Values, SystemTheme.ReadDark());
        enabled = watch;
        if (watch) status = "自动校准已开启，等待稳定读数。";
        try { immediate = Registry.GetValue(Settings, "Immediate", 0) is 1; }
        catch (Exception ex) { status = $"读取响应模式失败，使用延迟校准。{ex.Message}"; }
        Render();
        if (!watch) ShowWindow(window, 5);
        SetTimer(window, PollTimer, MonitorTrigger.PollMs, 0);
        var stop = new CancellationTokenSource();
        var watcher = new Thread(() => Wmi.Watch(
            () => PostMessageW(window, BrightnessChanged, 0, 0), stop.Token))
            { IsBackground = true, Name = "Brightness events" };
        watcher.Start();
        Sample();
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.Id is >= 0x100 and <= 0x109 && IsDialogMessageW(window, ref msg) != 0) continue;
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        stop.Cancel();
        if (watcher.Join(50)) stop.Dispose();
        DeleteObject(normal);
        DeleteObject(large);
        if (smallIcon != 0) Tray.DestroyIcon(smallIcon);
        if (largeIcon != 0) Tray.DestroyIcon(largeIcon);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint Proc(nint h, uint m, nint w, nint l)
    {
        var ui = instance;
        if (ui.tray == null) return DefWindowProcW(h,m,w,l);
        switch (m)
        {
            case 0x7e: // WM_DISPLAYCHANGE
            case 0x218 when w is 7 or 18: // resume
                Dxgi.Invalidate();
                break;
            case 0x1a: // WM_SETTINGCHANGE
            case 0x31a: // WM_THEMECHANGED
            case 0x15: // WM_SYSCOLORCHANGE
                ui.theme.Apply(h, ui.controls.Values, SystemTheme.ReadDark());
                break;
            case 0x14 when ui.theme.Dark: // WM_ERASEBKGND
                SystemTheme.Erase(h, w);
                return 1;
            case 0x133 or 0x135 or 0x138 when ui.theme.Dark: // edit, button and static
                return SystemTheme.Color(w, l, l == ui.controls[Target]);
            case Dispatch:
                while (ui.queue.TryDequeue(out var item)) item.Callback(item.State);
                return 0;
            case BrightnessChanged:
                if (ui.enabled && !ui.immediate) return 0;
                ui.verification?.Cancel();
                ui.events.Notify();
                ui.Sample();
                return 0;
            case 0x113:
                if (w == RefreshTimer) KillTimer(h, RefreshTimer);
                else if (ui.verifyEvent && !ui.events.Pending)
                {
                    // Keep a coincident poll from consuming the delayed DXGI check.
                    if (ui.job == null && !ui.sampling) SetTimer(h, RefreshTimer, MonitorTrigger.StableMs, 0);
                    return 0;
                }
                ui.Sample();
                return 0;
            case 0x111:
                if ((int)(w >> 16) == 0) ui.Command((int)w & 0xffff);
                return 0;
            case TrayEvent:
                if (l == 0x203) ui.Command(Open);
                if (l == 0x205) ui.Menu();
                return 0;
            case 0x112 when (w & 0xfff0) == 0xf020: ShowWindow(h,0); return 0;
            case 0x10: ui.Close(); return 0;
            case 2: PostQuitMessage(0); return 0;
        }
        if (m == ui.taskbar && m != 0) ui.tray.Update(ui.last, ui.enabled, ui.status, ui.Goal, true);
        return DefWindowProcW(h,m,w,l);
    }

    void Close()
    {
        quitting = true;
        verification?.Cancel();
        KillTimer(window,PollTimer);
        KillTimer(window,RefreshTimer);
        if (job != null) job.Cancel();
        else DestroyWindow(window);
    }

    void Menu()
    {
        nint menu = CreatePopupMenu();
        void Item(int id, string text) => AppendMenuW(menu,
            controls.TryGetValue(id, out var child) && IsWindowEnabled(child) == 0 ? 3u : 0u, id, text);
        Item(Open,"显示面板");
        Item(Manual,"立即校准");
        Item(Auto,AutoLabel);
        AppendMenuW(menu,(immediate ? 8u : 0u) | (job != null ? 3u : 0u),Immediate,"立即响应");
        Item(Undo,"恢复初始值");
        AppendMenuW(menu,0x800,0,"");
        bool startup = false;
        try
        {
            startup = LoginStartup.IsEnabled();
            AppendMenuW(menu,startup ? 0x8u : 0u,Startup,"开机自启（后台自动校准）");
        }
        catch (Exception ex)
        {
            AppendMenuW(menu,3,Startup,"开机自启（无法读取）");
            status = $"读取启动项失败。{ex.Message}";
            Render();
        }
        Item(Exit,"退出");
        GetCursorPos(out var point);
        SetForegroundWindow(window);
        int id = TrackPopupMenu(menu,0x102,point.X,point.Y,0,window,0);
        DestroyMenu(menu);
        PostMessageW(window,0,0,0);
        if (id == Startup && !quitting)
        {
            try { LoginStartup.SetEnabled(!startup); }
            catch (Exception ex) { MessageBoxW(window,$"更改开机自启失败。\n{ex.Message}",Title,0x10); }
        }
        else if (id != 0) Command(id);
    }

    void Command(int id)
    {
        if (quitting || confirming || (controls.TryGetValue(id,out var c) && IsWindowEnabled(c) == 0)) return;
        switch (id)
        {
            case 2: ShowWindow(window,0); return;
            case Open: ShowWindow(window,9); SetForegroundWindow(window); return;
            case Hide: ShowWindow(window,0); return;
            case Exit: Close(); return;
            case Custom: Render(); return;
            case Immediate:
                if (job != null) return;
                try { Registry.SetValue(Settings, "Immediate", immediate ? 0 : 1, RegistryValueKind.DWord); }
                catch (Exception ex)
                {
                    MessageBoxW(window,$"保存响应模式失败。\n{ex.Message}",Title,0x10);
                    return;
                }
                immediate = !immediate;
                verifyEvent = false;
                trigger.Reset();
                KillTimer(window, RefreshTimer);
                status = immediate ? "已选择立即响应。" : "已选择延迟校准，连续两次轮询亮度一致后校准。";
                Render();
                if (enabled) Sample();
                return;
            case Auto when enabled:
                verification?.Cancel();
                enabled = false;
                authorized = null;
                trigger.Reset();
                job?.Cancel();
                status = "已暂停自动写入。";
                Render();
                return;
        }
        if (last is not { } r || job != null || id is not (Auto or Manual or Undo)) return;
        double goal = Goal ?? 0;
        if (id != Undo && goal is < 80 or > 10000)
        {
            MessageBoxW(window,"请输入 80 至 10000 nits 的目标峰值。",Title,0x30);
            return;
        }
        string question = id switch
        {
            Auto => $"本次运行期间自动校准至 {goal:F2} nits？",
            Manual => $"将 DXGI 峰值校准至 {goal:F2} nits？",
            _ => $"恢复至 {original?.Nits:F2} nits 白电平？"
        };
        confirming = true;
        int answer = MessageBoxW(window, question + "\n将通过未公开接口更改内屏 SDR 白电平。\n成功后保留设置，退出前可恢复初始值。",Title,0x131);
        confirming = false;
        if (events.Pending) PostMessageW(window, BrightnessChanged, 0, 0);
        if (answer != 1 || quitting) return;
        if (id == Auto)
        {
            enabled = true;
            authorized = r;
            trigger.Reset();
            status = "自动校准已开启，等待稳定读数。";
            Render();
            Sample();
        }
        else Execute(r,goal,id == Undo);
    }

    void Render()
    {
        bool idle = job == null && !enabled;
        void Enable(int id, bool on) => EnableWindow(controls[id],on ? 1 : 0);
        Enable(Custom,idle);
        Enable(Immediate,job == null);
        SendMessageW(controls[Immediate], 0xf1, immediate ? 1 : 0, 0);
        Enable(Target,idle && IsCustom);
        Enable(Manual,idle && last?.Hdr == true && Goal != null);
        Enable(Auto,enabled || (idle && last is { Hdr:true, Brightness:not null } && Goal != null));
        Enable(Undo,idle && original != null && original.Id == last?.Id && last.Hdr);
        void Text(int id,string s) => SetWindowTextW(controls[id],s);
        Text(Auto,AutoLabel);
        Text(5,status.Replace("\n","\r\n"));
        tray.Update(last,enabled,last == null ? error : status,Goal);
        if (last is not { } r)
        {
            Text(1,error);
            Text(2,""); Text(3,""); Text(4,"");
            return;
        }
        if (!IsCustom && r.EdidPeak is double nominal) Text(Target,$"{nominal:F0}");
        Text(1,$"{r.Id.Split('-')[0]}    /    HDR {(r.Hdr ? "开启" : "关闭")}    /    系统亮度 {(r.Brightness is int b ? $"{b}%" : "--")}    /    {(enabled ? "自动" : "只读监听")}");
        Text(2,r.Hdr ? $"{r.Peak:F2} nits" : "HDR OFF");
        double? delta = r.Hdr && Goal > 0 ? r.Peak / Goal - 1 : null;
        Text(3,delta is double d ? $"偏差  {d:+0.00%;-0.00%;0%}" : "—");
        Text(4,$"EDID  {r.EdidPeak?.ToString("F2") ?? "未知"} nits{(r.Partial ? "（扩展块不全）" : "")}     SDR 白电平  {r.Nits:F2} nits\r\n" +
            $"DXGI 峰值目标  {Goal?.ToString("F2") ?? "请手动指定"}    ·    容差 ±1%" +
            (r.White == Calibration.Max && delta < -.01 ? "    ·    已达白电平上限" : ""));
    }

    static bool Dragging => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0;

    async void Sample()
    {
        if (job != null || quitting || sampling || waitingForFrame) return;
        if (enabled && Dragging)
        {
            SetTimer(window, RefreshTimer, 50, 0);
            return;
        }
        if (confirming)
        {
            if (verifyEvent) SetTimer(window, RefreshTimer, MonitorTrigger.StableMs, 0);
            return;
        }
        bool fromEvent = events.Pending;
        if (fromEvent)
        {
            long now = Stopwatch.GetTimestamp();
            long remaining = events.Remaining(now, last?.RefreshHz ?? 0);
            if (remaining > 0)
            {
                waitingForFrame = true;
                try { await Task.Run(() => FrameEvents.WaitUntil(now + remaining)); }
                finally { waitingForFrame = false; }
                Sample();
                return;
            }
            events.Begin(now);
        }
        KillTimer(window, RefreshTimer);
        sampling = true;
        try
        {
            var r = await Task.Run(Panel.Read);
            if (quitting || confirming || job != null) return;
            if (fromEvent && immediate) verifyEvent = true;
            var previous = last;
            last = r;
            if (enabled && authorized == null && r.Hdr && r.EdidPeak != null && r.Brightness != null)
                authorized = r;
            if (enabled && authorized != null && (authorized.Id != r.Id || (!IsCustom && authorized.EdidPeak != r.EdidPeak)))
            {
                enabled = false;
                status = "内屏输出或 EDID 目标发生变化，已暂停自动写入。";
            }
            if (enabled && (events.Pending || Dragging))
            {
                if (!events.Pending) SetTimer(window, RefreshTimer, 50, 0);
                return;
            }
            // A delayed DXGI update can arrive after an immediate no-op or write.
            // Recheck once after the burst, never delay the initial calibration.
            bool recheck = verifyEvent && !fromEvent && !events.Pending;
            if (recheck) verifyEvent = false;
            bool followUp = immediate && fromEvent;
            if (enabled && authorized != null)
            {
                if (recheck && previous != null && previous.White == r.White &&
                    Math.Abs(previous.Peak - r.Peak) > r.Peak * 0.001) trigger.Reset();
                if (trigger.Observe(r, Goal, Environment.TickCount64, fromEvent || recheck, delayed: !immediate))
                    Execute(r, Goal!.Value, false);
                else followUp |= immediate && trigger.NeedsCheck;
            }
            if (job == null)
            {
                Render();
                if (followUp) SetTimer(window, RefreshTimer, MonitorTrigger.StableMs, 0);
            }
        }
        catch (Exception ex)
        {
            if (quitting || confirming || job != null) return;
            verifyEvent = false;
            last = null;
            error = ex.Message;
            trigger.Reset();
            Render();
        }
        finally
        {
            sampling = false;
            if (events.Pending) Sample();
        }
    }

    async void Execute(Reading r, double goal, bool restore)
    {
        verification?.Cancel();
        using var cancel = new CancellationTokenSource();
        job = cancel;
        bool automatic = enabled;
        var activeEngine = immediate ? engine : delayedEngine;
        EnableWindow(controls[Immediate],0);
        if (!automatic)
        {
            status = restore ? "正在恢复…" : "正在校准…";
            Render();
        }
        Reading? applied = null;
        try
        {
            if (restore)
            {
                last = await Task.Run(() => activeEngine.Restore(original!));
                original = null;
                status = "已恢复初始白电平。";
            }
            else
            {
                long start = Stopwatch.GetTimestamp();
                var result = await Task.Run(() => activeEngine.Run(r, goal, cancel.Token, automatic));
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (result.White != r.White && original?.Id != r.Id) original = r;
                if (immediate && result.White != r.White) applied = result;
                status = ResultText(result, goal, elapsed);
                last = result;
            }
        }
        catch (Exception ex)
        {
            if (ex is RollbackFailure)
            {
                enabled = false;
                original = r;
                trigger.Reset();
            }
            status = ex.Message;
        }
        finally
        {
            if (await guard.WasSlowAsync()) AfterStall();
            job = null;
            if (quitting) Close();
            else
            {
                Render();
                if (events.Pending) Sample();
                else
                {
                    if (verifyEvent) SetTimer(window, RefreshTimer, MonitorTrigger.StableMs, 0);
                    if (applied != null) Verify(r, applied, goal);
                }
            }
        }
    }

    void AfterStall()
    {
        if (enabled) trigger.AfterStall(Environment.TickCount64);
        status = (enabled ? $"上次显示响应过慢，写入间隔至少 {MonitorTrigger.CooldownMs / 1000} 秒。" : "检测到显示响应过慢。") + "\n" + status;
    }

    static string ResultText(Reading result, double goal, double elapsed)
    {
        string label = Math.Abs(result.Peak / goal - 1) <= .01 ? "已达标" : "已保留最接近值（超出 ±1%）";
        return $"{label}\nDXGI {result.Peak:F2} nits    /    SDR {result.Nits:F2} nits    /    校准 {elapsed:F1} ms";
    }

    async void Verify(Reading before, Reading applied, double goal)
    {
        using var cancel = new CancellationTokenSource();
        verification = cancel;
        try
        {
            var check = await engine.VerifyAsync(applied, cancel.Token);
            if (cancel.IsCancellationRequested || confirming || quitting || job != null) return;
            if (!Calibration.SameSetting(applied, check))
            {
                status = "显示设置已变化，已跳过本次复核。";
                Sample();
                return;
            }
            if (engine.Confirm(before, applied, check, goal))
            {
                status += "    /    已复核";
                return;
            }
            // Serialize the exceptional rollback with all other writes and recheck ownership.
            job = cancel;
            var restored = await Task.Run(() => engine.RestoreIfCurrent(before, applied, cancel.Token));
            if (restored != null) last = restored;
            status = restored == null ? "显示设置已变化，已跳过恢复。" : "峰值未稳定，已恢复校准前的白电平。";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cancel.IsCancellationRequested) return;
            if (job == cancel)
            {
                enabled = false;
                trigger.Reset();
                status = $"复核后恢复失败，原白电平 {before.Nits:F2} nits。{ex.Message}";
            }
            else status = $"无法复核峰值。{ex.Message}";
        }
        finally
        {
            if (verification == cancel) verification = null;
            if (job == cancel)
            {
                if (await guard.WasSlowAsync()) AfterStall();
                job = null;
                if (quitting) Close();
                else if (events.Pending) Sample();
            }
            if (!quitting && !cancel.IsCancellationRequested) Render();
        }
    }
}
