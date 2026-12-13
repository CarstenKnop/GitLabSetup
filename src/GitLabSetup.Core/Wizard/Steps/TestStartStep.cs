using GitLabSetup.Core.Backup;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Starts the throw-away GitLab a restore is tested in. It has its own container, its
/// own volumes and its own ports, and answers on this computer only - the real GitLab is
/// not stopped, not read and not changed.
/// </summary>
public sealed class TestStartStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.TestStart;

    public string Title => "Start a test copy";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var set = session.RequireBackup();
        var manifest = set.Manifest ?? throw new NeedsYouException("The chosen backup has no readable manifest. Choose another one.");
        var test = tools.Test;

        var engine = await StepTools.RequireEngineAsync(tools, cancellationToken).ConfigureAwait(false);

        if (await RestoreTools.ExistsAsync(tools, test, cancellationToken).ConfigureAwait(false))
        {
            report.Working("Removing what an earlier test left behind …");
            await RestoreTools.RemoveAsync(tools, test, cancellationToken).ConfigureAwait(false);
            report.Info("An earlier test copy was removed first.");
        }

        // Two GitLabs share the memory Docker has. Where the copy does not fit, both - the
        // real one included - slow down until Docker itself stops answering.
        report.Working("Looking at how much memory Docker has free …");

        if (await tools.Docker.MemoryInUseAsync(cancellationToken).ConfigureAwait(false) is { } used)
        {
            var free = engine.MemoryBytes - used;

            if (free < MemoryNeeded)
            {
                return StepResult.Failed(
                    "There is not enough free memory in Docker for a second GitLab. Docker has " + Size.Text(engine.MemoryBytes) + " for containers, "
                    + Size.Text(used) + " of it are in use, and the test copy needs about " + Size.Text(MemoryNeeded) + ". "
                    + "Stop containers you do not need, or give Docker more memory - Docker Desktop, Settings, Resources, "
                    + "or the line \"memory=\" under [wsl2] in the file .wslconfig in your user folder - then try again. Nothing was changed.");
            }

            report.Info("Docker has " + Size.Text(free) + " of memory free; the test copy needs about " + Size.Text(MemoryNeeded) + ".");
        }

        var options = manifest.Options with
        {
            Frugal = true,
            Hostname = "localhost",
            LocalOnly = true,
            WebPort = FirstFree(18080, 18081, 18082, 18083),
            SshPort = FirstFree(18022, 18023, 18024, 18025),
            Pages = false,
            Registry = false
        };

        session.Options = options;
        session.TestUrl = options.ExternalUrl;

        await RestoreTools.CreateFromBackupAsync(tools, test, options, set, report, cancellationToken).ConfigureAwait(false);

        return StepResult.Done("A test copy of GitLab " + options.Version + " is running at " + options.ExternalUrl + ", reachable from this computer only.");
    }

    /// <summary>
    /// What a GitLab that is set to use little memory needs to start, restore and be
    /// checked. Measured: a copy with two web processes peaked at 5.6 GB while GitLab's
    /// own check ran on 29 MB of data.
    /// </summary>
    public const long MemoryNeeded = 6L * 1024 * 1024 * 1024;

    private int FirstFree(params int[] candidates) =>
        candidates.FirstOrDefault(port => !tools.Machine.PortInUse(port), candidates[0]);
}
