using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Gets the person signed in for the first time. GitLab makes up a password for its
/// administrator "root" and keeps it in a file inside the container; the step shows it
/// once and waits until it has been replaced by one of the person's own.
/// <para>
/// The password is never written to the log or the settings. The step can tell that it
/// was changed without knowing the new one: it asks GitLab whether the first one still
/// works.
/// </para>
/// </summary>
public sealed class SignInStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.SignIn;

    public string Title => "First sign-in";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var gitlab = tools.GitLab(tools.Live);

        report.Working("Asking GitLab whether its first password is still in use. This takes up to a minute …");

        if (await gitlab.RootPasswordAsync(cancellationToken).ConfigureAwait(false) == RootPassword.Changed)
        {
            session.InitialPassword = null;

            return StepResult.Done("The administrator \"root\" has a password of your own.");
        }

        var password = await gitlab.InitialPasswordAsync(cancellationToken).ConfigureAwait(false);

        if (password is null)
        {
            return StepResult.Failed(
                "GitLab still uses its first password, but the file it kept it in is gone. Set a new one with "
                + "\"docker exec -it gitlab gitlab-rake gitlab:password:reset[root]\" in a terminal, then press Try again.");
        }

        tools.Secrets.Add(password);
        session.InitialPassword = password;

        return StepResult.NeedsInput(
            "Sign in to GitLab as \"root\" with the password shown below, then set a password of your own under "
            + "Edit profile > Password. Come back and press \"I have changed the password\".");
    }
}
