using System.Runtime.InteropServices;

namespace HDRPeakLock;

static unsafe class Native
{
    internal const uint TrayEvent = 0x8001, Dispatch = 0x8002;
    internal struct Point { public int X, Y; }
    internal struct Rect { public int Left, Top, Right, Bottom; }
    internal struct Message
    {
        public nint Window;
        public uint Id;
        public nint W, L;
        public uint Time;
        public Point Position;
        public uint Private;
    }
    internal struct WindowClass
    {
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint,uint,nint,nint,nint> Proc;
        public int ClassBytes, WindowBytes;
        public nint Instance, Icon, Cursor, Background, Menu;
        public char* Name;
    }

    [DllImport("kernel32")] internal static extern nint GetModuleHandleW(nint name);
    [DllImport("user32")] internal static extern ushort RegisterClassW(ref WindowClass wc);
    [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern nint CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint id, nint instance, nint data);
    [DllImport("user32")] internal static extern nint LoadCursorW(nint instance, nint id);
    [DllImport("user32")] internal static extern nint LoadImageW(nint instance, nint id, uint type, int width, int height, uint flags);

    [DllImport("user32")] internal static extern int GetMessageW(out Message msg, nint hwnd, uint min, uint max);
    [DllImport("user32")] internal static extern int TranslateMessage(ref Message msg);
    [DllImport("user32")] internal static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32")] internal static extern nint DefWindowProcW(nint h, uint m, nint w, nint l);
    [DllImport("user32")] internal static extern int PostMessageW(nint h, uint m, nint w, nint l);
    [DllImport("user32")] internal static extern nint SendMessageW(nint h, uint m, nint w, nint l);
    [DllImport("user32")] internal static extern void PostQuitMessage(int code);
    [DllImport("user32")] internal static extern nint SetTimer(nint h, nint id, uint interval, nint proc);
    [DllImport("user32")] internal static extern int KillTimer(nint h, nint id);
    [DllImport("user32")] internal static extern int DestroyWindow(nint h);
    [DllImport("user32")] internal static extern int ShowWindow(nint h, int mode);
    [DllImport("user32")] internal static extern int IsDialogMessageW(nint h, ref Message msg);
    [DllImport("user32")] internal static extern int SetForegroundWindow(nint h);
    [DllImport("user32")] internal static extern int EnableWindow(nint h, int enabled);
    [DllImport("user32")] internal static extern int IsWindowEnabled(nint h);
    [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern int SetWindowTextW(nint h, string text);
    [DllImport("user32")] internal static extern uint GetDlgItemInt(nint h, int id, out int ok, int signed);
    [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern int MessageBoxW(nint h, string text, string title, uint flags);
    [DllImport("user32")] internal static extern int GetSystemMetrics(int metric);
    [DllImport("user32")] internal static extern int GetDpiForSystem();
    [DllImport("user32")] internal static extern int AdjustWindowRect(ref Rect rect, uint style, int menu);
    [DllImport("user32")] internal static extern int GetCursorPos(out Point point);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern int AppendMenuW(nint menu, uint flags, nint id, string label);
    [DllImport("user32")] internal static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
    [DllImport("user32")] internal static extern int DestroyMenu(nint menu);
    [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern uint RegisterWindowMessageW(string name);
    [DllImport("gdi32", CharSet=CharSet.Unicode)] internal static extern nint CreateFontW(int height, int width, int angle, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
    [DllImport("gdi32")] internal static extern int DeleteObject(nint obj);
}
