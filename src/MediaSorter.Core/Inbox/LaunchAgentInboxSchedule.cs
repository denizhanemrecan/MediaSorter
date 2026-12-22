using System.Xml.Linq;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

public sealed class LaunchAgentInboxSchedule(BackgroundCommand command, string? agentFolder = null) : IInboxSchedule
{
    private const string Label = "io.github.denizhanemrecan.mediasorter.inbox";

    private readonly string _agentFolder = agentFolder
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");

    public TimeSpan Interval => InboxSchedules.Interval;
    public bool PausesOnBattery => false;

    private string AgentPath => Path.Combine(_agentFolder, Label + ".plist");

    public async Task RegisterAsync()
    {
        var domain = await UserDomainAsync();
        await LaunchctlAsync("bootout", $"{domain}/{Label}");
        await WriteAgentAsync();
        var result = await LaunchctlAsync("bootstrap", domain, AgentPath);
        if (result.ExitCode == 0)
            return;
        File.Delete(AgentPath);
        throw new IOException($"macOS refused to schedule the inbox: {result.StdErr.Trim()}");
    }

    public async Task RemoveAsync()
    {
        await LaunchctlAsync("bootout", $"{await UserDomainAsync()}/{Label}");
        if (File.Exists(AgentPath))
            File.Delete(AgentPath);
    }

    internal async Task WriteAgentAsync()
    {
        Directory.CreateDirectory(_agentFolder);
        await File.WriteAllTextAsync(AgentPath, Definition().Declaration + "\n" + Definition());
    }

    private XDocument Definition() => new(
        new XDeclaration("1.0", "UTF-8", null),
        new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
        new XElement("plist", new XAttribute("version", "1.0"),
            new XElement("dict",
                new XElement("key", "Label"), new XElement("string", Label),
                new XElement("key", "ProgramArguments"),
                new XElement("array", new XElement("string", command.Executable), new XElement("string", command.Argument)),
                new XElement("key", "StartInterval"), new XElement("integer", (int)Interval.TotalSeconds),
                new XElement("key", "RunAtLoad"), new XElement("true"),
                new XElement("key", "ProcessType"), new XElement("string", "Background"),
                new XElement("key", "LowPriorityIO"), new XElement("true"))));

    private static async Task<string> UserDomainAsync()
    {
        var id = await ProcessRunner.RunAsync("/usr/bin/id", ["-u"], null, CancellationToken.None);
        return $"gui/{id.StdOut.Trim()}";
    }

    private static Task<ProcessResult> LaunchctlAsync(params string[] args) =>
        ProcessRunner.RunAsync("/bin/launchctl", args, null, CancellationToken.None);
}
