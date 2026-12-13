namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// "Back up now": the very same code the nightly task runs, with its progress shown in
/// the window instead of only written to the log.
/// </summary>
public sealed class BackupStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Backup;

    public string Title => "Back up now";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var machine = tools.Machine.Read(tools.Locations.HomeFolder).Name;
        var request = tools.Settings.Load().ToBackupRequest(machine);

        if (request is null)
        {
            return StepResult.Failed(
                "GitLab has not been set up with this application on this computer yet, so there is nothing to back up. "
                + "Go back to the overview and choose \"Set up GitLab on this computer\".");
        }

        var outcome = await tools.BackupJob.RunAsync(request, report.Working, cancellationToken).ConfigureAwait(false);

        session.LastBackup = outcome;
        session.ShareRoot = request.ShareRoot;

        return outcome.Ok ? StepResult.Done(outcome.Message) : StepResult.Failed(outcome.Message);
    }
}
