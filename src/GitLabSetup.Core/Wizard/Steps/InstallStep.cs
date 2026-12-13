using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Puts GitLab on this computer: writes the Compose file, downloads the image, starts the
/// container and waits until GitLab says it is ready.
/// <para>
/// On a later run it compares what is there with what it would write. Equal means done;
/// changed choices - another port, Pages switched on - mean the container is created
/// again around the same data.
/// </para>
/// </summary>
public sealed class InstallStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Install;

    public string Title => "Install GitLab";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var options = session.RequireOptions();
        var live = tools.Live;
        var wanted = ComposeFile.Render(options, live);

        await StepTools.RequireEngineAsync(tools, cancellationToken).ConfigureAwait(false);

        report.Working("Looking at what is already here …");

        var container = await tools.Docker.ContainerAsync(live.Container, cancellationToken).ConfigureAwait(false);
        var written = tools.Files.FileExists(live.ComposeFile) ? tools.Files.ReadAllText(live.ComposeFile) : null;
        var upToDate = container is not null && container.Image == options.Image && written == wanted;

        if (container is not null && GitLabVersion.FromImage(container.Image) is { } installed && installed.Tag != options.ImageTag)
        {
            return StepResult.Failed(
                "GitLab " + installed + " is installed on this computer, and the choices ask for " + options.Version + ". "
                + "This application does not change the version of an installed GitLab. Go back to \"Address and options\" and press Check again.");
        }

        if (!upToDate)
        {
            await StepTools.EnsureImageAsync(tools, options, report, cancellationToken).ConfigureAwait(false);

            tools.Files.CreateDirectory(live.ComposeFolder);
            tools.Files.WriteAllText(live.ComposeFile, wanted);

            report.Working(container is null ? "Creating the GitLab container …" : "Creating the GitLab container again with the new choices …");

            var up = await tools.Docker.ComposeUpAsync(live.ComposeFile, live.Project, null, cancellationToken).ConfigureAwait(false);

            if (!up.Ok)
            {
                return StepResult.Failed(
                    "Docker could not start the GitLab container. The most common cause is a port that another program took in the meantime.",
                    up.Tail(8));
            }

            session.RecordChange(
                "Installed GitLab " + options.Version + " as the Docker container \"" + live.Container + "\", with its data in the Docker volumes "
                + string.Join(", ", live.Volumes) + ". The description is in " + live.ComposeFile + ".",
                "docker compose -p " + live.Project + " -f \"" + live.ComposeFile + "\" down   (add -v to delete all of GitLab's data as well)");

            report.Success(container is null ? "The GitLab container was created." : "The GitLab container was created again.");
        }
        else if (container is { IsRunning: false })
        {
            report.Working("GitLab is installed but stopped; starting it …");

            var up = await tools.Docker.ComposeUpAsync(live.ComposeFile, live.Project, null, cancellationToken).ConfigureAwait(false);

            if (!up.Ok)
            {
                return StepResult.Failed("Docker could not start the GitLab container.", up.Tail(8));
            }
        }

        await StepTools.WaitUntilReadyAsync(tools, live, report, "GitLab is starting.", cancellationToken).ConfigureAwait(false);

        if (!tools.Desktop.StartsAtSignIn)
        {
            tools.Desktop.EnableStartAtSignIn();

            session.RecordChange(
                "Docker Desktop now starts when you sign in to Windows, so GitLab is up whenever you are.",
                "Docker Desktop > Settings > General > untick \"Start Docker Desktop when you sign in to your computer\".");

            report.Success("Docker Desktop now starts when you sign in.");
        }

        return StepResult.Done(upToDate
            ? "GitLab " + options.Version + " is installed and running. Nothing was changed."
            : "GitLab " + options.Version + " is installed and running.");
    }
}
