using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Runner;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Installs the official GitLab Runner on this computer as a Windows service, so CI
/// pipelines have something to run on.
/// <para>
/// The program is downloaded from GitLab and compared with the fingerprint GitLab
/// publishes for it before it is ever started. The runner's token is asked of GitLab
/// inside the container and written straight into the runner's configuration; it is not
/// shown, logged or saved anywhere else.
/// </para>
/// </summary>
public sealed class RunnerStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Runner;

    public string Title => "CI runner";

    public bool CanSkip => true;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (!session.RunnerWanted)
        {
            return StepResult.Done("No CI runner was asked for. Tick it under \"Address and options\" if you want one later.");
        }

        var options = session.RequireOptions();
        var locations = tools.Locations;
        var gitlab = tools.GitLab(tools.Live);
        var description = RunnerConfig.Description(session.Machine?.Name ?? tools.Machine.Read(locations.HomeFolder).Name);
        var changed = false;

        // ----- the program ---------------------------------------------------------

        report.Working("Looking for the runner program …");

        var installed = await tools.RunnerService.InstalledVersionAsync(cancellationToken).ConfigureAwait(false);

        if (installed is null)
        {
            var version = await tools.RunnerDownloads.VersionForAsync(
                options.Version ?? throw new NeedsYouException("The version of GitLab is not known. Run \"Address and options\" first."),
                cancellationToken).ConfigureAwait(false);

            await DownloadAsync(version, report, cancellationToken).ConfigureAwait(false);

            installed = version;
            changed = true;

            session.RecordChange(
                "Downloaded GitLab Runner " + version + " to " + locations.RunnerFolder + ".",
                "Delete the folder " + locations.RunnerFolder + " after removing the service.");
        }
        else
        {
            report.Success("GitLab Runner " + installed + " is in " + locations.RunnerFolder + ".");
        }

        tools.Settings.Remember(settings => settings.RunnerVersion = installed);

        // ----- its configuration ----------------------------------------------------

        var existing = tools.Files.FileExists(locations.RunnerConfig) ? tools.Files.ReadAllText(locations.RunnerConfig) : null;
        var token = existing is null ? null : RunnerConfig.TokenIn(existing);

        tools.Secrets.Add(token);

        if (token is null || RunnerConfig.UrlIn(existing!) != options.ExternalUrl)
        {
            report.Working("Registering the runner with GitLab. This takes up to a minute …");

            var registration = await gitlab.EnsureRunnerAsync(description, cancellationToken).ConfigureAwait(false);

            tools.Secrets.Add(registration.Token);
            tools.Files.WriteAllText(locations.RunnerConfig, RunnerConfig.Render(description, registration.Token, options));
            changed = true;

            session.RecordChange(
                registration.Created
                    ? "Registered a runner called \"" + description + "\" in GitLab and wrote its configuration to " + locations.RunnerConfig + "."
                    : "Wrote the runner's configuration to " + locations.RunnerConfig + ".",
                "GitLab > Admin area > CI/CD > Runners > delete \"" + description + "\".");

            report.Success(registration.Created ? "GitLab knows the runner as \"" + description + "\"." : "The runner's configuration was written again.");
        }

        // ----- the service ----------------------------------------------------------

        var state = await tools.RunnerService.StateAsync(cancellationToken).ConfigureAwait(false);

        if (state != ServiceState.Running || changed)
        {
            // Windows starts the administrator copy of this application from the local
            // disk: a program on a network drive is out of reach for an administrator.
            if (await AppCopy.EnsureAsync(tools.Files, locations.App, locations.InstalledAppFolder, cancellationToken).ConfigureAwait(false))
            {
                session.RecordChange(
                    "Copied this application to " + locations.InstalledAppFolder + ", where the nightly task starts it from.",
                    "Delete the folder " + locations.InstalledAppFolder + ".");
            }

            report.Waiting(state == ServiceState.NotInstalled
                ? "Windows is asking for administrator rights to install the runner as a service. Answer Yes to continue."
                : "Windows is asking for administrator rights to start the runner service again. Answer Yes to continue.");

            if (!await tools.RunnerService.InstallAndStartAsync(cancellationToken).ConfigureAwait(false))
            {
                return StepResult.Failed(
                    "The runner service could not be installed or started. The log file of this application has the reason. Press Try again after putting it right.");
            }

            if (state == ServiceState.NotInstalled)
            {
                session.RecordChange(
                    "Installed the Windows service \"" + WindowsRunnerService.ServiceName + "\".",
                    "In a terminal opened as administrator: \"" + locations.RunnerExecutable + "\" stop, then \"" + locations.RunnerExecutable + "\" uninstall.");
            }

            report.Success("The runner service is running.");
        }

        // ----- does GitLab hear from it ---------------------------------------------

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            report.Working("Waiting for the runner to report to GitLab (attempt " + StepTools.Number(attempt) + " of 4) …");

            if (await gitlab.RunnerOnlineAsync(description, cancellationToken).ConfigureAwait(false))
            {
                session.Remind("CI jobs run in Linux containers on this computer and can use Docker on it. Run pipelines of your own projects only.");

                return StepResult.Done("GitLab Runner " + installed + " is installed as a service and in touch with GitLab.");
            }

            await tools.Timeline.DelayAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }

        return StepResult.Failed(
            "The runner service is running, but GitLab has not heard from it. Open Event Viewer > Windows Logs > Application "
            + "and look for entries from gitlab-runner, or wait a minute and press Try again.");
    }

    private async Task DownloadAsync(string version, IStepReporter report, CancellationToken cancellationToken)
    {
        var locations = tools.Locations;
        var partial = locations.RunnerExecutable + ".download";

        report.Working("Fetching the published fingerprint of GitLab Runner " + version + " …");
        var expected = await tools.RunnerDownloads.ChecksumAsync(version, cancellationToken).ConfigureAwait(false);

        tools.Files.CreateDirectory(locations.RunnerFolder);

        try
        {
            await tools.RunnerDownloads.DownloadAsync(version, partial,
                (done, total) => report.Working("Downloading GitLab Runner " + version + ": " + Size.Text(done)
                    + (total is null ? string.Empty : " of " + Size.Text(total.Value)) + " …"),
                cancellationToken).ConfigureAwait(false);

            var actual = await tools.Files.Sha256Async(partial, cancellationToken).ConfigureAwait(false);

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new RunnerDownloadException(
                    "The downloaded runner program does not match the fingerprint GitLab publishes for it. It was deleted and not started. Try again; "
                    + "if it happens twice, do not install it.");
            }

            tools.Files.MoveFile(partial, locations.RunnerExecutable);
        }
        finally
        {
            tools.Files.DeleteFile(partial);
        }

        report.Success("GitLab Runner " + version + " was downloaded and matches the published fingerprint.");
    }
}
