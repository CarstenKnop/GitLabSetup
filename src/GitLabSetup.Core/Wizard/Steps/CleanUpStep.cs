namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>Removes the throw-away GitLab of a restore test, with everything that was restored into it.</summary>
public sealed class CleanUpStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.CleanUp;

    public string Title => "Remove the test copy";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var test = tools.Test;

        report.Working("Removing the test copy and its data …");

        await RestoreTools.RemoveAsync(tools, test, cancellationToken).ConfigureAwait(false);

        if (await RestoreTools.ExistsAsync(tools, test, cancellationToken).ConfigureAwait(false))
        {
            return StepResult.Failed(
                "The test copy could not be removed completely. Remove the container \"" + test.Container + "\" and the volumes "
                + string.Join(", ", test.Volumes) + " in Docker Desktop, or press Try again.");
        }

        tools.Files.DeleteDirectory(test.ComposeFolder);
        session.TestUrl = null;

        return StepResult.Done("The test copy was removed. The real GitLab was never touched.");
    }
}
