using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("WinMacCalendar")]
[assembly: AssemblyDescription("WinMacCalendar Desktop Launcher")]
[assembly: AssemblyProduct("WinMacCalendar")]

internal static class Launcher
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [STAThread]
    private static int Main(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string appDir = Path.Combine(baseDir, "app");
        string target = Path.Combine(appDir, "WinMacCalendar.exe");

        if (!File.Exists(target))
        {
            MessageBoxW(
                IntPtr.Zero,
                "未找到程序核心文件：\n" + target + "\n\n请确认已完整解压包含 app 文件夹的压缩包。",
                "WinMacCalendar 启动失败",
                0x00000010);
            return 1;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = appDir,
                Arguments = JoinArguments(args),
                UseShellExecute = false
            };
            Process.Start(psi);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBoxW(
                IntPtr.Zero,
                "无法启动桌面日历：\n" + ex.Message,
                "WinMacCalendar 启动失败",
                0x00000010);
            return 1;
        }
    }

    private static string JoinArguments(string[] args)
    {
        if (args == null || args.Length == 0) return "";
        var sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            string arg = args[i] ?? "";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                sb.Append(arg);
                continue;
            }
            sb.Append('"');
            int backslashes = 0;
            for (int j = 0; j < arg.Length; j++)
            {
                char c = arg[j];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
        }
        return sb.ToString();
    }
}
