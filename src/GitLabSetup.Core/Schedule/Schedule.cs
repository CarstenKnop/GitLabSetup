using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Schedule;

/// <summary>A task in Windows Task Scheduler that starts one program every day.</summary>
/// <param name="Name">The task's name in Task Scheduler.</param>
/// <param name="Command">Full path of the program.</param>
/// <param name="Arguments">What is passed to it.</param>
/// <param name="Hour">Hour of the day, 0-23.</param>
/// <param name="Minute">Minute, 0-59.</param>
/// <param name="UserId">The Windows account it runs as: the person's own, with their own rights.</param>
public sealed record ScheduledTask(string Name, string Command, string Arguments, int Hour, int Minute, string UserId)
{
    public const string BackupTaskName = "GitLab Setup nightly backup";

    /// <summary>The switch that tells the application to make a backup and end, without a window.</summary>
    public const string BackupSwitch = "--backup";

    public string TimeText => string.Create(CultureInfo.InvariantCulture, $"{Hour:00}:{Minute:00}");

    /// <summary>True when the other task starts the same program at the same time.</summary>
    public bool SameAs(ScheduledTask other) =>
        string.Equals(Command, other.Command, StringComparison.OrdinalIgnoreCase)
        && Arguments == other.Arguments && Hour == other.Hour && Minute == other.Minute;
}

public sealed class ScheduleException(string message) : Exception(message);

public interface IScheduledTasks
{
    Task<ScheduledTask?> FindAsync(string name, CancellationToken cancellationToken);

    /// <summary>Creates the task, or replaces one of the same name.</summary>
    Task CreateAsync(ScheduledTask task, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken);
}

/// <summary>The task as the XML document Task Scheduler takes and gives back.</summary>
public static class TaskXml
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>
    /// A daily task that runs as the person, only while they are signed in - which is also
    /// the only time Docker Desktop runs - and catches up as soon as possible when the
    /// computer was off or asleep at the set time. No password is stored for it.
    /// </summary>
    public static string Build(ScheduledTask task)
    {
        var start = new DateTime(2026, 1, 1, task.Hour, task.Minute, 0, DateTimeKind.Unspecified);

        var document = new XDocument(
            new XElement(Ns + "Task", new XAttribute("version", "1.2"),
                new XElement(Ns + "RegistrationInfo",
                    new XElement(Ns + "Description", "Backs GitLab up to the share every day. Created by GitLab Setup.")),
                new XElement(Ns + "Triggers",
                    new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", start.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1")))),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(Ns + "UserId", task.UserId),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "AllowHardTerminate", "true"),
                    new XElement(Ns + "StartWhenAvailable", "true"),
                    new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(Ns + "AllowStartOnDemand", "true"),
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "Hidden", "false"),
                    new XElement(Ns + "ExecutionTimeLimit", "PT12H"),
                    new XElement(Ns + "Priority", "7")),
                new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(Ns + "Exec",
                        new XElement(Ns + "Command", task.Command),
                        new XElement(Ns + "Arguments", task.Arguments)))));

        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + document.ToString();
    }

    /// <summary>Reads back what Task Scheduler holds. Null when the text is not a task this application could have written.</summary>
    public static ScheduledTask? Read(string name, string xml)
    {
        try
        {
            var start = xml.IndexOf("<Task", StringComparison.Ordinal);

            if (start < 0)
            {
                return null;
            }

            var root = XDocument.Parse(xml[start..]).Root;
            var exec = root?.Element(Ns + "Actions")?.Element(Ns + "Exec");
            var boundary = root?.Element(Ns + "Triggers")?.Element(Ns + "CalendarTrigger")?.Element(Ns + "StartBoundary")?.Value;
            var command = exec?.Element(Ns + "Command")?.Value;

            if (command is null || boundary is null
                || !DateTime.TryParse(boundary, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                return null;
            }

            return new ScheduledTask(
                name,
                command.Trim('"'),
                exec?.Element(Ns + "Arguments")?.Value ?? string.Empty,
                time.Hour,
                time.Minute,
                root?.Element(Ns + "Principals")?.Element(Ns + "Principal")?.Element(Ns + "UserId")?.Value ?? string.Empty);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}

/// <summary>Windows Task Scheduler, through the two programs Windows ships for it.</summary>
public sealed class WindowsScheduledTasks(IProcessRunner runner, string scratchFolder) : IScheduledTasks
{
    public async Task<ScheduledTask?> FindAsync(string name, CancellationToken cancellationToken)
    {
        RequirePlainName(name);

        // PowerShell is asked rather than schtasks because it can be told to answer in
        // UTF-8; a path with a letter outside ASCII would otherwise come back garbled.
        var result = await runner.RunAsync(
            new CommandSpec("powershell.exe",
            [
                "-NoProfile", "-NonInteractive", "-Command",
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; Export-ScheduledTask -TaskName '" + name + "' -ErrorAction Stop"
            ])
            {
                Purpose = "Look for the scheduled task",
                Timeout = TimeSpan.FromMinutes(1)
            },
            null, cancellationToken).ConfigureAwait(false);

        return result.Ok ? TaskXml.Read(name, result.Text) : null;
    }

    public async Task CreateAsync(ScheduledTask task, CancellationToken cancellationToken)
    {
        RequirePlainName(task.Name);

        Directory.CreateDirectory(scratchFolder);
        var file = Path.Combine(scratchFolder, "scheduled-task.xml");

        try
        {
            await File.WriteAllTextAsync(file, TaskXml.Build(task), Encoding.Unicode, cancellationToken).ConfigureAwait(false);

            var result = await runner.RunAsync(
                new CommandSpec("schtasks.exe", ["/Create", "/TN", task.Name, "/XML", file, "/F"])
                {
                    Purpose = "Create the scheduled task",
                    Timeout = TimeSpan.FromMinutes(1)
                },
                null, cancellationToken).ConfigureAwait(false);

            if (!result.Ok)
            {
                throw new ScheduleException("Windows did not accept the scheduled task: " + result.Tail(3));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    public async Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        RequirePlainName(name);

        var result = await runner.RunAsync(
            new CommandSpec("schtasks.exe", ["/Delete", "/TN", name, "/F"]) { Purpose = "Remove the scheduled task", Timeout = TimeSpan.FromMinutes(1) },
            null, cancellationToken).ConfigureAwait(false);

        return result.Ok;
    }

    private static void RequirePlainName(string name)
    {
        if (name.Length == 0 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_')))
        {
            throw new ArgumentException("A task name may contain letters, digits, spaces and hyphens only.", nameof(name));
        }
    }
}
