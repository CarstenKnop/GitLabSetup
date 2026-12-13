using System.Globalization;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Wizard;

/// <param name="What">What the application changed.</param>
/// <param name="Undo">How to reverse it by hand.</param>
public sealed record ChangeRecord(string What, string Undo);

/// <summary>What a restore was measured against, and what it measured.</summary>
/// <param name="Expected">What the backup said GitLab held when it was made.</param>
/// <param name="Found">What the restored GitLab holds.</param>
/// <param name="UnreadableSecrets">Encrypted values the restored GitLab cannot read. Zero when the secrets file fits the data.</param>
public sealed record RestoreReport(InstanceCounts Expected, InstanceCounts Found, int UnreadableSecrets);

/// <summary>
/// Everything one run of a job knows: what the person entered and what the steps found
/// out. Steps read from and write to it; nothing here is ever saved to disk.
/// </summary>
public sealed class SetupSession(JobKind job)
{
    public JobKind Job { get; } = job;

    // ----- entered by the person -------------------------------------------------

    /// <summary>The folder for the backups as typed, e.g. \\nas\backup\gitlab.</summary>
    public string ShareInput { get; set; } = string.Empty;

    /// <summary>What the installation is to look like. Filled with defaults by the options step, then edited.</summary>
    public InstallOptions? Options { get; set; }

    public bool RunnerWanted { get; set; } = true;

    public int BackupHour { get; set; } = WizardSettings.DefaultBackupHour;

    public int BackupMinute { get; set; }

    public int KeepDays { get; set; } = WizardSettings.DefaultKeepDays;

    /// <summary>Strangers may not create accounts. On unless the person says otherwise.</summary>
    public bool DisableSignup { get; set; } = true;

    /// <summary>Whether GitLab may send usage statistics to GitLab Inc.</summary>
    public bool ServicePing { get; set; }

    /// <summary>True once the person has read what will change and pressed the button that starts it.</summary>
    public bool ChangesApproved { get; set; }

    /// <summary>What the approval belongs to. An approval never carries over to other choices.</summary>
    public string? ApprovalIsFor { get; set; }

    /// <summary>The person asked for Docker Desktop to be installed.</summary>
    public bool DockerInstallApproved { get; set; }

    /// <summary>Name of the backup chosen for a restore or a test; null means the newest.</summary>
    public string? SelectedBackup { get; set; }

    /// <summary>The name GitLab is to answer to after a restore, when it differs from the one in the backup.</summary>
    public string RestoreHostname { get; set; } = string.Empty;

    /// <summary>The person confirmed that the GitLab already on this computer may be replaced.</summary>
    public bool ReplaceApproved { get; set; }

    // ----- found out by the steps ------------------------------------------------

    public MachineReport? Machine { get; set; }

    public IReadOnlyList<Finding> Findings { get; set; } = [];

    public EngineInfo? Engine { get; set; }

    /// <summary>Docker Desktop is not on this computer; the window offers to install it.</summary>
    public bool DockerMissing { get; set; }

    /// <summary>The validated folder on the share.</summary>
    public string? ShareRoot { get; set; }

    /// <summary>The backups found on the share, newest first.</summary>
    public IReadOnlyList<BackupSet> Backups { get; set; } = [];

    /// <summary>Versions that can be installed, newest first. Empty when the list could not be fetched.</summary>
    public IReadOnlyList<GitLabVersion> Versions { get; set; } = [];

    /// <summary>The version already installed on this computer. The options step does not offer another.</summary>
    public GitLabVersion? InstalledVersion { get; set; }

    /// <summary>What is wrong with the options as they stand, for the window to show beside the inputs.</summary>
    public IReadOnlyList<string> OptionProblems { get; set; } = [];

    /// <summary>
    /// The first password GitLab made up, held only so the window can show it once. Never
    /// logged, never saved, forgotten as soon as it has been changed.
    /// </summary>
    public string? InitialPassword { get; set; }

    /// <summary>The backup a restore or a test works with.</summary>
    public BackupSet? Backup { get; set; }

    /// <summary>A GitLab is already on this computer; a restore would replace it.</summary>
    public bool ExistingInstallation { get; set; }

    /// <summary>The chosen backup is already what this computer's GitLab was restored from; nothing is replaced.</summary>
    public bool AlreadyRestored { get; set; }

    /// <summary>Where the throw-away copy of a restore test answers.</summary>
    public string? TestUrl { get; set; }

    public RestoreReport? Restore { get; set; }

    public BackupOutcome? LastBackup { get; set; }

    /// <summary>The test project and its pipeline, while "Try it with a test project" runs.</summary>
    public TestProjectRun? TestProject { get; set; }

    /// <summary>Things the person should still do or know.</summary>
    public List<string> Reminders { get; } = [];

    /// <summary>What this run changed, for the summary.</summary>
    public List<ChangeRecord> Changes { get; } = [];

    /// <summary>How to take everything back, once the set-up is complete.</summary>
    public IReadOnlyList<UndoItem> Undo { get; set; } = [];

    public InstallOptions RequireOptions() =>
        Options ?? throw new NeedsYouException("The choices for the installation have not been made yet. Run the step \"Address and options\" first.");

    public string RequireShare() =>
        ShareRoot ?? throw new NeedsYouException("The folder for the backups is not known yet. Run the step \"Backup location\" first.");

    public BackupSet RequireBackup() =>
        Backup ?? throw new NeedsYouException("No backup has been chosen yet. Run the step that chooses it first.");

    /// <summary>One line that changes whenever anything the person approves changes.</summary>
    public string PlanFingerprint() => string.Create(CultureInfo.InvariantCulture,
        $"{Options?.Fingerprint()}|{ShareRoot}|runner:{RunnerWanted}|{BackupHour}:{BackupMinute}|keep:{KeepDays}|signup:{DisableSignup}|ping:{ServicePing}");

    public void Approve(string fingerprint)
    {
        ChangesApproved = true;
        ApprovalIsFor = fingerprint;
    }

    public bool IsApprovedFor(string fingerprint) => ChangesApproved && ApprovalIsFor == fingerprint;

    public void RecordChange(string what, string undo)
    {
        if (!Changes.Any(change => change.What == what))
        {
            Changes.Add(new ChangeRecord(what, undo));
        }
    }

    public void Remind(string reminder)
    {
        if (!Reminders.Contains(reminder))
        {
            Reminders.Add(reminder);
        }
    }
}

/// <param name="Title">What is taken back.</param>
/// <param name="Steps">How, one action per line.</param>
public sealed record UndoItem(string Title, IReadOnlyList<string> Steps);
