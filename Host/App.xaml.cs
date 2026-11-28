using System.Windows;

namespace PhoneDisplay.Host;

public partial class App : System.Windows.Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            @"Local\PhoneDisplay_SingleInstance_Mutex",
            out bool createdNew);
        using var activateEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            @"Local\PhoneDisplay_Activate_Event");

        if (!createdNew)
        {
            try { activateEvent.Set(); } catch { }
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            System.Windows.MessageBox.Show(
                e.ExceptionObject?.ToString() ?? "Unknown fatal error",
                "PhoneDisplay Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        var app = new App();
        app.DispatcherUnhandledException += (_, e) =>
        {
            System.Windows.MessageBox.Show(
                e.Exception.ToString(),
                "PhoneDisplay UI Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        };

        var startupConfig = Models.AppConfig.Parse(args);
        app.InitializeComponent();
        var window = new UI.MainWindow(startupConfig);

        using var exitEvent = new ManualResetEvent(false);
        var signalListener = new Thread(() =>
        {
            WaitHandle[] handles = [activateEvent, exitEvent];
            while (WaitHandle.WaitAny(handles) == 0)
            {
                try
                {
                    window.Dispatcher.BeginInvoke(window.RestoreAndActivate);
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceActivator"
        };
        signalListener.Start();

        try
        {
            app.Run(window);
        }
        finally
        {
            exitEvent.Set();
        }
    }
}
