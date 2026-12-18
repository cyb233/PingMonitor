using System.Runtime.InteropServices;
using System.Text;

namespace PingMonitor.Cli;

internal static class CommandConsole
{
    private const uint ParentProcess = uint.MaxValue;
    private const int StandardOutput = -11;
    private const int StandardError = -12;
    private const uint FileTypeDisk = 1;
    private const uint FileTypePipe = 3;

    /// <summary>从资源管理器打开 WinExe 时直接显示 GUI。CLI 参数启用父控制台和 Ctrl+C。</summary>
    public static void Connect()
    {
        var output = GetStdHandle(StandardOutput);
        var error = GetStdHandle(StandardError);
        if (AttachConsole(ParentProcess))
        {
            // AttachConsole 可能替换标准句柄，保留调用者设置的管道或文件。
            if (IsRedirected(output)) SetStdHandle(StandardOutput, output);
            if (IsRedirected(error)) SetStdHandle(StandardError, error);
        }

        // 管道使用 UTF-8，交互式控制台保持父终端的代码页。
        SetRedirectedWriter(StandardOutput, Console.OpenStandardOutput, Console.SetOut);
        SetRedirectedWriter(StandardError, Console.OpenStandardError, Console.SetError);
    }

    private static void SetRedirectedWriter(int standardHandle, Func<Stream> open, Action<TextWriter> set)
    {
        if (IsRedirected(GetStdHandle(standardHandle)))
            set(new StreamWriter(open(), new UTF8Encoding(false)) { AutoFlush = true });
    }

    private static bool IsRedirected(nint handle) => GetFileType(handle) is FileTypeDisk or FileTypePipe;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetStdHandle(int standardHandle, nint handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint handle);
}
