using PingMonitor.Cli;

namespace PingMonitor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || string.Equals(args[0], "gui", StringComparison.OrdinalIgnoreCase))
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }

        CommandConsole.Connect();
        try
        {
            return CommandLine.RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误：{ex.Message}");
            return 1;
        }
    }
}
