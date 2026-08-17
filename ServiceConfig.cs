namespace dsh_service_tray;

public sealed class ServiceConfig
{
    public string DshPath { get; set; } = "";
    public string Hostname { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 3080;
    public bool StartOnLogin { get; set; } = false;
    public bool AutoStartService { get; set; } = false;
    public bool AutoChangePort { get; set; } = true;
    public string WorkingDirectory { get; set; } = "";
}
