namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>Chooses the backup a restore test works with, and waits for the person to start it.</summary>
public sealed class PickStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Pick;

    public string Title => "Choose the backup";

    public bool CanSkip => false;

    /// <summary>What pressing "Start the test" approves: a test of this one backup.</summary>
    public static string ApprovalFor(string backupName) => "test:" + backupName;

    public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var set = StepTools.Choose(session);

        if (set is null)
        {
            session.Backup = null;

            return Task.FromResult(StepResult.NeedsInput(session.SelectedBackup is null
                ? "There is no complete backup on the share to test."
                : "The backup " + session.SelectedBackup + " is not on the share any more. Choose another one."));
        }

        session.Backup = set;

        if (!session.IsApprovedFor(ApprovalFor(set.Name)))
        {
            return Task.FromResult(StepResult.NeedsInput(
                "The test restores " + StepTools.Describe(set) + " into a second, throw-away GitLab beside the real one. "
                + "It needs about 6 GB of free memory in Docker and takes 10 to 20 minutes. Press \"Start the test\" when you are ready."));
        }

        _ = tools;

        return Task.FromResult(StepResult.Done("Testing " + StepTools.Describe(set) + "."));
    }
}
