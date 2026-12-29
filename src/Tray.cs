using System.Runtime.InteropServices;

namespace HDRPeakLock;

sealed unsafe class Tray(nint window) : IDisposable
{
    // NOTIFYICONDATAW v2 (through dwInfoFlags).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Data
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, Mask;
        public fixed char Info[256];
        public uint Timeout;
        public fixed char Title[64];
        public uint Options;
    }

    // Pass the UTF-16 buffers directly, without ANSI conversion of fixed char arrays.
    [DllImport("shell32", ExactSpelling = true)] static extern int Shell_NotifyIconW(uint action, Data* data);
    [DllImport("user32")] static extern nint CreateIcon(nint instance, int w, int h, byte planes, byte bits, byte* mask, uint* pixels);
    [DllImport("user32")] internal static extern int DestroyIcon(nint icon);

    bool added;
    nint icon;
    (string Top, string Bottom, int Size) previous;
    string? tip;

    public static (string Top, string Bottom) Labels(Reading? r)
    {
        string top = r?.Brightness?.ToString() ?? "--";
        // Windows HDR content brightness: 80–480 nits, 50 raw units per slider step.
        string bottom = r is { Hdr: true, White: >= 1000 and <= 6000 }
            ? ((r.White - 1000 + 25) / 50).ToString() : "--";
        return (top, bottom);
    }

    // Pixel-aligned digits stay legible even at the 16x16 taskbar size.
    static readonly string[] Glyphs =
    [
        "75557","26227","71747","71717","55711",
        "74717","74757","71111","75757","75717",
        "00700"
    ];

    public static uint[] Pixels(int size, string top, string bottom)
    {
        var pixels = new uint[size * size];
        Array.Fill(pixels, 0xff101827u);
        void Row(string text, int y, uint color)
        {
            int height = size / 2 - 2;
            int gap = Math.Max(1, size / 12);
            int width = Math.Min((size - 2 - gap * (text.Length - 1)) / text.Length, (height * 2 + 2) / 3);
            width = Math.Max(3, width);
            int left = (size - text.Length * (width + gap) + gap) / 2;
            foreach (char c in text)
            {
                string glyph = Glyphs[c == '-' ? 10 : c - '0'];
                for (int j = 0; j < height; j++)
                for (int i = 0; i < width; i++)
                {
                    int row = (j * 5 + 2) / height;
                    int column = i < width / 3 ? 0 : i >= width - width / 3 ? 2 : 1;
                    if (((glyph[row] - '0') & (4 >> column)) != 0)
                        pixels[(y + j) * size + left + i] = color;
                }
                left += width + gap;
            }
        }
        Row(top, 1, 0xff63e6ff);
        Row(bottom, size / 2 + 1, 0xffffd27a);
        return pixels;
    }

    internal static nint MakeIcon(int size, string top, string bottom)
    {
        var pixels = Pixels(size, top, bottom);
        var mask = new byte[((size + 15) / 16 * 2) * size];
        fixed (uint* colors = pixels)
        fixed (byte* bits = mask)
            return CreateIcon(0, size, size, 1, 32, bits, colors);
    }

    internal static string Tooltip(Reading? r, bool auto, string status, double? goal)
    {
        const int maxLength = 127;
        string summary = status.Split('\n')[0] switch
        {
            "已保留最接近值（超出 ±1%）" => "已保留最接近值",
            "只读监测中。校准会修改 Windows SDR 白电平。" => "监测中",
            "自动校准已开启，等待稳定读数。" => "等待稳定读数",
            var other => other
        };
        string text = $"HDR Peak Lock · {(auto ? "自动校准" : "只读")}";
        if (r != null)
        {
            var (top, bottom) = Labels(r);
            text += $"\n系统亮度 {top}{(r.Brightness.HasValue ? "%" : "")} HDR 内容亮度 {bottom}";
            if (r.Hdr)
            {
                string details = $"\nSDR 白电平 {r.Nits:F2} nits\nHDR 峰值 {r.Peak:F2} nits";
                if (goal is >= 80 and <= 10000)
                {
                    string source = goal == r.EdidPeak ? "EDID" : "自定义";
                    string offset = $"{100 * (r.Peak / goal.Value - 1):+0.00;-0.00;0.00}%";
                    details += $"\n{source} 目标 {goal:F2} nits 偏差 {offset}";
                    // Share the unit before sacrificing any of the status message.
                    if (text.Length + details.Length + 1 + summary.Length > maxLength)
                        details = $"\nSDR 白电平 {r.Nits:F2}\nHDR 峰值 {r.Peak:F2}" +
                            $"\n{source} {goal:F2} nits ({offset})";
                }
                else details += "\n目标不可用";
                text += details;
            }
            else text += "\nHDR 已关闭";
        }
        text += "\n" + summary;
        if (text.Length <= maxLength) return text;
        return text[..(char.IsHighSurrogate(text[maxLength - 2]) ? maxLength - 2 : maxLength - 1)] + "…";
    }

    internal static Data Packet(nint window, nint icon, string text)
    {
        var data = new Data { Size = (uint)sizeof(Data), Window = window, Id = 1, Flags = 7,
            Callback = Native.TrayEvent, Icon = icon };
        text.AsSpan().CopyTo(new Span<char>(data.Tip, 127));
        return data;
    }

    public void Update(Reading? r, bool auto, string status, double? goal, bool restart = false)
    {
        if (restart) added = false;
        var (top, bottom) = Labels(r);
        int size = Math.Max(16, Native.GetSystemMetrics(49));
        var key = (top, bottom, size);
        bool redraw = previous != key;
        if (redraw)
        {
            nint next = MakeIcon(size, top, bottom);
            if (next == 0) return;
            if (icon != 0) DestroyIcon(icon);
            icon = next;
            previous = key;
        }
        string text = Tooltip(r, auto, status, goal);
        if (added && tip == text && !redraw) return;
        var data = Packet(window, icon, text);
        added = Shell_NotifyIconW(added ? 1u : 0u, &data) != 0;
        tip = text;
    }

    public void Dispose()
    {
        var data = new Data { Size = (uint)sizeof(Data), Window = window, Id = 1 };
        Shell_NotifyIconW(2, &data);
        if (icon != 0) DestroyIcon(icon);
    }
}
