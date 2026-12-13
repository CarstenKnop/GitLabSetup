using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Sets the two instance settings a private GitLab should start with: nobody can create
/// an account for themselves, and usage statistics are sent or not as the person chose.
/// </summary>
public sealed class SettingsStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Settings;

    public string Title => "Instance settings";

    public bool CanSkip => true;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var gitlab = tools.GitLab(tools.Live);
        var wanted = new InstanceSettings(SignupEnabled: !session.DisableSignup, ServicePingEnabled: session.ServicePing);

        report.Working("Reading GitLab's settings. This takes up to a minute …");

        var current = await gitlab.SettingsAsync(cancellationToken).ConfigureAwait(false);

        if (current == wanted)
        {
            return StepResult.Done(Describe(wanted) + " Nothing was changed.");
        }

        report.Working("Changing GitLab's settings …");

        await gitlab.ApplySettingsAsync(wanted, cancellationToken).ConfigureAwait(false);

        var after = await gitlab.SettingsAsync(cancellationToken).ConfigureAwait(false);

        if (after != wanted)
        {
            return StepResult.Failed(
                "GitLab took the new settings but reports the old ones. Set them by hand in the Admin area under Settings > General, then press Try again.");
        }

        if (current.SignupEnabled != wanted.SignupEnabled)
        {
            session.RecordChange(
                wanted.SignupEnabled ? "Allowed visitors to create an account in GitLab." : "Switched off that visitors can create an account in GitLab.",
                "GitLab > Admin area > Settings > General > Sign-up restrictions.");
        }

        if (current.ServicePingEnabled != wanted.ServicePingEnabled)
        {
            session.RecordChange(
                wanted.ServicePingEnabled ? "Switched on Service Ping (usage statistics sent to GitLab Inc.)." : "Switched off Service Ping (usage statistics sent to GitLab Inc.).",
                "GitLab > Admin area > Settings > Metrics and profiling > Usage statistics.");
        }

        return StepResult.Done(Describe(wanted));
    }

    private static string Describe(InstanceSettings settings) =>
        (settings.SignupEnabled ? "Visitors can create accounts" : "Only you create accounts")
        + (settings.ServicePingEnabled ? "; usage statistics are sent to GitLab Inc." : "; no usage statistics are sent.");
}
