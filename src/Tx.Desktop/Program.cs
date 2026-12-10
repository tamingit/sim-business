using System.Runtime.InteropServices;

namespace Tx.Desktop;

internal static class Program
{
    private const string InstanceMutexName = @"Local\SimBusiness.SingleInstance";
    private const string ActivateEventName = @"Local\SimBusiness.Activate";

    [STAThread]
    private static int Main()
    {
        // One copy per Windows session: a second launch brings the running window forward instead
        // of starting another server and generator against the same database.
        using var instance = new Mutex(initiallyOwned: true, InstanceMutexName, out var firstInstance);
        if (!firstInstance)
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AsfwAny);
            try
            {
                using var activate = EventWaitHandle.OpenExisting(ActivateEventName);
                activate.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The other copy is still starting up or shutting down.
            }

            return 0;
        }

        var paths = DesktopPaths.Default();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportCrash(paths, e.Exception, showMessage: true);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(paths, e.ExceptionObject as Exception, showMessage: false);

        ApplicationConfiguration.Initialize();
        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        Application.Run(new MainForm(paths, activateEvent));
        GC.KeepAlive(instance);
        return 0;
    }

    private static void ReportCrash(DesktopPaths paths, Exception? error, bool showMessage)
    {
        FileLoggerProvider.Append(paths.LogFile, "CRASH " + error);
        if (!showMessage) return;
        MessageBox.Show(
            $"Something went wrong:\n\n{error?.Message}\n\nDetails are in {paths.LogFile}",
            "Sim Business",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}

internal static partial class NativeMethods
{
    public const int AsfwAny = -1;

    /// <summary>Lets the already-running copy bring its window to the front.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);
}
