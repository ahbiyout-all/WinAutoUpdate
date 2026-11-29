using WinAutoUpdate.PowerController.Core.Data;
using WinAutoUpdate.PowerController.Core.Models;
using WinAutoUpdate.PowerController.Core.Networking;
using WinAutoUpdate.PowerController.Core.Storage;

namespace UpdateAgent.Tests.PowerController;

public class CoreUtilityTests
{
    [Fact]
    public void FailureLedger_KeepsDifferentOperationsPerHost()
    {
        var ledger = new FailureLedger();
        ledger.Record("192.168.0.30", "register_schedule", Entry("register failure", "register_schedule"));
        ledger.Record("192.168.0.30", "immediate_power", Entry("power failure", "immediate_power"));

        Assert.Single(ledger.FailedHosts());
        Assert.Equal(2, ledger.GroupByOperation().Count);

        ledger.Clear("192.168.0.30", "register_schedule");
        var grouped = ledger.GroupByOperation();

        Assert.Single(grouped);
        Assert.Equal("immediate_power", grouped.Keys.Single());
    }

    [Fact]
    public void WolPacket_IsExactly102BytesWith16MacCopies()
    {
        var packet = WolPacket.Build("AA-BB-CC-DD-EE-FF");

        Assert.Equal(102, packet.Length);
        Assert.All(packet.Take(6), b => Assert.Equal(0xFF, b));
        Assert.Equal(Convert.FromHexString("AABBCCDDEEFF"), packet.Skip(6).Take(6).ToArray());
        Assert.Equal(Convert.FromHexString("AABBCCDDEEFF"), packet.Skip(96).Take(6).ToArray());
    }

    [Fact]
    public void LabRosterParser_HandlesQuotedFieldsAndAliases()
    {
        const string csv = "seat_no,host_ip,pc_name,mac,note\n" +
                           "1,192.168.0.41,LAB-1,aa:bb:cc:dd:ee:01,\"1조, 창가\"\n" +
                           "2,999.1.1.1,LAB-2,aa:bb:cc:dd:ee:02,invalid\n";

        var devices = LabRosterParser.Parse(csv);

        var device = Assert.Single(devices);
        Assert.Equal("1", device.SeatNo);
        Assert.Equal("192.168.0.41", device.Ip);
        Assert.Equal("LAB-1", device.Hostname);
        Assert.Equal("AA:BB:CC:DD:EE:01", device.Mac);
        Assert.Equal("1조, 창가", device.Memo);
    }

    private static FailureEntry Entry(string error, string operation) => new()
    {
        Label = operation,
        Desc = error,
        WorkerKey = operation,
        LastError = error,
        Timestamp = "2026-11-29 12:00:00"
    };
}
