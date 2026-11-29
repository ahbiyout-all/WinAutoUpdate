using System.Net.Sockets;
using System.Text;
using WinAutoUpdate.PowerController.Commander;
using WinAutoUpdate.PowerController.Core.Networking;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);

var dataDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "WinAutoUpdate", "PowerCommander");
Directory.CreateDirectory(dataDirectory);

var replyHub = new ReplyHub();
CommanderHub? hub = null;
try
{
    hub = new CommanderHub(replyHub);
    hub.Start();
}
catch (SocketException ex)
{
    Console.Error.WriteLine($"UDP 9986 hub unavailable ({ex.Message}); continuing with direct channels only.");
    hub?.Dispose();
    hub = null;
}

var sender = new CommandSender(replyHub);
var journal = new FailureJournal(Path.Combine(dataDirectory, "failure-journal.json"));
var commander = new FleetCommander(sender, journal);

try
{
    return await commander.RunAsync(CommandLine.Parse(args));
}
finally
{
    hub?.Dispose();
}
