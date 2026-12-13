using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Schedule;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Sets up the nightly backup and proves it works by making one now.
/// <para>
/// The task starts a copy of this application that sits on the local disk, not the one
/// that may be running from a network drive. It runs as the person, while they are signed
/// in, so no password has to be stored for it; when the computer was off at the set time,
/// Windows runs it at the next sign-in.
/// </para>
/// </summary>
public sealed class ScheduleStep(Toolbox tools) : ISetupStep
{
    /// <summary>A backup younger than this counts as "there is one"; the step then does not make another.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromHours(24);

    public string Id => StepIds.Schedule;

    public string Title => "Nightly backup";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var locations = tools.Locations;
        var share = new ShareLayout(session.RequireShare());
        var settings = tools.Settings.Load();
        var machine = session.Machine?.Name ?? tools.Machine.Read(locations.HomeFolder).Name;

        var request = settings.ToBackupRequest(machine)
            ?? throw new NeedsYouException("The choices for the installation have not been saved yet. Run the earlier steps first.");

        // ----- the copy of the application the task starts ---------------------------

        report.Working("Putting a copy of this application in " + locations.InstalledAppFolder + " …");

        if (await AppCopy.EnsureAsync(tools.Files, locations.App, locations.InstalledAppFolder, cancellationToken).ConfigureAwait(false))
        {
            session.RecordChange(
                "Copied this application to " + locations.InstalledAppFolder + ", where the nightly task starts it from.",
                "Delete the folder " + locations.InstalledAppFolder + ".");

            report.Success("A copy of this application is in " + locations.InstalledAppFolder + ".");
        }

        // ----- the task --------------------------------------------------------------

        var wanted = new ScheduledTask(
            ScheduledTask.BackupTaskName, locations.InstalledExecutable, ScheduledTask.BackupSwitch,
            session.BackupHour, session.BackupMinute, tools.Machine.UserId);

        report.Working("Looking for the scheduled task …");

        var existing = await tools.Tasks.FindAsync(wanted.Name, cancellationToken).ConfigureAwait(false);

        if (existing is null || !existing.SameAs(wanted))
        {
            await tools.Tasks.CreateAsync(wanted, cancellationToken).ConfigureAwait(false);

            var readBack = await tools.Tasks.FindAsync(wanted.Name, cancellationToken).ConfigureAwait(false);

            if (readBack is null || !readBack.SameAs(wanted))
            {
                return StepResult.Failed(
                    "Windows accepted the scheduled task, but it is not there as it was asked for. Open Task Scheduler, look for \""
                    + wanted.Name + "\", then press Try again.");
            }

            session.RecordChange(
                "Created the scheduled task \"" + wanted.Name + "\": every day at " + wanted.TimeText + ".",
                "Task Scheduler > Task Scheduler Library > right-click \"" + wanted.Name + "\" > Delete.");

            report.Success("The task \"" + wanted.Name + "\" runs every day at " + wanted.TimeText + ".");
        }
        else
        {
            report.Success("The task \"" + wanted.Name + "\" is in place: every day at " + wanted.TimeText + ".");
        }

        // ----- one backup now, as proof ----------------------------------------------

        var newest = tools.Catalog.Newest(share);

        if (newest?.CreatedUtc is { } created && tools.Timeline.UtcNow - created < Fresh)
        {
            return StepResult.Done("GitLab is backed up every day at " + wanted.TimeText + ". The newest backup on the share is "
                + StepTools.Describe(newest) + ".");
        }

        var outcome = await tools.BackupJob.RunAsync(request, report.Working, cancellationToken).ConfigureAwait(false);

        session.LastBackup = outcome;

        return outcome.Ok
            ? StepResult.Done("GitLab is backed up every day at " + wanted.TimeText + ". " + outcome.Message)
            : StepResult.Failed("The task is in place, but the first backup did not work. " + outcome.Message);
    }
}
