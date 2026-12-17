using System.Windows;
using System.Windows.Threading;
using ScreenTime.Services;
using ScreenTime.Storage;

namespace ScreenTime;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    private FileStream? _profileLock;
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Duplicate startup paths must not open a second timer or overwrite the first instance's data.
        try
        {
            _profileLock = ProfileLock.TryAcquire(new AppDataPaths());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Log(ex, "Unable to open the ScreenTime profile");
            System.Windows.MessageBox.Show($"无法打开屏幕时间的数据目录：{ex.Message}", "屏幕时间");
            Shutdown(1);
            return;
        }
        if (_profileLock is null)
        {
            Shutdown();
            return;
        }

        var startHidden = e.Args.Any(arg => arg.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        var mainWindow = new MainWindow(startHidden);
        MainWindow = mainWindow;

        if (startHidden)
        {
            mainWindow.Opacity = 0;
            mainWindow.ShowInTaskbar = false;
        }

        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Release after WPF exits its windows so buffered writes retain exclusive ownership during shutdown.
        try
        {
            base.OnExit(e);
        }
        finally
        {
            _profileLock?.Dispose();
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Log(e.Exception, "Unhandled dispatcher exception");
        e.Handled = true;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            AppLogger.Log(exception, "Unhandled application exception");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Log(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }
}
