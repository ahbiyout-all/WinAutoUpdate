namespace WinAutoUpdate.PowerController.Agent.Configuration;

public sealed class AgentOptions
{
    public const string SectionName = "WinAutoUpdatePowerController";

    public string DataDirectory { get; set; } = "";
    public bool EnableTcpListener { get; set; } = true;
    public bool EnableUdpBypass { get; set; } = true;
    public bool EnableBeacon { get; set; } = true;
    public bool EnableScheduler { get; set; } = true;
}
