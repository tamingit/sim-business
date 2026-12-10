using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Tx.Data.Npgsql;

namespace Tx.Desktop;

/// <summary>
/// The app window: the React UI in a WebView2 control, served by the in-process server,
/// plus a tray icon so the generator can keep running with the window closed.
/// </summary>
internal sealed class MainForm : Form
{
    private const string AppName = "Sim Business";
    private const string WebView2Download = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private enum CloseChoice
    {
        Tray,
        Quit,
        Cancel,
    }

    private readonly DesktopPaths _paths;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Text = "Starting…",
        ForeColor = Color.FromArgb(71, 85, 105),
        BackColor = Color.FromArgb(244, 245, 247),
    };
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayGenerator = new("Generator: starting") { Enabled = false };
    private readonly ToolStripMenuItem _trayStop = new("Stop generator") { Enabled = false };
    private readonly System.Windows.Forms.Timer _trayTimer = new() { Interval = 2000 };
    private readonly RegisteredWaitHandle _activateWait;
    private ServerHost? _host;
    private bool _quitting;
    private bool _canClose;
    private bool _trayHintShown;

    public MainForm(DesktopPaths paths, EventWaitHandle activate)
    {
        _paths = paths;
        Text = AppName;
        Icon = AppIcon.Load(null);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9f);
        _status.Font = new Font("Segoe UI", 11f);

        var scale = DeviceDpi / 96f;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
        ClientSize = new Size(
            Math.Min((int)(1280 * scale), (int)(area.Width * 0.92)),
            Math.Min((int)(860 * scale), (int)(area.Height * 0.92)));
        MinimumSize = new Size((int)(900 * scale), (int)(600 * scale));

        Controls.Add(_web);
        Controls.Add(_status);

        var open = new ToolStripMenuItem("Open " + AppName, null, (_, _) => ShowWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        _trayStop.Click += async (_, _) => await StopGeneratorFromTrayAsync();
        var menu = new ContextMenuStrip();
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_trayGenerator);
        menu.Items.Add(_trayStop);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quit", null, async (_, _) => await QuitAsync()));

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Load(SystemInformation.SmallIconSize),
            Text = AppName,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _trayTimer.Tick += (_, _) => UpdateTray();

        // A second launch of the .exe signals this event instead of starting another copy.
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            activate,
            (_, _) =>
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(ShowWindow);
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        await StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            _status.Text = "Starting… (connecting to the saved database)";
            _host = await Task.Run(() => ServerHost.StartAsync(_paths, new DpapiProtector(), cs => new NpgsqlDb(cs)));
        }
        catch (Exception ex)
        {
            FileLoggerProvider.Append(_paths.LogFile, "ERROR Startup failed: " + ex);
            MessageBox.Show(this, $"The app couldn't start.\n\n{ex.Message}\n\nDetails are in {_paths.LogFile}", AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            await QuitAsync();
            return;
        }

        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, _paths.WebViewData);
            await _web.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var answer = MessageBox.Show(this,
                "This app needs the Microsoft Edge WebView2 Runtime, which isn't installed on this computer.\n\nOpen the download page now?",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes) OpenExternal(new Uri(WebView2Download));
            await QuitAsync();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("TX_DEVTOOLS") == "1";
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ProcessFailed += OnProcessFailed;
        _web.NavigationCompleted += (_, _) =>
        {
            _web.Visible = true;
            _status.Visible = false;
        };

        _web.Source = _host.LaunchUri;
        UpdateTray();
        _trayTimer.Start();
    }

    // --- Closing ----------------------------------------------------------------------------------

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_canClose)
        {
            base.OnFormClosing(e);
            return;
        }

        if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
        {
            // Windows is ending the session: save the generator's work quickly and go.
            _quitting = true;
            _trayTimer.Stop();
            var host = _host;
            if (host != null)
            {
                try
                {
                    Task.Run(() => host.StopAsync(TimeSpan.FromSeconds(8))).Wait(TimeSpan.FromSeconds(10));
                }
                catch (Exception ex)
                {
                    FileLoggerProvider.Append(_paths.LogFile, "WARN  Shutdown: " + ex.Message);
                }
            }

            _tray.Visible = false;
            base.OnFormClosing(e);
            return;
        }

        e.Cancel = true;
        if (_quitting) return;

        if (_host?.Generator.IsActive != true)
        {
            _ = QuitAsync();
            return;
        }

        var choice = _host.Settings.Load().CloseBehavior switch
        {
            "tray" => CloseChoice.Tray,
            "stop" => CloseChoice.Quit,
            _ => AskOnClose(),
        };
        if (choice == CloseChoice.Tray) HideToTray();
        else if (choice == CloseChoice.Quit) _ = QuitAsync();
    }

    private CloseChoice AskOnClose()
    {
        var keep = new TaskDialogCommandLinkButton(
            "Keep running in the system tray",
            "The window closes and the generator keeps adding transactions. Quit from the tray icon.");
        var stop = new TaskDialogCommandLinkButton(
            "Stop the generator and quit",
            "Its work is saved. Next time you start it, it catches up the missed time at full speed.");
        var remember = new TaskDialogVerificationCheckBox("Remember my choice (you can change it on the Database page)");
        var page = new TaskDialogPage
        {
            Caption = AppName,
            Heading = "The generator is still running",
            Text = "What should happen when you close the window?",
            Icon = TaskDialogIcon.Information,
            Buttons = { keep, stop, TaskDialogButton.Cancel },
            DefaultButton = keep,
            Verification = remember,
            AllowCancel = true,
        };

        var clicked = TaskDialog.ShowDialog(this, page);
        var choice = clicked == keep ? CloseChoice.Tray : clicked == stop ? CloseChoice.Quit : CloseChoice.Cancel;
        if (choice != CloseChoice.Cancel && remember.Checked)
        {
            _host?.Settings.Update(s => s.CloseBehavior = choice == CloseChoice.Tray ? "tray" : "stop");
        }

        return choice;
    }

    private void HideToTray()
    {
        Hide();
        if (_trayHintShown) return;
        _trayHintShown = true;
        _tray.ShowBalloonTip(
            5000,
            "Still running",
            "The generator keeps going in the background. Double-click the tray icon to open the window, or right-click it to quit.",
            ToolTipIcon.Info);
    }

    /// <summary>Stops the generator (saving its work), stops the server, then closes the window.</summary>
    private async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        _trayTimer.Stop();
        Text = AppName + " — stopping…";
        _tray.Text = AppName + " — stopping…";
        UseWaitCursor = true;

        var host = _host;
        if (host != null)
        {
            try
            {
                await host.StopAsync(TimeSpan.FromSeconds(30));
            }
            catch (Exception ex)
            {
                FileLoggerProvider.Append(_paths.LogFile, "WARN  Quit: " + ex.Message);
            }
        }

        _tray.Visible = false;
        _canClose = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _activateWait.Unregister(null);
            _trayTimer.Dispose();
            _tray.Dispose();
            _web.Dispose();
        }

        base.Dispose(disposing);
    }

    // --- Tray -------------------------------------------------------------------------------------

    private void ShowWindow()
    {
        if (_quitting) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void UpdateTray()
    {
        if (_host == null || _quitting) return;
        var mode = _host.Generator.GetStatus().Mode;
        var label = mode switch
        {
            "running" => "running",
            "catching_up" => "catching up",
            "seeding" => "seeding",
            "resetting" => "resetting",
            _ => "paused",
        };
        _trayGenerator.Text = "Generator: " + label;
        _trayStop.Enabled = _host.Generator.IsActive;
        _tray.Text = $"{AppName} — generator {label}";
    }

    private async Task StopGeneratorFromTrayAsync()
    {
        if (_host == null) return;
        _trayStop.Enabled = false;
        await _host.Generator.StopAsync();
        UpdateTray();
    }

    // --- Browser ----------------------------------------------------------------------------------

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_host == null) return;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && _host.BaseUri.IsBaseOf(uri)) return;

        // Anything outside the app opens in the default browser, not in the app window.
        e.Cancel = true;
        if (uri != null) OpenExternal(uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (_host != null && _host.BaseUri.IsBaseOf(uri)) _web.CoreWebView2.Navigate(uri.AbsoluteUri);
        else OpenExternal(uri);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        FileLoggerProvider.Append(_paths.LogFile, "WARN  WebView2 process failed: " + e.ProcessFailedKind);
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _web.Reload();
        }
    }

    private static void OpenExternal(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No default browser registered; nothing useful to do.
        }
    }
}

internal static class AppIcon
{
    /// <summary>The icon embedded in the .exe, at a given size (null = all sizes, for the window).</summary>
    public static Icon Load(Size? size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("app.ico");
        if (stream == null) return SystemIcons.Application;
        return size is { } s ? new Icon(stream, s) : new Icon(stream);
    }
}
