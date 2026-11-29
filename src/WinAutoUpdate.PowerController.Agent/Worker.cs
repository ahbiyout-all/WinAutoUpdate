using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinAutoUpdate.PowerController.Agent.Commands;
using WinAutoUpdate.PowerController.Agent.Configuration;
using WinAutoUpdate.PowerController.Agent.Network;
using WinAutoUpdate.PowerController.Agent.Power;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;
using WinAutoUpdate.PowerController.Core.Scheduling;
using WinAutoUpdate.PowerController.Core.Security;

namespace WinAutoUpdate.PowerController.Agent;

/// <summary>네트워크 수신기·비콘·스케줄 엔진을 하나의 호스팅 서비스로 구동합니다.</summary>
public sealed class PowerControllerWorker : BackgroundService
{
    private readonly AgentOptions _options;
    private readonly CommandProcessor _processor;
    private readonly TcpCommandServer _tcp;
    private readonly UdpBypassServer _udp;
    private readonly BeaconHubListener _hub;
    private readonly PowerActionExecutor _power;
    private readonly ILogger<PowerControllerWorker> _logger;
    private readonly Dictionary<string, string> _fired = new();

    public PowerControllerWorker(
        AgentOptions options,
        CommandProcessor processor,
        TcpCommandServer tcp,
        UdpBypassServer udp,
        BeaconHubListener hub,
        PowerActionExecutor power,
        ILogger<PowerControllerWorker> logger)
    {
        _options = options;
        _processor = processor;
        _tcp = tcp;
        _udp = udp;
        _hub = hub;
        _power = power;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.EnableTcpListener) { _tcp.Start(); _logger.LogInformation("TCP 9988 listener started"); }
        if (_options.EnableUdpBypass) { _udp.Start(); _logger.LogInformation("UDP 9985 bypass started (port {Port})", _udp.BoundPort); }
        if (_options.EnableBeacon) { _hub.Start(); _logger.LogInformation("UDP 9986 beacon hub started"); }

        using var beaconTimer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        using var schedulerTimer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var beaconTask = _options.EnableBeacon ? PublishBeacons(stoppingToken) : Task.CompletedTask;
        var schedulerTask = _options.EnableScheduler ? RunScheduler(schedulerTimer, stoppingToken) : Task.CompletedTask;

        try { await beaconTimer.WaitForNextTickAsync(stoppingToken); } catch (OperationCanceledException) { }
        await Task.WhenAll(beaconTask, schedulerTask);
    }

    private async Task PublishBeacons(CancellationToken ct)
    {
        long seq = 0;
        using var udp = new UdpClient { EnableBroadcast = true };
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var settings = _processor.Settings;
                var packet = new BeaconPacket
                {
                    ClientIp = HostTargeting.GetPrimaryIPv4(),
                    Hostname = Environment.MachineName,
                    Mac = HostTargeting.GetMacAddress(),
                    BypassPort = _udp.BoundPort,
                    BootId = Environment.TickCount64.ToString("x12"),
                    Seq = ++seq,
                    HasToken = !string.IsNullOrEmpty(settings.NetworkAuthToken),
                    ReceiverEnabled = settings.NetworkReceiveEnabled,
                    RulesCount = _processor.Rules.Count,
                    ActiveMode = ""
                };
                packet.Signature = ProtocolSigner.SignEnvelope(
                    JsonSerializer.Deserialize<Dictionary<string, object?>>(PowerJson.Serialize(packet), PowerJson.Options)!);
                var bytes = Encoding.UTF8.GetBytes(PowerJson.Serialize(packet));
                await udp.SendAsync(bytes, new IPEndPoint(IPAddress.Broadcast, PowerControllerConstants.BeaconHubPort), ct);
                await udp.SendAsync(bytes, new IPEndPoint(IPAddress.Loopback, PowerControllerConstants.BeaconHubPort), ct);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Beacon publish failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private async Task RunScheduler(PeriodicTimer timer, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.Now;
                var idle = TimeSpan.FromMilliseconds(GetIdleMilliseconds());
                foreach (var rule in _processor.Rules)
                {
                    if (!ScheduleEngine.Matches(rule, now, idle)) continue;
                    var stamp = $"{now:yyyy-MM-dd HH:mm}";
                    if (_fired.TryGetValue(rule.Id, out var previous) && previous == stamp) continue;
                    _fired[rule.Id] = stamp;

                    if (!ScheduleEngine.PassesIdleGate(rule, idle)) continue;
                    _logger.LogInformation("Schedule {Label} triggered ({Mode})", rule.Label, rule.Mode);

                    if (rule.Type == "once")
                    {
                        var updated = _processor.Rules.Select(r =>
                        {
                            if (r.Id == rule.Id) { r.IsActive = false; r.LastExecuted = now.ToString("yyyy-MM-dd HH:mm:ss"); }
                            return r;
                        }).ToList();
                        _processor.SaveRules(updated);
                    }

                    if (!string.IsNullOrWhiteSpace(rule.PreCommand))
                        _logger.LogWarning("pre_command requested by remote rule: {Command}", rule.PreCommand);

                    var result = await _power.ExecuteAsync(
                        rule.Mode,
                        rule.ForceClose,
                        Math.Max(0, rule.GracePeriodSec));
                    _logger.LogInformation("Schedule {Label} result: {Message}", rule.Label, result.Message);
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Scheduler tick failed"); }
            await timer.WaitForNextTickAsync(ct);
        }
    }

    public override void Dispose()
    {
        _tcp.Dispose();
        _udp.Dispose();
        _hub.Dispose();
        base.Dispose();
    }

    private static uint GetIdleMilliseconds()
    {
        try { return NativeIdle.GetLastInputElapsedMs(); }
        catch { return 0; }
    }
}

internal static class NativeIdle
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    internal static uint GetLastInputElapsedMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
        return GetLastInputInfo(ref info) ? unchecked((uint)(Environment.TickCount - (int)info.dwTime)) : 0;
    }
}
