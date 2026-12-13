using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Wizard;

/// <summary>
/// Everything a step may use to look at or change the world. Each member is a seam: the
/// desktop project hands in the real thing, a test hands in a stand-in.
/// </summary>
public sealed record Toolbox(
    IDocker Docker,
    IDockerDesktop Desktop,
    IFileSystem Files,
    IMachine Machine,
    IProcessRunner Commands,
    IVersionCatalog Versions,
    IRunnerDownloads RunnerDownloads,
    IRunnerService RunnerService,
    IScheduledTasks Tasks,
    IWebProbe Web,
    ISettingsStore Settings,
    ITimeline Timeline,
    IAppLog Log,
    SecretRegistry Secrets,
    Locations Locations)
{
    public Deployment Live => Deployment.Live(Locations.HomeFolder);

    public Deployment Test => Deployment.RestoreTest(Locations.HomeFolder);

    public GitLabInstance GitLab(Deployment deployment) => new(Docker, deployment.Container);

    public BackupCatalog Catalog => new(Files);

    public BackupJob BackupJob => new(Docker, Files, Timeline, Log, Locations);
}

/// <summary>Which steps make up which job, in order.</summary>
public static class Jobs
{
    public static IReadOnlyList<ISetupStep> For(JobKind job, Toolbox tools) => job switch
    {
        JobKind.Setup =>
        [
            new MachineStep(tools),
            new DockerStep(tools),
            new ShareStep(tools),
            new OptionsStep(tools),
            new InstallStep(tools),
            new SignInStep(tools),
            new SettingsStep(tools),
            new RunnerStep(tools),
            new ScheduleStep(tools),
            new FinishStep(tools)
        ],
        JobKind.Backup =>
        [
            new BackupStep(tools)
        ],
        JobKind.RestoreTest =>
        [
            new DockerStep(tools),
            new ShareStep(tools),
            new PickStep(tools),
            new TestStartStep(tools),
            new RestoreDataStep(tools),
            new VerifyStep(tools),
            new CleanUpStep(tools)
        ],
        JobKind.Restore =>
        [
            new MachineStep(tools),
            new DockerStep(tools),
            new ShareStep(tools),
            new RestorePlanStep(tools),
            new RestoreInstallStep(tools),
            new RestoreDataStep(tools),
            new VerifyStep(tools),
            new RunnerStep(tools),
            new ScheduleStep(tools),
            new FinishStep(tools)
        ],
        JobKind.TestProject =>
        [
            new TestProjectCreateStep(tools),
            new TestProjectPipelineStep(tools),
            new TestProjectCheckStep(tools)
        ],
        JobKind.RemoveTestProject =>
        [
            new TestProjectRemoveStep(tools)
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(job))
    };

    /// <summary>A new session for the job, filled with what the settings remember.</summary>
    public static SetupSession NewSession(JobKind job, WizardSettings settings) => new(job)
    {
        ShareInput = settings.BackupShare,
        Options = job == JobKind.Setup ? settings.Options : null,
        RunnerWanted = settings.Runner,
        BackupHour = settings.BackupHour,
        BackupMinute = settings.BackupMinute,
        KeepDays = settings.KeepDays,
        DisableSignup = settings.DisableSignup,
        ServicePing = settings.ServicePing
    };

    /// <summary>The deployment a job's restore steps work on: the throw-away copy for a test, the real one otherwise.</summary>
    public static Deployment Target(this Toolbox tools, SetupSession session) =>
        session.Job == JobKind.RestoreTest ? tools.Test : tools.Live;
}
