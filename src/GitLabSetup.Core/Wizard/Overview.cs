using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;

namespace GitLabSetup.Core.Wizard;

/// <summary>
/// How things stand right now, as the first page shows it. Everything here was looked at
/// a moment ago; nothing is remembered from an earlier run except the person's choices.
/// </summary>
public sealed record Overview
{
    public bool DockerInstalled { get; init; }

    public EngineInfo? Engine { get; init; }

    /// <summary>The GitLab container, or null when there is none.</summary>
    public ContainerInfo? GitLab { get; init; }

    public GitLabVersion? Version { get; init; }

    /// <summary>Where GitLab answers, from the saved choices.</summary>
    public string? Url { get; init; }

    /// <summary>True when the saved choices include a CI runner.</summary>
    public bool RunnerWanted { get; init; }

    public ServiceState Runner { get; init; }

    public ScheduledTask? Task { get; init; }

    public string Share { get; init; } = string.Empty;

    public bool ShareReachable { get; init; }

    public int Backups { get; init; }

    public BackupSet? NewestBackup { get; init; }

    public LastBackup? LastRun { get; init; }

    public LastRestoreTest? LastTest { get; init; }

    /// <summary>A throw-away copy from a restore test is still there.</summary>
    public bool TestCopyPresent { get; init; }

    /// <summary>The test project was created with this application and not removed since.</summary>
    public bool TestProject { get; init; }

    /// <summary>When the test project's pipeline last passed with everything in place.</summary>
    public DateTimeOffset? TestProjectPassedUtc { get; init; }

    /// <summary>
    /// True when GitLab was set up with this application on this computer. While Docker is
    /// not running the container cannot be seen; the saved choices then speak for it - a
    /// GitLab that is merely switched off is not one that has to be set up again.
    /// </summary>
    public bool IsSetUp => Url is not null && (GitLab is not null || Engine is null);

    /// <summary>
    /// True when a set-up was started here and never reached its end: GitLab is there, but
    /// nothing was ever backed up and no nightly task exists.
    /// </summary>
    public bool IsUnfinished => IsSetUp && Task is null && Backups == 0 && LastRun is null;

    /// <summary>Age of the newest backup on the share, or null when there is none.</summary>
    public TimeSpan? BackupAge(DateTimeOffset nowUtc) =>
        NewestBackup?.CreatedUtc is { } created ? nowUtc - created : null;
}

public sealed class OverviewProbe(Toolbox tools)
{
    public async Task<Overview> ReadAsync(CancellationToken cancellationToken)
    {
        var settings = tools.Settings.Load();
        var installed = await tools.Docker.IsInstalledAsync(cancellationToken).ConfigureAwait(false);
        var engine = installed ? await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false) : null;

        ContainerInfo? gitlab = null;
        var testCopy = false;

        if (engine is not null)
        {
            gitlab = await tools.Docker.ContainerAsync(tools.Live.Container, cancellationToken).ConfigureAwait(false);
            testCopy = await tools.Docker.ContainerAsync(tools.Test.Container, cancellationToken).ConfigureAwait(false) is not null;
        }

        var share = settings.BackupShare;
        var reachable = share.Length > 0 && tools.Files.DirectoryExists(share);
        IReadOnlyList<BackupSet> sets = reachable ? tools.Catalog.List(new ShareLayout(share)) : [];
        var complete = sets.Where(set => set.IsComplete).ToList();

        return new Overview
        {
            DockerInstalled = installed || tools.Desktop.IsInstalled,
            Engine = engine,
            GitLab = gitlab,
            Version = GitLabVersion.FromImage(gitlab?.Image) ?? settings.Options?.Version,
            Url = settings.Options?.ExternalUrl,
            RunnerWanted = settings.Runner && settings.Options is not null,
            Runner = await tools.RunnerService.StateAsync(cancellationToken).ConfigureAwait(false),
            Task = await tools.Tasks.FindAsync(ScheduledTask.BackupTaskName, cancellationToken).ConfigureAwait(false),
            Share = share,
            ShareReachable = reachable,
            Backups = complete.Count,
            NewestBackup = complete.FirstOrDefault(),
            LastRun = LastBackup.Read(tools.Files, tools.Locations.LastBackupFile),
            LastTest = LastRestoreTest.Read(tools.Files, tools.Locations.LastRestoreTestFile),
            TestCopyPresent = testCopy,
            TestProject = settings.TestProject,
            TestProjectPassedUtc = settings.TestProjectPassedUtc
        };
    }
}
