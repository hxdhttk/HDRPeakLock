using Microsoft.Win32;

namespace HDRPeakLock;

static class LoginStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "HDRPeakLock";

    internal static string Command(string executable) => $"\"{executable}\" --watch";

    static string CurrentCommand => Command(Environment.ProcessPath
        ?? throw new InvalidOperationException("无法获取当前程序路径。"));

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return Matches(key, CurrentCommand);
    }

    internal static bool Matches(RegistryKey? key, string command) =>
        string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase);

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        Set(key, CurrentCommand, enabled);
    }

    internal static void Set(RegistryKey key, string command, bool enabled)
    {
        if (enabled)
        {
            if (command.Length > 260)
                throw new InvalidOperationException("启动命令过长，请将程序移到较短的路径。");
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else if (Matches(key, command))
            key.DeleteValue(ValueName, false);

        if (Matches(key, command) != enabled)
            throw new InvalidOperationException("启动项回读结果不一致。");
    }
}
