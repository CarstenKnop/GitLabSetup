namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Installs the very version of GitLab the backup was made with, around the configuration
/// and the secrets file saved in the backup. A backup can only be restored into the same
/// version it came from.
/// </summary>
public sealed class RestoreInstallStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.RestoreInstall;

    public string Title => "Install the same GitLab";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var options = session.RequireOptions();
        var set = session.RequireBackup();
        var live = tools.Live;

        await StepTools.RequireEngineAsync(tools, cancellationToken).ConfigureAwait(false);

        if (session.AlreadyRestored)
        {
            await StepTools.WaitUntilReadyAsync(tools, live, report, "GitLab is starting.", cancellationToken).ConfigureAwait(false);

            return StepResult.Done("GitLab " + options.Version + " is installed and holds the chosen backup. Nothing was changed.");
        }

        if (await RestoreTools.ExistsAsync(tools, live, cancellationToken).ConfigureAwait(false))
        {
            if (!session.ReplaceApproved)
            {
                throw new NeedsYouException(
                    "There is a GitLab on this computer that was not there a moment ago. Go back to \"Choose the backup\" and press Check again.");
            }

            report.Working("Removing the GitLab that is on this computer …");
            await RestoreTools.RemoveAsync(tools, live, cancellationToken).ConfigureAwait(false);

            session.RecordChange(
                "Removed the GitLab that was on this computer, with its data, to make room for the backup.",
                "This cannot be taken back. What it held is gone unless it is in a backup.");

            report.Info("The GitLab that was on this computer was removed, as you confirmed.");
        }

        await RestoreTools.CreateFromBackupAsync(tools, live, options, set, report, cancellationToken).ConfigureAwait(false);

        session.RecordChange(
            "Installed GitLab " + options.Version + " as the Docker container \"" + live.Container + "\", with its data in the Docker volumes "
            + string.Join(", ", live.Volumes) + ". The description is in " + live.ComposeFile + ".",
            "docker compose -p " + live.Project + " -f \"" + live.ComposeFile + "\" down   (add -v to delete all of GitLab's data as well)");

        if (!tools.Desktop.StartsAtSignIn)
        {
            tools.Desktop.EnableStartAtSignIn();

            session.RecordChange(
                "Docker Desktop now starts when you sign in to Windows, so GitLab is up whenever you are.",
                "Docker Desktop > Settings > General > untick \"Start Docker Desktop when you sign in to your computer\".");
        }

        return StepResult.Done("GitLab " + options.Version + " is installed with the configuration and secrets from the backup. It is still empty.");
    }
}
