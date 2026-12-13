using GitLabSetup.Core.Local;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.Core.Tests.Fakes;

/// <summary>
/// One computer with everything around it that the steps touch: Docker with a GitLab
/// inside, a local disk, a share, Windows' scheduler and services, and a clock that only
/// moves when something waits.
/// </summary>
public sealed class TestWorld
{
    /// <summary>The made-up share every test and every example in the documentation uses.</summary>
    public const string Share = @"\\nas\backup\gitlab";

    public const string Home = @"C:\GitLab";
    public const string State = @"C:\Profile\GitLabSetup";
    public const string AppFolder = @"D:\Tools\GitLabSetup";
    public const string Executable = "GitLabSetup.exe";

    public TestWorld(string machine = "workshop")
    {
        Locations = new Locations(Home, State, new AppIdentity("1.0.0", "build-7", AppFolder, Executable));

        Files = new FakeFileSystem()
            .Folder(Share)
            .Put(Path.Combine(AppFolder, Executable), "the application")
            .Put(Path.Combine(AppFolder, "GitLabSetup.dll"), "its code")
            .Put(Path.Combine(AppFolder, "runtimes", "native.dll"), "a file in a folder below");

        Files.Room[@"C:\"] = 230L * 1024 * 1024 * 1024;

        Docker = new FakeDocker(Files, Log);
        Desktop = new FakeDockerDesktop(Docker);
        Machine = new FakeMachine(Docker) { Name = machine };
        RunnerDownloads = new FakeRunnerDownloads(Files);
        RunnerService = new FakeRunnerService(Files, Docker, Locations);
        Web = new FakeWebProbe(Docker);

        Tools = new Toolbox(
            Docker, Desktop, Files, Machine, Commands, Versions, RunnerDownloads, RunnerService, Tasks, Web,
            Settings, Timeline, Log, Secrets, Locations);
    }

    public FakeTimeline Timeline { get; } = new();

    /// <summary>The log as it is before any filter: a secret must not even get this far.</summary>
    public RecordingLog Log { get; } = new();

    public SecretRegistry Secrets { get; } = new();

    public MemorySettingsStore Settings { get; } = new();

    public FakeFileSystem Files { get; }

    public FakeDocker Docker { get; }

    public FakeDockerDesktop Desktop { get; }

    public FakeMachine Machine { get; }

    public FakeProcessRunner Commands { get; } = new();

    public FakeVersionCatalog Versions { get; } = new();

    public FakeRunnerDownloads RunnerDownloads { get; }

    public FakeRunnerService RunnerService { get; }

    public FakeScheduledTasks Tasks { get; } = new();

    public FakeWebProbe Web { get; }

    public Locations Locations { get; }

    public Toolbox Tools { get; }

    public ShareLayout Layout => new(Share);

    /// <summary>The data of the real GitLab on this computer.</summary>
    public FakeData GitLab => Docker.Data(Tools.Live.Container);

    /// <summary>A job as the window starts it: a new session filled from the settings, and an engine.</summary>
    public JobRun Start(JobKind job) => new(this, job);

    /// <summary>
    /// The whole set-up with the person doing their part: typing the share, pressing
    /// "Start the setup", changing the first password.
    /// </summary>
    public async Task<JobRun> SetUpAsync(CancellationToken cancellationToken, Action<SetupSession>? choices = null)
    {
        var run = Start(JobKind.Setup);

        run.Session.ShareInput = Share;
        choices?.Invoke(run.Session);

        await run.RunAsync(cancellationToken);

        if (run.State(StepIds.Options) == StepState.NeedsInput)
        {
            run.Session.Approve(run.Session.PlanFingerprint());
            await run.RunAsync(cancellationToken);
        }

        if (run.State(StepIds.SignIn) == StepState.NeedsInput)
        {
            Docker.ChangeRootPassword(Tools.Live.Container);
            await run.RunAsync(cancellationToken);
        }

        return run;
    }

    /// <summary>
    /// A computer on which GitLab was set up, used for a while - three projects, two
    /// users, five CI variables - and backed up two days later.
    /// </summary>
    public static async Task<TestWorld> WithBackupAsync(CancellationToken cancellationToken, string machine = "workshop")
    {
        var world = new TestWorld(machine);
        var setUp = await world.SetUpAsync(cancellationToken);

        if (!setUp.Engine.IsComplete)
        {
            throw new InvalidOperationException("The set-up did not finish:\n" + setUp.Summary);
        }

        world.Work(projects: 3, users: 2, variables: 5);
        world.Timeline.Advance(TimeSpan.FromDays(2));

        await world.BackUpAsync(cancellationToken);

        return world;
    }

    /// <summary>"Back up now", which has to work.</summary>
    public async Task<JobRun> BackUpAsync(CancellationToken cancellationToken)
    {
        var backup = Start(JobKind.Backup);
        await backup.RunAsync(cancellationToken);

        return backup.Engine.IsComplete
            ? backup
            : throw new InvalidOperationException("The backup did not finish:\n" + backup.Summary);
    }

    /// <summary>What the person has put into GitLab since it was installed.</summary>
    public TestWorld Work(int projects, int users, int variables)
    {
        GitLab.Projects = projects;
        GitLab.Users = users;
        GitLab.Variables = variables;

        return this;
    }
}

/// <summary>One job being run, with everything it published on the way.</summary>
public sealed class JobRun
{
    public JobRun(TestWorld world, JobKind job)
    {
        Session = Jobs.NewSession(job, world.Settings.Load());
        Engine = new WizardEngine(Jobs.For(job, world.Tools), Session, world.Log, world.Timeline, world.Secrets);
        Engine.StatusChanged += Statuses.Add;
        Engine.Activity += Activities.Add;
    }

    public SetupSession Session { get; }

    public WizardEngine Engine { get; }

    public List<StepStatus> Statuses { get; } = [];

    public List<StepActivity> Activities { get; } = [];

    /// <summary>Everything the window showed, one line per message.</summary>
    public string Shown => string.Join("\n", Statuses.Select(status => status.Message).Concat(Activities.Select(activity => activity.Message)));

    public Task RunAsync(CancellationToken cancellationToken) => Engine.RunAsync(cancellationToken);

    public Task RerunFromAsync(string stepId, CancellationToken cancellationToken) => Engine.RerunFromAsync(stepId, cancellationToken);

    public StepState State(string stepId) => Engine.StatusOf(stepId).State;

    public string Message(string stepId) => Engine.StatusOf(stepId).Message;

    /// <summary>The steps with where each stands, for a failure message worth reading.</summary>
    public string Summary => string.Join("\n", Engine.Steps.Select(step => step.Id + ": " + State(step.Id) + " - " + Message(step.Id)));
}
