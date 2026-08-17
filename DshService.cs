using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

namespace dsh_service_tray;

public enum ServiceStatus
{
    Stopped,
    Running,
    Starting,
    Stopping,
    Error,
}

public sealed class DshService : IDisposable
{
    private Process? _process;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private ServiceStatus _status = ServiceStatus.Stopped;

    public ServiceConfig Config { get; }
    public string LogDirectory { get; }

    public event EventHandler<ServiceStatus>? StatusChanged;
    public event EventHandler? PortChanged;

    public ServiceStatus Status
    {
        get
        {
            lock (_lock)
            {
                if (_process is { HasExited: false } && _status == ServiceStatus.Running)
                    return ServiceStatus.Running;
                return _status;
            }
        }
    }

    public DshService(ServiceConfig config)
    {
        Config = config;
        LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "dsh-service-tray", "logs");
        Directory.CreateDirectory(LogDirectory);
        Log("Service controller initialized.");
    }

    private void Log(string message)
    {
        try
        {
            var path = Path.Combine(LogDirectory, $"service-{DateTime.Now:yyyyMMdd}.log");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Thread.CurrentThread.ManagedThreadId}] {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never break the service
        }
    }

    private (string FileName, string? Prefix) ResolveDshCommand()
    {
        var configured = Config.DshPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured))
                return (configured, null);
            var fromPath = FindOnPath(configured + ".cmd") ?? FindOnPath(configured);
            if (fromPath is not null)
                return (fromPath, null);
        }

        var dsh = FindOnPath("dsh.cmd") ?? FindOnPath("dsh");
        if (dsh is not null)
            return (dsh, null);

        var npx = FindOnPath("npx.cmd") ?? FindOnPath("npx");
        if (npx is not null)
            return (npx, "@deepseek-ai/dsh");

        return ("npx", "@deepseek-ai/dsh");
    }

    private static string? FindOnPath(string exe)
    {
        foreach (var dir in Environment.GetEnvironmentVariable("PATH")?.Split(';') ?? [])
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;
            var candidate = Path.Combine(dir.Trim('"'), exe);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static bool IsPortAvailable(string hostname, int port)
    {
        try
        {
            using var listener = new TcpListener(ResolveHost(hostname), port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int FindAvailablePort(string hostname, int start)
    {
        for (var port = start; port <= 65535; port++)
        {
            if (IsPortAvailable(hostname, port))
                return port;
        }
        return 0;
    }

    private static System.Net.IPAddress ResolveHost(string hostname)
    {
        return System.Net.IPAddress.TryParse(hostname, out var ip) ? ip : System.Net.IPAddress.Any;
    }

    public async Task StartAsync()
    {
        Process? existing;
        lock (_lock)
        {
            existing = _process;
            if (_process is { HasExited: false })
                return;
        }
        existing?.Dispose();

        SetStatus(ServiceStatus.Starting);

        var (exe, prefix) = ResolveDshCommand();
        var workDir = !string.IsNullOrWhiteSpace(Config.WorkingDirectory)
            ? Config.WorkingDirectory
            : AppContext.BaseDirectory;

        var port = Config.Port;
        if (Config.AutoChangePort && !IsPortAvailable(Config.Hostname, port))
        {
            var next = FindAvailablePort(Config.Hostname, port + 1);
            if (next > 0)
            {
                Log($"Port {Config.Port} is occupied, switching to {next}.");
                Config.Port = next;
                port = next;
                PortChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        var webArgs = $"web --host {Config.Hostname} --port {port}";
        var command = prefix is null ? $"\"{exe}\"" : $"\"{exe}\" {prefix}";

        ProcessStartInfo psi;
        if (Path.GetExtension(exe).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(exe).Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/s /c \"{command} {webArgs}\"",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"{command} {webArgs}",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
        }

        Log($"Starting: exe={exe} workDir={workDir} args={webArgs}");

        _cts = new CancellationTokenSource();

        try
        {
            var proc = Process.Start(psi);
            if (proc is null)
                throw new InvalidOperationException("Failed to start process.");

            lock (_lock)
            {
                _process = proc;
            }
            proc.Exited += (_, _) =>
            {
                Log($"Process exited with code {proc.ExitCode}.");
                SetStatus(proc.ExitCode == 0 ? ServiceStatus.Stopped : ServiceStatus.Error);
                CleanupProcess(proc);
            };
            proc.EnableRaisingEvents = true;

            var healthy = await WaitForHealthyAsync(TimeSpan.FromSeconds(30), _cts.Token);
            Log(healthy
                ? $"Service is healthy on {Config.Hostname}:{Config.Port}."
                : "Service did not become healthy within 30s.");
            SetStatus(healthy ? ServiceStatus.Running : ServiceStatus.Error);
        }
        catch (Exception ex)
        {
            Log($"Failed to start: {ex}");
            SetStatus(ServiceStatus.Error);
            throw new InvalidOperationException($"Failed to start dsh: {ex.Message}", ex);
        }
    }

    public async Task StopAsync()
    {
        Process? proc;
        lock (_lock)
        {
            proc = _process;
            _process = null;
        }

        if (proc is { HasExited: false })
        {
            Log("Stopping service...");
            SetStatus(ServiceStatus.Stopping);
            _cts?.Cancel();

            try
            {
                proc.Kill(entireProcessTree: true);
                await proc.WaitForExitAsync();
            }
            catch (Exception ex)
            {
                Log($"Stop failed: {ex}");
                Debug.WriteLine($"Stop failed: {ex.Message}");
            }

            proc.Dispose();
            SetStatus(ServiceStatus.Stopped);
            Log("Service stopped.");
        }
        else
        {
            proc?.Dispose();
            SetStatus(ServiceStatus.Stopped);
        }
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    public async Task<bool> IsHealthyAsync()
    {
        try
        {
            using var tcp = new TcpClient();
            var connect = tcp.ConnectAsync(Config.Hostname, Config.Port);
            if (await Task.WhenAny(connect, Task.Delay(1000)) != connect)
                return false;
            await connect;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> WaitForHealthyAsync(TimeSpan timeout, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (await IsHealthyAsync())
                return true;
            await Task.Delay(300, token);
        }
        return false;
    }

    private void CleanupProcess(Process proc)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_process, proc))
                _process = null;
        }
        proc.Dispose();
    }

    private void SetStatus(ServiceStatus status)
    {
        lock (_lock)
        {
            _status = status;
        }
        StatusChanged?.Invoke(this, status);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        lock (_lock)
        {
            var proc = _process;
            _process = null;
            if (proc is { HasExited: false })
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit();
                }
                catch
                {
                    // ignore
                }
            }
            proc?.Dispose();
        }
    }
}
