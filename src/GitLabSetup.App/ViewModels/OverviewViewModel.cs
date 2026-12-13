using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.App.ViewModels;

/// <summary>How one line of the overview is doing. Always shown as a word too, never as colour alone.</summary>
public enum StatusLevel
{
    Neutral,
    Good,
    Warning,
    Problem
}

/// <param name="Name">What the line is about.</param>
/// <param name="Glyph">An icon (Segoe Fluent Icons).</param>
/// <param name="StateWord">Where it stands, in a word or two.</param>
/// <param name="Detail">One sentence more.</param>
public sealed record StatusLine(string Name, string Glyph, StatusLevel Level, string StateWord, string Detail);

/// <summary>One thing the application can do, as offered on the first page.</summary>
public sealed record JobOffer(JobKind Kind, string Title, string Description, string Button, bool IsPrimary);

/// <summary>Where the overview's facts come from: this computer, or - in a showcase - an example.</summary>
public interface IOverviewSource
{
    Task<Overview> ReadAsync(CancellationToken cancellationToken);
}

public sealed class LiveOverviewSource(OverviewProbe probe) : IOverviewSource
{
    public Task<Overview> ReadAsync(CancellationToken cancellationToken) => probe.ReadAsync(cancellationToken);
}

/// <summary>
/// The first page: how things stand right now, and what can be done about it. Everything on
/// it is looked up afresh each time the page is shown.
/// </summary>
public sealed partial class OverviewViewModel(IOverviewSource source, ITimeline timeline, IAppLog log, Dispatcher dispatcher) : ObservableObject
{
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(36);

    private int _reads;

    public ObservableCollection<StatusLine> Lines { get; } = [];

    public ObservableCollection<JobOffer> Offers { get; } = [];

    [ObservableProperty]
    private bool _isReading;

    [ObservableProperty]
    private string _headline = "Looking at this computer …";

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private StatusLevel _level = StatusLevel.Neutral;

    /// <summary>Looks again. A newer look replaces an older one that is still under way.</summary>
    [RelayCommand]
    public void Refresh()
    {
        var read = ++_reads;

        IsReading = true;

        _ = Task.Run(async () =>
        {
            Overview? overview = null;

            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));

                overview = await source.ReadAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Warning("Overview", "The state of this computer could not be read: " + ex.Message);
            }

