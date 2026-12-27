using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace HDRPeakLock;

sealed unsafe class SystemTheme
{
    [StructLayout(LayoutKind.Sequential)]
    struct HighContrast { public uint Size, Flags; public nint Scheme; }

    [DllImport("user32")] static extern int SystemParametersInfoW(uint action, uint size, ref HighContrast info, uint flags);
    [DllImport("user32")] static extern int GetClientRect(nint hwnd, out Native.Rect rect);
    [DllImport("user32")] static extern int FillRect(nint dc, ref Native.Rect rect, nint brush);
    [DllImport("user32")] static extern int RedrawWindow(nint hwnd, nint rect, nint region, uint flags);
    [DllImport("gdi32")] static extern nint GetStockObject(int index);
    [DllImport("gdi32")] static extern uint SetDCBrushColor(nint dc, uint color);
    [DllImport("gdi32")] static extern uint SetBkColor(nint dc, uint color);
    [DllImport("gdi32")] static extern uint SetTextColor(nint dc, uint color);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
    [DllImport("uxtheme", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetWindowTheme(nint hwnd, string? app, string? classes);
    [DllImport("kernel32", ExactSpelling = true)] static extern nint GetProcAddress(nint library, nint ordinal);

    // Optional UXTheme exports for Win32 menus, only on Windows 10 1903 and later.
    static void MenuTheme(bool dark)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "uxtheme.dll"), out var lib)) return;
        try
        {
            var prefer = (delegate* unmanaged[Stdcall]<int,int>)GetProcAddress(lib, 135);
            var flush = (delegate* unmanaged[Stdcall]<void>)GetProcAddress(lib, 136);
            if (prefer != null && flush != null)
            {
                prefer(dark ? 2 : 0);
                flush();
            }
        }
        finally { NativeLibrary.Free(lib); }
    }

    internal static bool ReadDark()
    {
        var hc = new HighContrast { Size = (uint)sizeof(HighContrast) };
        if (SystemParametersInfoW(0x42, hc.Size, ref hc, 0) == 0 || (hc.Flags & 1) != 0) return false;
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception) { return false; }
    }

    const uint Background = 0x202020;
    bool? applied;
    public bool Dark => applied == true;

    public void Apply(nint window, IEnumerable<nint> children, bool dark)
    {
        if (applied == dark) return;
        applied = dark;
        MenuTheme(dark);
        int value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(window, 20, value, sizeof(int)) < 0)
            DwmSetWindowAttribute(window, 19, value, sizeof(int));
        foreach (var child in children)
            SetWindowTheme(child, dark ? "DarkMode_Explorer" : null, null);
        RedrawWindow(window, 0, 0, 0x485); // invalidate, erase, all children and frame
    }

    static nint Brush(nint dc, uint color)
    {
        SetDCBrushColor(dc, color);
        return GetStockObject(18); // DC_BRUSH is owned by GDI.
    }

    public static void Erase(nint window, nint dc)
    {
        GetClientRect(window, out var rect);
        FillRect(dc, ref rect, Brush(dc, Background));
    }

    public static nint Color(nint dc, nint child, bool edit)
    {
        uint bg = edit ? 0x383838u : Background;
        SetTextColor(dc, Native.IsWindowEnabled(child) != 0 ? 0xf5f5f5u : 0xaaaaaau);
        SetBkColor(dc, bg);
        return Brush(dc, bg);
    }
}
