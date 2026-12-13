using GitLabSetup.Core.Docker;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Makes sure Docker is there and running Linux containers. Starting Docker Desktop is
/// done without asking - it changes nothing. Installing it is done only when the person
/// presses the button for it.
/// </summary>
public sealed class DockerStep(Toolbox tools) : ISetupStep
{
    public const string WingetId = "Docker.DockerDesktop";

    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(5);

    public string Id => StepIds.Docker;

    public string Title => "Docker Desktop";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        report.Working("Looking for Docker …");

        var installed = await tools.Docker.IsInstalledAsync(cancellationToken).ConfigureAwait(false);

        if (!installed && !tools.Desktop.IsInstalled)
        {
            session.DockerMissing = true;

            if (!session.DockerInstallApproved)
            {
                return StepResult.NeedsInput(
                    "Docker Desktop is not installed on this computer. GitLab runs inside it. "
                    + "Press \"Install Docker Desktop\" to have it installed, or install it yourself and press Check again.");
            }

            var failure = await InstallAsync(report, cancellationToken).ConfigureAwait(false);

            if (failure is not null)
            {
                return failure;
            }

            installed = await tools.Docker.IsInstalledAsync(cancellationToken).ConfigureAwait(false);
        }

        session.DockerMissing = false;

        if (!installed)
        {
            // Installed a moment ago: this application was started before Windows knew where Docker is.
            return StepResult.Failed(
                "Docker Desktop is installed, but this application cannot find the docker program yet. "
                + "Close this application and open it again. If Windows asked you to sign out or restart, do that first.");
        }

        var engine = await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false);

        if (engine is null)
        {
            engine = await StartAsync(report, cancellationToken).ConfigureAwait(false);

            if (engine is null)
            {
                return StepResult.Failed(
                    "Docker Desktop did not start within 5 minutes. Open Docker Desktop yourself. If it shows its terms, "
                    + "accept them; if it asks to update WSL, let it. When it says the engine is running, press Try again.");
            }
        }

        session.Engine = engine;

        if (!engine.RunsLinuxContainers)
        {
            return StepResult.Failed(
                "Docker is set to run Windows containers, and GitLab is a Linux container. Right-click the Docker icon "
                + "beside the clock, choose \"Switch to Linux containers\", then press Try again.");
        }

        report.Success("Docker " + engine.ServerVersion + " is running, with " + StepTools.Number(engine.Cpus)
            + " processors and " + Backup.Size.Text(engine.MemoryBytes) + " of memory for containers.");

        if (engine.MemoryBytes is > 0 and < 6L * 1024 * 1024 * 1024)
        {
            report.Warning("Docker may use less than 6 GB of memory. GitLab needs at least 4 GB for itself; "
                + "raise the limit in Docker Desktop's settings if GitLab turns out slow or unstable.");
        }

        return StepResult.Done("Docker " + engine.ServerVersion + " is running.");
    }

    private async Task<StepResult?> InstallAsync(IStepReporter report, CancellationToken cancellationToken)
    {
        report.Waiting("Installing Docker Desktop. Windows will ask for administrator rights; the download is about 600 MB …");

        CommandResult result;

        try
        {
            result = await tools.Commands.RunAsync(
                new CommandSpec("winget",
                [
                    "install", "--exact", "--id", WingetId, "--source", "winget",
                    "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity"
                ])
                {
                    Purpose = "Install Docker Desktop",
                    Timeout = TimeSpan.FromHours(1)
                },
                null, cancellationToken).ConfigureAwait(false);
        }
        catch (CommandNotFoundException)
        {
            return StepResult.Failed(
                "Windows' own installer program (winget) is not on this computer. Download Docker Desktop from "
                + "docker.com, install it, then press Check again.");
        }

        if (!result.Ok && !tools.Desktop.IsInstalled)
        {
            return StepResult.Failed(
                "Docker Desktop could not be installed. Install it yourself from docker.com, then press Check again.",
                result.Tail());
        }

        report.Success("Docker Desktop was installed.");
        return null;
    }

    private async Task<EngineInfo?> StartAsync(IStepReporter report, CancellationToken cancellationToken)
    {
        if (!tools.Desktop.Start())
        {
            report.Warning("Docker Desktop could not be started from here.");
        }

        var started = tools.Timeline.UtcNow;

        while (tools.Timeline.UtcNow - started < StartLimit)
        {
            var waited = tools.Timeline.UtcNow - started;

            // The very first start stops at Docker's terms; only the person can accept them.
            if (waited < TimeSpan.FromSeconds(45))
            {
                report.Working("Starting Docker Desktop … " + StepTools.Elapsed(waited));
            }
            else
            {
                report.Waiting("Still waiting for Docker Desktop (" + StepTools.Elapsed(waited)
                    + "). If its window is asking you something - its terms, a sign-in you can skip - answer it there.");
            }

            await tools.Timeline.DelayAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);

            var engine = await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false);

            if (engine is not null)
            {
                return engine;
            }
        }

        return null;
    }
}
