using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Looks at the result from the outside - does GitLab answer at its address - and puts
/// together what the person should know: what is left to them, and how to take it all back.
/// </summary>
public sealed class FinishStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Finish;

    public string Title => "Check and finish";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var options = session.RequireOptions();
        var address = new Uri(options.ExternalUrl + "/users/sign_in");

        report.Working("Opening " + options.ExternalUrl + " from this computer …");

        var status = await tools.Web.StatusAsync(address, cancellationToken).ConfigureAwait(false);

        if (status is null or >= 500)
        {
            return StepResult.Failed(
                "GitLab is running, but " + options.ExternalUrl + " does not answer from this computer"
                + (status is null ? string.Empty : " (it answered " + StepTools.Number(status.Value) + ")")
                + ". If the name is not this computer's own name, Windows has to know where it leads. Wait a minute and press Try again, "
                + "or go back to \"Address and options\" and use this computer's name.");
        }

        report.Success(options.ExternalUrl + " answers.");

        session.Remind("The NAS is now the only place besides this computer where your work exists. Have the NAS copy the backup folder "
            + "somewhere else as well, for example with Synology Hyper Backup.");
        session.Remind("Keep the backup folder private. It holds the keys that protect everything GitLab stores encrypted.");
        session.Remind("GitLab runs while you are signed in to Windows. Signed out, it is down, and the backup waits for your next sign-in.");
        session.Remind("To reach GitLab from another device, Windows Firewall has to let Docker Desktop accept connections. Windows asks the first time; answer for private networks.");

        if (options.Registry)
        {
            session.Remind("The container registry answers at " + options.RegistryUrl + " without encryption. A computer that pushes images to it has to list "
                + options.RegistryUrl.Replace("http://", string.Empty, StringComparison.Ordinal) + " under \"insecure-registries\" in its Docker settings.");
        }

        session.Undo = UndoGuide.For(tools, options, session.RunnerWanted);

        return StepResult.Done(session.Job == JobKind.Restore
            ? "GitLab is back at " + options.ExternalUrl + " and is backed up to " + session.RequireShare() + " every day."
            : "GitLab answers at " + options.ExternalUrl + " and is backed up to " + session.RequireShare() + " every day.");
    }
}

/// <summary>How to take everything back by hand, whatever this run itself changed.</summary>
public static class UndoGuide
{
    public static IReadOnlyList<UndoItem> For(Toolbox tools, InstallOptions options, bool runner)
    {
        var locations = tools.Locations;
        var live = tools.Live;
        var items = new List<UndoItem>
        {
            new("Stop the nightly backup",
            [
                "Open Task Scheduler and select Task Scheduler Library.",
                "Right-click \"" + ScheduledTask.BackupTaskName + "\" and choose Delete."
            ])
        };

        if (runner)
        {
            items.Add(new UndoItem("Remove the CI runner",
            [
                "Open a terminal as administrator.",
                "Run: \"" + locations.RunnerExecutable + "\" stop",
                "Run: \"" + locations.RunnerExecutable + "\" uninstall",
                "In GitLab, open Admin area > CI/CD > Runners and delete the runner whose name starts with \"GitLab Setup runner\".",
                "Delete the folder " + locations.RunnerFolder + "."
            ]));
        }

        items.Add(new UndoItem("Remove GitLab and all of its data from this computer",
        [
            "Make sure a backup you trust is on the share first.",
            "Run: docker compose -p " + live.Project + " -f \"" + live.ComposeFile + "\" down -v",
            "Run: docker image rm " + options.Image,
            "Delete the folder " + locations.HomeFolder + "."
        ]));

        items.Add(new UndoItem("Stop Docker Desktop from starting at sign-in",
        [
            "Open Docker Desktop > Settings > General.",
            "Untick \"Start Docker Desktop when you sign in to your computer\"."
        ]));

        items.Add(new UndoItem("Remove what this application remembers",
        [
            "Delete the folder " + locations.StateFolder + ". It holds the settings and the logs, and no secrets."
        ]));

        items.Add(new UndoItem("The backups on the share",
        [
            "They are not touched by any of the above. Delete the folder on the NAS yourself when you no longer need them."
        ]));

        return items;
    }
}
