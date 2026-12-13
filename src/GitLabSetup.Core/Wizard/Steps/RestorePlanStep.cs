using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Settles what a restore will do, and is the one place where the person says "go".
/// <para>
/// A restore replaces whatever GitLab is on the computer. When there is one, the person
/// has to say so in so many words - a second, separate confirmation - before anything is
/// removed. When that GitLab already is the chosen backup, restored by an earlier run,
/// nothing is replaced at all.
/// </para>
/// </summary>
public sealed class RestorePlanStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.RestorePlan;

    public string Title => "Choose the backup";

    public bool CanSkip => false;

    /// <summary>
    /// What pressing "Start the restore" approves: this backup, as this GitLab, and whether
    /// something is replaced. Change any of the three and the approval no longer holds.
    /// </summary>
    public static string ApprovalFor(string backupName, InstallOptions options, bool replaces) =>
        "restore:" + backupName + "|" + options.Fingerprint() + "|" + (replaces ? "replace" : "new");

    /// <summary>The installation a restore of this backup produces, answering to the given name.</summary>
    public static InstallOptions OptionsFor(BackupManifest manifest, string hostname) =>
        manifest.Options with { Hostname = hostname.Trim(), LocalOnly = false, Frugal = false };

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var set = StepTools.Choose(session);

        if (set?.Manifest is not { } manifest)
        {
            session.Backup = null;

            return StepResult.NeedsInput(session.SelectedBackup is null
                ? "There is no complete backup on the share to restore."
                : "The backup " + session.SelectedBackup + " is not on the share any more. Choose another one.");
        }

        session.Backup = set;

        var machine = session.Machine?.Name ?? tools.Machine.Read(tools.Locations.HomeFolder).Name;

        if (session.RestoreHostname.Length == 0)
        {
            session.RestoreHostname = DefaultHostname(manifest.Options.Hostname, manifest.Machine, machine);
        }

        var options = OptionsFor(manifest, session.RestoreHostname);

        session.Options = options;
        session.RunnerWanted = manifest.Runner;

        report.Working("Looking at what is on this computer …");

        var live = tools.Live;
        var container = await tools.Docker.ContainerAsync(live.Container, cancellationToken).ConfigureAwait(false);

        session.ExistingInstallation = await RestoreTools.ExistsAsync(tools, live, cancellationToken).ConfigureAwait(false);
        session.AlreadyRestored = container is { IsRunning: true }
            && await tools.GitLab(live).RestoredBackupAsync(cancellationToken).ConfigureAwait(false) == manifest.BackupId;

        if (session.AlreadyRestored)
        {
            Save(session, options);

            return StepResult.Done("The GitLab on this computer was restored from " + StepTools.Describe(set) + " already. Nothing will be replaced.");
        }

        var problems = new List<string>(options.Problems());

        if (problems.Count == 0 && container is not { IsRunning: true })
        {
            problems.AddRange(options.Ports()
                .Where(entry => tools.Machine.PortInUse(entry.Port))
                .Select(entry => "Port " + StepTools.Number(entry.Port) + " for " + entry.Use
                    + " is used by another program on this computer. Close that program, then press Check again."));
        }

        session.OptionProblems = problems;

        if (problems.Count > 0)
        {
            return StepResult.NeedsInput(problems[0]);
        }

        if (session.ExistingInstallation && !session.ReplaceApproved)
        {
            return StepResult.NeedsInput(
                "There is already a GitLab on this computer. A restore removes it, with everything in it, and puts the backup in its place. "
                + "Tick the box below to confirm that this is what you want.");
        }

        if (!session.IsApprovedFor(ApprovalFor(set.Name, options, session.ExistingInstallation)))
        {
            return StepResult.NeedsInput("Read what will happen below. Nothing is changed until you press \"Start the restore\".");
        }

        Save(session, options);

        return StepResult.Done(StepTools.Describe(set)[..1].ToUpperInvariant() + StepTools.Describe(set)[1..]
            + " will be restored as GitLab " + options.Version + " at " + options.ExternalUrl + ".");
    }

    /// <summary>
    /// The name GitLab answers to. When the backup came from another computer and GitLab
    /// was known by that computer's name, the new computer's name takes its place.
    /// </summary>
    internal static string DefaultHostname(string saved, string savedMachine, string thisMachine)
    {
        var here = thisMachine.ToLowerInvariant();

        return string.Equals(saved, savedMachine, StringComparison.OrdinalIgnoreCase)
               && !string.Equals(savedMachine, thisMachine, StringComparison.OrdinalIgnoreCase)
               && InstallOptions.IsHostname(here)
            ? here
            : saved;
    }

    private void Save(SetupSession session, InstallOptions options) =>
        tools.Settings.Remember(settings =>
        {
            settings.Options = options;
            settings.Runner = session.RunnerWanted;
            settings.BackupShare = session.RequireShare();
            settings.BackupHour = session.BackupHour;
            settings.BackupMinute = session.BackupMinute;
            settings.KeepDays = session.KeepDays;
            settings.ApprovedPlan = session.PlanFingerprint();
        });
}
