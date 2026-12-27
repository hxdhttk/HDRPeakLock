using System.ComponentModel;

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HDRPeakLock;

record Reading(string Id, string Device, int? Brightness, bool Hdr, double Peak, double? EdidPeak, int White, bool Partial = false, double RefreshHz = 0, string Adapter = "")
{
    public double Nits => White * 0.08;
}

static unsafe class Panel
{
    // Keep LUID as two 32-bit words for native 4-byte alignment.
    internal readonly record struct Luid(uint Low, int High);
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct DisplayPath
    {
        [FieldOffset(0)] public Luid Source;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(20)] public Luid Target;
        [FieldOffset(28)] public uint TargetId;
        [FieldOffset(36)] public uint Technology;
        [FieldOffset(48)] public uint RefreshNumerator;
        [FieldOffset(52)] public uint RefreshDenominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Request(int type, int size, Luid adapter, uint id)
    {
        public int Type = type, Size = size;
        public Luid Adapter = adapter;
        public uint Id = id;
        public int Value, Final;
        public fixed byte Extra[392];
    }

    [DllImport("user32")]
    static extern int GetDisplayConfigBufferSizes(int flags, out uint paths, out uint modes);
    [DllImport("user32")]
    static extern int QueryDisplayConfig(int flags, ref uint count, DisplayPath* paths, ref uint modes, byte* buffer, nint topology);
    [DllImport("user32")]
    static extern int DisplayConfigGetDeviceInfo(ref Request request);
    [DllImport("user32")]
    static extern int DisplayConfigSetDeviceInfo(ref Request request);

    static void Check(int code)
    {
        if (code != 0) throw new Win32Exception(code);
    }

    static (DisplayPath Path, string Id, string Device, string RegistryPath) Find()
    {
        Check(GetDisplayConfigBufferSizes(2, out uint count, out uint modes));
        var paths = new DisplayPath[count];
        fixed (DisplayPath* p = paths)
        fixed (byte* m = new byte[modes * 64])
            Check(QueryDisplayConfig(2, ref count, p, ref modes, m, 0));
        var active = paths.Take((int)count).ToArray();
        var panels = active.Where(p => p.Technology is 6 or 11 or 13 or 0x80000000).ToArray();
        if (panels.Length != 1) throw new InvalidOperationException("未识别到唯一活动内屏");
        var path = panels[0];
        if (active.Count(p => p.Source == path.Source && p.SourceId == path.SourceId) != 1)
            throw new InvalidOperationException("复制显示模式下暂停校准");

        var source = new Request(1, 84, path.Source, path.SourceId);
        var target = new Request(2, 420, path.Target, path.TargetId);
        Check(DisplayConfigGetDeviceInfo(ref source));
        Check(DisplayConfigGetDeviceInfo(ref target));
        string device = new((char*)((byte*)&source + 20));
        string monitor = new((char*)((byte*)&target + 36 + 128));
        var parts = monitor.Split('#');
        if (parts.Length < 4 || !parts[0].Equals(@"\\?\DISPLAY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("内屏设备路径无效");
        string key = $@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters";
        return (path, $"{parts[1]}-{path.Target.High:X8}{path.Target.Low:X8}-{path.TargetId}-{parts[2]}", device, key);
    }

    public static Reading Read()
    {
        var (path, id, device, key) = Find();
        var brightness = Wmi.Brightness();
        var white = new Request(11, 24, path.Target, path.TargetId);
        Check(DisplayConfigGetDeviceInfo(ref white));
        var (hdr, peak, adapter) = Dxgi.Read(path.Target, id, device);
        var bytes = Registry.GetValue(key, "EDID", null) as byte[];
        return new(id, device, brightness, hdr, peak, Edid.Peak(bytes), white.Value,
            bytes is { Length: >= 128 } && bytes.Length / 128 <= bytes[126],
            path.RefreshDenominator == 0 ? 0 : (double)path.RefreshNumerator / path.RefreshDenominator, adapter);
    }

    public static void Write(string expectedId, int level)
    {
        var (path, id, device, _) = Find();
        if (expectedId != id || level is < Calibration.Min or > Calibration.Max || !Dxgi.Read(path.Target, id, device).Hdr)
            throw new InvalidOperationException("输出、HDR 状态或白电平范围不符合写入条件");
        // Undocumented SET_SDR_WHITE_LEVEL. Size includes the padded finalValue byte.
        var set = new Request(-18, 28, path.Target, path.TargetId) { Value = level, Final = 1 };
        Check(DisplayConfigSetDeviceInfo(ref set));
    }
}