            await dispatcher.InvokeAsync(() =>
            {
                if (read != _reads)
                {
                    return;
                }

                IsReading = false;

                if (overview is null)
                {
                    Headline = "The state of this computer could not be read.";
                    Detail = "The diagnostic log below has the reason. You can still start any of the jobs.";
                    Level = StatusLevel.Warning;
                    Offer(new Overview());
                }
                else
                {
                    Show(overview);
                }
            });
        });
    }

    /// <summary>Puts a finished look on screen. Also used by the showcase.</summary>
    public void Show(Overview overview)
    {
        var now = timeline.UtcNow;

        Lines.Clear();

        foreach (var line in Describe(overview, now))
        {
            Lines.Add(line);
        }

        Summarise(overview, now);
        Offer(overview);
    }

    private void Summarise(Overview overview, DateTimeOffset now)
    {
        if (!overview.IsSetUp)
        {
            if (overview.GitLab is not null)
            {
                Headline = "There is a GitLab on this computer that this Windows account did not set up.";
                Detail = "Run the set-up to take it over as it is, or restore a backup from the NAS over it.";
                Level = StatusLevel.Warning;
            }
            else
            {
                Headline = "GitLab is not set up on this computer yet.";
                Detail = "Set it up from scratch, or - if there is a backup on your NAS - bring that GitLab back here.";
                Level = StatusLevel.Neutral;
            }

            return;
        }

        var problem = Lines.FirstOrDefault(line => line.Level == StatusLevel.Problem);
        var warning = Lines.FirstOrDefault(line => line.Level == StatusLevel.Warning);

        if (problem is not null)
        {
            Headline = problem.Name + ": " + Lower(problem.StateWord) + ".";
            Detail = problem.Detail;
            Level = StatusLevel.Problem;
        }
        else if (overview.GitLab is { IsHealthy: true })
        {
            Headline = "GitLab is running at " + overview.Url + (overview.BackupAge(now) is { } age ? " and was backed up " + Ago(age) + "." : ".");
            Detail = warning is null ? "Everything is in place." : warning.Name + ": " + Lower(warning.StateWord) + ". " + warning.Detail;
            Level = warning is null ? StatusLevel.Good : StatusLevel.Warning;
        }
        else
        {
            Headline = warning is null ? "GitLab is set up on this computer." : warning.Name + ": " + Lower(warning.StateWord) + ".";
            Detail = warning?.Detail ?? string.Empty;
            Level = StatusLevel.Warning;
        }
    }

    private static List<StatusLine> Describe(Overview overview, DateTimeOffset now)
    {
        var lines = new List<StatusLine>();
        var setUp = overview.IsSetUp;
        var again = SetupName(overview);

        // ----- GitLab -----------------------------------------------------------------
        const string GitLabGlyph = "";

        if (overview.GitLab is { } gitlab)
        {
            var version = overview.Version is null ? string.Empty : "Version " + overview.Version;
            var where = overview.Url is null ? string.Empty : " at " + overview.Url;

            lines.Add(gitlab switch
            {
                { IsHealthy: true } => new StatusLine("GitLab", GitLabGlyph, StatusLevel.Good, "Running", version + where + "."),
                { IsRunning: true } => new StatusLine("GitLab", GitLabGlyph, StatusLevel.Warning, "Starting", "It needs a few minutes after Docker has started. " + version + "."),
                _ => new StatusLine("GitLab", GitLabGlyph, StatusLevel.Problem, "Stopped", "The container is there but not running (Docker says: " + gitlab.State + "). \"" + again + "\" starts it.")
            });
        }
        else if (overview.Engine is null && overview.Url is not null)
        {
            lines.Add(new StatusLine("GitLab", GitLabGlyph, StatusLevel.Warning, "Not running", "It was set up at " + overview.Url + ", but Docker is not running. \"" + again + "\" starts both."));
        }
        else
        {
            lines.Add(new StatusLine("GitLab", GitLabGlyph, StatusLevel.Neutral, "Not installed", "No GitLab container on this computer."));
        }

        // ----- Docker -----------------------------------------------------------------
        const string DockerGlyph = "";

        lines.Add(overview switch
        {
            { Engine: { } engine } => new StatusLine("Docker Desktop", DockerGlyph, StatusLevel.Good, "Running", "Docker " + engine.ServerVersion + "."),
            { DockerInstalled: true } => new StatusLine("Docker Desktop", DockerGlyph, setUp ? StatusLevel.Problem : StatusLevel.Warning, "Not running",
                "Start Docker Desktop, or choose a job below: each one starts it when it needs it."),
            _ => new StatusLine("Docker Desktop", DockerGlyph, StatusLevel.Neutral, "Not installed", "The set-up offers to install it.")
        });

        // ----- the runner -------------------------------------------------------------
        const string RunnerGlyph = "";

        lines.Add(overview.Runner switch
        {
            ServiceState.Running => new StatusLine("CI runner", RunnerGlyph, StatusLevel.Good, "Running", "A Windows service that runs your pipelines."),
            ServiceState.Changing => new StatusLine("CI runner", RunnerGlyph, StatusLevel.Warning, "Starting or stopping", "The Windows service is changing state right now."),
            ServiceState.Stopped => new StatusLine("CI runner", RunnerGlyph, overview.RunnerWanted ? StatusLevel.Problem : StatusLevel.Neutral, "Stopped",
                "The Windows service is installed but not running. \"" + again + "\" starts it."),
            _ => new StatusLine("CI runner", RunnerGlyph, overview.RunnerWanted && setUp ? StatusLevel.Warning : StatusLevel.Neutral, "Not installed",
                overview.RunnerWanted && setUp ? "It is part of your choices but not installed. \"" + again + "\" installs it." : "Pipelines need one; the set-up installs it.")
        });

        // ----- the nightly task -------------------------------------------------------
        const string ClockGlyph = "";

        lines.Add(overview.Task is { } task
            ? new StatusLine("Nightly backup", ClockGlyph, StatusLevel.Good, "Every day at " + task.TimeText, "Windows starts it while you are signed in. A missed night is made up at the next sign-in.")
            : new StatusLine("Nightly backup", ClockGlyph, setUp ? StatusLevel.Problem : StatusLevel.Neutral, "Not scheduled",
                setUp ? "Nothing backs GitLab up by itself. \"" + again + "\" puts the task back." : "The set-up creates it."));

        // ----- the share --------------------------------------------------------------
        const string ShareGlyph = "";

        if (overview.Share.Length == 0)
        {
            lines.Add(new StatusLine("Backups on the NAS", ShareGlyph, StatusLevel.Neutral, "No folder chosen", "The set-up asks where they should go."));
        }
        else if (!overview.ShareReachable)
        {
            lines.Add(new StatusLine("Backups on the NAS", ShareGlyph, StatusLevel.Problem, "Folder cannot be reached",
                overview.Share + " does not open. Is the NAS on? Open the folder once in File Explorer and let Windows remember the sign-in."));
        }
        else if (overview.BackupAge(now) is { } age)
        {
            lines.Add(new StatusLine("Backups on the NAS", ShareGlyph, age <= Fresh ? StatusLevel.Good : StatusLevel.Warning,
                "Newest is " + Old(age),
                overview.Backups.ToString(CultureInfo.InvariantCulture) + " backup(s) in " + overview.Share
                + (overview.NewestBackup?.Manifest is { } manifest ? ". The newest has " + Size.Text(manifest.TotalBytes) + "." : ".")));
        }
        else
        {
            lines.Add(new StatusLine("Backups on the NAS", ShareGlyph, setUp ? StatusLevel.Warning : StatusLevel.Neutral, "None yet", "No complete backup in " + overview.Share + "."));
        }

        if (overview.LastRun is { Ok: false } failed)
        {
            lines.Add(new StatusLine("Last backup run", "", StatusLevel.Problem, "Failed " + Ago(now - failed.WhenUtc), failed.Message));
        }

        // ----- the restore test -------------------------------------------------------
        const string TestGlyph = "";

        if (overview.LastTest is { } test)
        {
            lines.Add(test.Ok
                ? new StatusLine("Restore test", TestGlyph, StatusLevel.Good, "Passed " + Ago(now - test.WhenUtc), "With the backup " + test.SetName + ". " + test.Message)
                : new StatusLine("Restore test", TestGlyph, StatusLevel.Problem, "Failed " + Ago(now - test.WhenUtc), "With the backup " + test.SetName + ". " + test.Message));
        }
        else if (overview.Backups > 0)
        {
            lines.Add(new StatusLine("Restore test", TestGlyph, StatusLevel.Warning, "Never run", "A backup is proven only by restoring it. \"Test a restore\" does that beside the real GitLab."));
        }

        if (overview.TestProject)
        {
            lines.Add(overview.TestProjectPassedUtc is { } passed
                ? new StatusLine("Test project", TestGlyph, StatusLevel.Good, "Passed " + Ago(now - passed),
                    "Its pipeline used the runner, the package registry, the container registry, Pages and releases. \"Remove the test project\" takes it out of GitLab again.")
                : new StatusLine("Test project", TestGlyph, StatusLevel.Warning, "Not passed yet",
                    "It is in GitLab, but its pipeline has not passed. \"Try it with a test project\" runs it again."));
        }

        if (overview.TestCopyPresent)
        {
            lines.Add(new StatusLine("Test copy", TestGlyph, StatusLevel.Warning, "Still there", "A throw-away GitLab from a restore test was left behind. \"Test a restore\" removes it at its start."));
        }

        return lines;
    }

    /// <summary>What the set-up job is called once a GitLab is here: it either checks or carries on.</summary>
    private static string SetupName(Overview overview) => overview.IsUnfinished ? "Continue the set-up" : "Check the set-up";

    private void Offer(Overview overview)
    {
        var offers = new List<JobOffer>();

        if (overview.IsUnfinished)
        {
            // Offered first, and under a name that says what it is: the set-up stopped half-way.
            offers.Add(new JobOffer(JobKind.Setup, SetupName(overview),
                "The set-up did not get to its end. This goes through its steps again, leaves alone what is in place, and carries on where it stopped.",
                SetupName(overview), IsPrimary: true));
        }

        if (overview.IsSetUp)
        {
            offers.Add(new JobOffer(JobKind.Backup, "Back up now",
                "Makes a backup right now and puts it on the NAS - the same thing the nightly task does. GitLab stays usable.",
                "Back up now", IsPrimary: !overview.IsUnfinished));

            offers.Add(new JobOffer(JobKind.RestoreTest, "Test a restore",
                "Restores a backup from the NAS into a second, throw-away GitLab, checks it and removes it again. The real GitLab is not touched. Takes 10 to 20 minutes.",
                "Test a restore", IsPrimary: false));

            if (!overview.IsUnfinished)
            {
                offers.Add(new JobOffer(JobKind.TestProject, "Try it with a test project",
                    overview.TestProject
                        ? "Runs the pipeline of the test project again and checks what it publishes. Changes nothing else in GitLab."
                        : "Puts a small project into GitLab - a Windows application, a library and a website - and runs its pipeline: "
                          + "tests, a NuGet package, a container image, a Pages site and a release. Shows that every part of this GitLab works. About 10 minutes.",
                    overview.TestProject ? "Run it again" : "Try it", IsPrimary: false));

                if (overview.TestProject)
                {
                    offers.Add(new JobOffer(JobKind.RemoveTestProject, "Remove the test project",
                        "Takes the test project out of GitLab again, with its packages, its image, its releases and its site. Nothing else is touched.",
                        "Remove it", IsPrimary: false));
                }

                offers.Add(new JobOffer(JobKind.Setup, SetupName(overview),
                    "Goes through every step of the set-up again. What is in place is left alone; what is missing or stopped is put right. Also the way to change your choices.",
                    SetupName(overview), IsPrimary: false));
            }

            offers.Add(new JobOffer(JobKind.Restore, "Restore onto this computer",
                "Replaces the GitLab on this computer with a backup from the NAS. Asks separately before anything is removed.",
                "Restore a backup", IsPrimary: false));
        }
        else
        {
            offers.Add(new JobOffer(JobKind.Setup, "Set up GitLab on this computer",
                "Installs GitLab in Docker, signs you in for the first time, adds a CI runner and schedules a backup to your NAS every night. About 20 minutes, most of it waiting.",
                "Set up GitLab", IsPrimary: true));

            offers.Add(new JobOffer(JobKind.Restore, "Restore onto this computer",
                "For a new or reinstalled computer: brings GitLab back from a backup on your NAS, exactly as it was, and schedules the nightly backup again.",
                "Restore a backup", IsPrimary: false));

            offers.Add(new JobOffer(JobKind.RestoreTest, "Test a restore",
                "Restores a backup from the NAS into a throw-away GitLab, checks it and removes it again. Changes nothing else.",
                "Test a restore", IsPrimary: false));
        }

        Offers.Clear();

        foreach (var offer in offers)
        {
            Offers.Add(offer);
        }
    }

    private static string Old(TimeSpan age) => age switch
    {
        { TotalMinutes: < 90 } => Count((int)Math.Max(1, age.TotalMinutes), "minute") + " old",
        { TotalHours: < 48 } => Count((int)age.TotalHours, "hour") + " old",
        _ => Count((int)age.TotalDays, "day") + " old"
    };

    private static string Ago(TimeSpan age) => age switch
    {
        { TotalMinutes: < 2 } => "a moment ago",
        { TotalMinutes: < 90 } => Count((int)age.TotalMinutes, "minute") + " ago",
        { TotalHours: < 48 } => Count((int)age.TotalHours, "hour") + " ago",
        _ => Count((int)age.TotalDays, "day") + " ago"
    };

    private static string Count(int number, string unit) =>
        number.ToString(CultureInfo.InvariantCulture) + " " + unit + (number == 1 ? string.Empty : "s");

    private static string Lower(string text) =>
        text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
}
