using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace dsh_service_tray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _startItem;
    private readonly ToolStripMenuItem _stopItem;
    private readonly ToolStripMenuItem _restartItem;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _startOnLoginItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _portItem;
    private readonly ToolStripMenuItem _autoPortItem;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly ServiceConfig _config;
    private readonly DshService _service;
    private readonly Mutex _singleInstance;
    private bool _disposed;

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "DshServiceTray";

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayApplicationContext()
    {
        _singleInstance = new Mutex(true, "dsh-service-tray-single-instance", out var isNew);
        if (!isNew)
        {
            throw new InvalidOperationException("Dsh Service Tray is already running.");
        }

        _config = ConfigStore.Load();
        _service = new DshService(_config);
        _service.StatusChanged += OnStatusChanged;
        _service.PortChanged += OnServicePortChanged;

        _statusItem = new ToolStripMenuItem("Status: Stopped", null, (_, _) => OpenServer());

        _startItem = new ToolStripMenuItem("Start", null, (_, _) => RunTask(_service.StartAsync));
        _stopItem = new ToolStripMenuItem("Stop", null, (_, _) => RunTask(_service.StopAsync));
        _restartItem = new ToolStripMenuItem("Restart", null, (_, _) => RunTask(_service.RestartAsync));

        _startOnLoginItem = new ToolStripMenuItem("Start tray on login", null, OnToggleStartOnLogin)
        {
            Checked = IsStartOnLoginEnabled(),
        };
        _autoStartItem = new ToolStripMenuItem("Start service on launch", null, OnToggleAutoStart)
        {
            Checked = _config.AutoStartService,
        };
        _portItem = new ToolStripMenuItem($"Port: {_config.Port}", null, OnChangePort);
        _autoPortItem = new ToolStripMenuItem("Auto-switch port when occupied", null, OnToggleAutoPort)
        {
            Checked = _config.AutoChangePort,
        };

        var openLogsItem = new ToolStripMenuItem("Open log folder", null, (_, _) => OpenFolder(_service.LogDirectory));
        var openConfigItem = new ToolStripMenuItem("Open config", null, (_, _) => OpenFolder(Path.GetDirectoryName(ConfigStore.ConfigFilePath)!));
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            _statusItem,
            new ToolStripSeparator(),
            _startItem,
            _stopItem,
            _restartItem,
            new ToolStripSeparator(),
            _startOnLoginItem,
            _autoStartItem,
            _portItem,
            _autoPortItem,
            new ToolStripSeparator(),
            openLogsItem,
            openConfigItem,
            new ToolStripSeparator(),
            exitItem,
        ]);

        _trayIcon = new NotifyIcon
        {
            Text = "Dsh Service",
            Icon = MakeStatusIcon(ServiceStatus.Stopped),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => OpenServer();

        _pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _pollTimer.Start();

        if (_config.AutoStartService)
        {
            RunTask(_service.StartAsync);
        }
    }

    private async Task PollAsync()
    {
        var healthy = await _service.IsHealthyAsync();
        var running = _service.Status == ServiceStatus.Running && healthy;
        _startItem.Enabled = !running;
        _stopItem.Enabled = running;
        _restartItem.Enabled = true;
        _statusItem.Text = running
            ? $"Running on {_config.Hostname}:{_config.Port}"
            : _service.Status == ServiceStatus.Error
                ? "Status: Error"
                : _service.Status == ServiceStatus.Starting
                    ? "Status: Starting..."
                    : "Status: Stopped";

        _trayIcon.Icon = MakeStatusIcon(
            running ? ServiceStatus.Running
            : _service.Status == ServiceStatus.Error ? ServiceStatus.Error
            : _service.Status);
    }

    private static void RunTask(Func<Task> action)
    {
        _ = Task.Run(action);
    }

    private void OnStatusChanged(object? sender, ServiceStatus status)
    {
        if (_disposed)
            return;
        _trayIcon.ShowBalloonTip(2000, "Dsh Service",
            status switch
            {
                ServiceStatus.Running => $"Service running on {_config.Hostname}:{_config.Port}",
                ServiceStatus.Stopped => "Service stopped",
                ServiceStatus.Error => "Service failed to start. Open the log folder for details.",
                _ => null,
            } ?? "Service state changed.",
            ToolTipIcon.Info);
    }

    private void OnToggleStartOnLogin(object? sender, EventArgs e)
    {
        var enable = !_startOnLoginItem.Checked;
        SetStartOnLogin(enable);
        _startOnLoginItem.Checked = enable;
    }

    private void OnToggleAutoStart(object? sender, EventArgs e)
    {
        _config.AutoStartService = !_config.AutoStartService;
        _autoStartItem.Checked = _config.AutoStartService;
        ConfigStore.Save(_config);
    }

    private void OnChangePort(object? sender, EventArgs e)
    {
        using var dialog = new PortDialog(_config.Port);
        if (dialog.ShowDialog() != DialogResult.OK)
            return;
        _config.Port = dialog.Port;
        _portItem.Text = $"Port: {_config.Port}";
        ConfigStore.Save(_config);
        if (_service.Status == ServiceStatus.Running)
        {
            RunTask(_service.RestartAsync);
        }
    }

    private void OnToggleAutoPort(object? sender, EventArgs e)
    {
        _config.AutoChangePort = !_config.AutoChangePort;
        _autoPortItem.Checked = _config.AutoChangePort;
        ConfigStore.Save(_config);
    }

    private void OnServicePortChanged(object? sender, EventArgs e)
    {
        _portItem.Text = $"Port: {_config.Port}";
        ConfigStore.Save(_config);
    }

    private static bool IsStartOnLoginEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is not null;
    }

    private static void SetStartOnLogin(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (key is null)
            return;

        var exe = Environment.ProcessPath;
        if (enable && exe is not null)
        {
            key.SetValue(RunValue, $"\"{exe}\"");
        }
        else
        {
            key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch
        {
            // ignore
        }
    }

    private void OpenServer()
    {
        if (_service.Status != ServiceStatus.Running)
        {
            _trayIcon.ShowBalloonTip(2000, "Dsh Service", "Service is not running.", ToolTipIcon.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"http://{_config.Hostname}:{_config.Port}",
                UseShellExecute = true,
            });
        }
        catch
        {
            // ignore
        }
    }

    private static Icon MakeStatusIcon(ServiceStatus status)
    {
        const int size = 64;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        const int margin = 4;
        using var logo = LoadDshLogo();
        g.DrawImage(logo, new Rectangle(margin, margin, size - margin * 2, size - margin * 2));

        var dark = IsSystemDarkMode();
        var (lightR, lightG, lightB) = status switch
        {
            ServiceStatus.Running => dark ? (74, 222, 128) : (22, 101, 52),
            ServiceStatus.Starting or ServiceStatus.Stopping => dark ? (250, 204, 21) : (161, 98, 7),
            ServiceStatus.Error => dark ? (248, 113, 113) : (185, 28, 28),
            _ => dark ? (226, 232, 240) : (100, 116, 139),
        };

        const float dotRadius = 10f;
        var dotCenter = new PointF(size - dotRadius - 4f, size - dotRadius - 4f);
        using (var ringBrush = new SolidBrush(dark ? Color.FromArgb(40, 40, 40) : Color.White))
        {
            g.FillEllipse(ringBrush, dotCenter.X - dotRadius, dotCenter.Y - dotRadius, dotRadius * 2, dotRadius * 2);
        }
        using (var dotBrush = new SolidBrush(Color.FromArgb(lightR, lightG, lightB)))
        {
            g.FillEllipse(dotBrush, dotCenter.X - dotRadius + 2.4f, dotCenter.Y - dotRadius + 2.4f, (dotRadius - 2.4f) * 2, (dotRadius - 2.4f) * 2);
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(hIcon);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static Bitmap LoadDshLogo()
    {
        var resourceName = IsSystemDarkMode()
            ? "dsh_service_tray.Assets.dsh-logo-dark.png"
            : "dsh_service_tray.Assets.dsh-logo-light.png";
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream(resourceName);
        if (stream is null)
            throw new InvalidOperationException($"Embedded dsh logo resource not found: {resourceName}");
        return new Bitmap(stream);
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;

        if (disposing)
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
            _service.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _singleInstance.ReleaseMutex();
            _singleInstance.Dispose();
        }
        base.Dispose(disposing);
    }
}
