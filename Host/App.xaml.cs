using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace PhoneDisplay.Host;

public partial class App : System.Windows.Application
{
    private const int UOI_NAME = 2;
    private const int ASFW_ANY = -1;

    private static string HandoffFlagPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PhoneDisplay",
        ".handoff_autostart");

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
        using var activatedAck = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            @"Local\PhoneDisplay_Activated_Ack");
        using var takeoverEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            @"Local\PhoneDisplay_Takeover_Event");

        bool ownsMutex = createdNew;
        bool isInteractiveDesktop = string.Equals(GetCurrentDesktopName(), "Default", StringComparison.OrdinalIgnoreCase);

        if (!createdNew)
        {
            activatedAck.Reset();
            AllowSetForegroundWindow(ASFW_ANY);
            try { activateEvent.Set(); } catch { }

            if (activatedAck.WaitOne(500))
                return;

            try { takeoverEvent.Set(); } catch { }
            try
            {
                ownsMutex = singleInstanceMutex.WaitOne(6000);
            }
            catch (AbandonedMutexException)
            {
                ownsMutex = true;
            }

            if (!ownsMutex)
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
        if (File.Exists(HandoffFlagPath))
        {
            try { File.Delete(HandoffFlagPath); } catch { }
            startupConfig.AutoStart = true;
        }

        app.InitializeComponent();
        var window = new UI.MainWindow(startupConfig);

        using var exitEvent = new ManualResetEvent(false);
        var signalListener = new Thread(() =>
        {
            WaitHandle[] handles = [activateEvent, takeoverEvent, exitEvent];
            while (true)
            {
                int signaled = WaitHandle.WaitAny(handles);
                if (signaled == 0)
                {
                    if (isInteractiveDesktop)
                    {
                        try
                        {
                            window.Dispatcher.Invoke(window.RestoreAndActivate);
                            activatedAck.Set();
                        }
                        catch
                        {
                            break;
                        }
                    }
                }
                else if (signaled == 1)
                {
                    try
                    {
                        if (window.IsStreaming)
                        {
                            string? dir = Path.GetDirectoryName(HandoffFlagPath);
                            if (!string.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);
                            File.WriteAllText(HandoffFlagPath, "1");
                        }
                        window.Dispatcher.BeginInvoke(window.ForceExitForTakeover);
                    }
                    catch { }
                    break;
                }
                else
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
            if (ownsMutex)
            {
                try { singleInstanceMutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static string GetCurrentDesktopName()
    {
        try
        {
            nint hDesk = GetThreadDesktop(GetCurrentThreadId());
            if (hDesk == nint.Zero) return string.Empty;

            var sb = new StringBuilder(256);
            nint buf = Marshal.AllocHGlobal(sb.Capacity * 2);
            try
            {
                if (GetUserObjectInformationW(hDesk, UOI_NAME, buf, (uint)(sb.Capacity * 2), out _))
                    return Marshal.PtrToStringUni(buf) ?? string.Empty;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch { }
        return string.Empty;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetUserObjectInformationW(
        nint hObj,
        int nIndex,
        nint pvInfo,
        uint nLength,
        out uint lpnLengthNeeded);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}
