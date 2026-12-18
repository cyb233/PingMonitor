using System.Windows;
using PingMonitor.Data;

namespace PingMonitor;

public partial class App : Application
{
    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        try
        {
            var database = new MonitorDatabase(GetGuiDatabasePath(e.Args));
            await Task.Run(database.InitializeAsync);
            MainWindow = new MainWindow(database);
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "PingMonitor 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string GetGuiDatabasePath(string[] args)
    {
        if (args.Length <= 1) return DatabasePaths.Default;
        if (args.Length == 3 && args[1] == "--db" && !string.IsNullOrWhiteSpace(args[2]))
            return args[2];
        throw new ArgumentException("GUI 参数格式：PingMonitor.exe gui [--db 数据库文件]");
    }
}
