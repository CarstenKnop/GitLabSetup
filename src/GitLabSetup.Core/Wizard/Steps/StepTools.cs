using System.Globalization;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>What several steps do in the same way.</summary>
internal static class StepTools
{
    /// <summary>How long the first start of GitLab may take before the step gives up waiting.</summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(30);

    public static async Task<EngineInfo> RequireEngineAsync(Toolbox tools, CancellationToken cancellationToken) =>
        await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new NeedsYouException("Docker is not running. Start Docker Desktop, wait until it says the engine is running, then press Try again.");

    /// <summary>Downloads the image unless it is already on this computer.</summary>
    public static async Task EnsureImageAsync(Toolbox tools, InstallOptions options, IStepReporter report, CancellationToken cancellationToken)
    {
        if (await tools.Docker.ImageExistsAsync(options.Image, cancellationToken).ConfigureAwait(false))
        {
            report.Detail("The image " + options.Image + " is already here.");
            return;
        }

        var name = "GitLab " + options.Version;
        var parts = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<string>(StringComparer.Ordinal);

        report.Working("Downloading " + name + " (about 2 GB) …");

        var result = await tools.Docker.PullAsync(options.Image, line =>
        {
            // "3f4a…: Pull complete" - one line per part of the image and per change of state.
            var colon = line.IndexOf(':', StringComparison.Ordinal);

            if (colon is < 6 or > 20)
            {
                return;
            }

            var part = line[..colon];
            parts.Add(part);

            if (line.Contains("Pull complete", StringComparison.Ordinal) || line.Contains("Already exists", StringComparison.Ordinal))
            {
                finished.Add(part);
            }

            report.Working("Downloading " + name + ": " + Number(finished.Count) + " of " + Number(parts.Count) + " parts are in …");
        }, cancellationToken).ConfigureAwait(false);

        if (!result.Ok)
        {
            throw new GitLabCommandException(
                "The image " + options.Image + " could not be downloaded. Check the version and the internet connection, then try again.",
                result.Tail());
        }

        report.Success(name + " was downloaded.");
    }

    public static async Task WaitUntilReadyAsync(Toolbox tools, Deployment deployment, IStepReporter report, string what, CancellationToken cancellationToken) =>
        await tools.GitLab(deployment).WaitUntilHealthyAsync(
            tools.Timeline,
            waited => report.Working(what + " " + Elapsed(waited) + " so far; this usually takes 3 to 8 minutes …"),
            StartLimit,
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Resolves the backup a restore or a test works with: the one the person chose, or
    /// the newest complete one.
    /// </summary>
    public static BackupSet? Choose(SetupSession session)
    {
        var complete = session.Backups.Where(set => set.IsComplete).ToList();

        return session.SelectedBackup is null
            ? complete.FirstOrDefault()
            : complete.FirstOrDefault(set => set.Name == session.SelectedBackup);
    }

    public static string Describe(BackupSet set)
    {
        var manifest = set.Manifest;

        return manifest is null
            ? set.Name
            : "the backup of " + When(manifest.CreatedUtc) + " (GitLab " + manifest.Options.Version + ", " + Size.Text(manifest.TotalBytes) + ")";
    }

    /// <summary>A moment as a person reads it; always in UTC so the text is the same everywhere.</summary>
    public static string When(DateTimeOffset time) =>
        time.UtcDateTime.ToString("d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);

    public static string Elapsed(TimeSpan time) =>
        time.TotalMinutes >= 1
            ? Number((int)time.TotalMinutes) + " min " + Number(time.Seconds) + " s"
            : Number((int)time.TotalSeconds) + " s";

    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
