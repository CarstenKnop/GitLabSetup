using System.Globalization;
using GitLabSetup.App.ViewModels;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.TestProject;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.App.Services;

/// <summary>What the command line asked for.</summary>
/// <param name="Showcase">The scene to present instead of running anything, or null for normal use.</param>
/// <param name="Backup">True when the nightly task started the application: make a backup, no window.</param>
/// <param name="RunnerFolder">Set when Windows started this copy as administrator to set up the runner service, no window.</param>
public sealed record StartupOptions(string? Showcase, bool Backup = false, string? RunnerFolder = null)
{
    public const string ShowcaseSwitch = "--showcase";

    public bool IsShowcase => Showcase is not null;

    public bool IsHeadless => Backup || RunnerFolder is not null;

    /// <summary><c>--showcase</c> alone presents the overview; <c>--showcase options</c> a particular scene.</summary>
    public static StartupOptions Parse(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var next = index + 1 < arguments.Count ? arguments[index + 1] : string.Empty;

            if (string.Equals(argument, ScheduledTask.BackupSwitch, StringComparison.OrdinalIgnoreCase))
            {
                return new StartupOptions(Showcase: null, Backup: true);
            }

            if (string.Equals(argument, WindowsRunnerService.ElevatedSwitch, StringComparison.OrdinalIgnoreCase) && next.Length > 0)
            {
                return new StartupOptions(Showcase: null, RunnerFolder: next);
            }

            if (string.Equals(argument, ShowcaseSwitch, StringComparison.OrdinalIgnoreCase))
            {
                var scene = next.Trim().ToLowerInvariant();

                return new StartupOptions(ShowcaseDirector.Scenes.Contains(scene) ? scene : ShowcaseDirector.Overview);
            }
        }

        return new StartupOptions(Showcase: null);
    }
}

/// <summary>
/// Stands in for a real step while a scene is presented: it has the step's name and
/// nothing else. Pressing a button in a showcase therefore starts nothing.
/// </summary>
public sealed class ShowcaseStep(ISetupStep real) : ISetupStep
{
    public string Id => real.Id;

    public string Title => real.Title;

    public bool CanSkip => real.CanSkip;

    public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken) =>
        Task.FromResult(StepResult.Done("This is a showcase - nothing was started or changed."));
}

/// <summary>Settings for a showcase: example values, never read from or written to this computer.</summary>
public sealed class ShowcaseSettingsStore : ISettingsStore
{
    public WizardSettings Load() => new()
    {
        HomeFolder = ShowcaseDirector.Home,
        BackupShare = ShowcaseDirector.Share,
        Options = ShowcaseDirector.Options
    };

    public void Save(WizardSettings settings)
    {
        // Nothing is kept.
    }
}

/// <summary>The overview of a showcase: a GitLab that is running and was backed up last night.</summary>
public sealed class ShowcaseOverviewSource(ITimeline timeline) : IOverviewSource
{
    public Task<Overview> ReadAsync(CancellationToken cancellationToken)
    {
        var now = timeline.UtcNow;
        var newest = ShowcaseDirector.Backup(now.AddHours(-9));

        return Task.FromResult(new Overview
        {
            DockerInstalled = true,
            Engine = new EngineInfo("28.5.1", "linux", 16, 16L * 1024 * 1024 * 1024),
            GitLab = new ContainerInfo(ShowcaseDirector.Options.Image, "running", "healthy"),
            Version = ShowcaseDirector.Options.Version,
            Url = ShowcaseDirector.Options.ExternalUrl,
            RunnerWanted = true,
            Runner = ServiceState.Running,
            Task = new ScheduledTask(ScheduledTask.BackupTaskName, "GitLabSetup.exe", ScheduledTask.BackupSwitch, 2, 0, "alex"),
            Share = ShowcaseDirector.Share,
            ShareReachable = true,
            Backups = 14,
            NewestBackup = newest,
            LastRun = new LastBackup(now.AddHours(-9), true, "The backup is on the share.", newest.Name),
            TestProject = true,
            TestProjectPassedUtc = now.AddDays(-20),
            LastTest = new LastRestoreTest(now.AddDays(-6), true, "The backup restores: 12 project(s), 3 user(s), and every encrypted value can be read.", ShowcaseDirector.Backup(now.AddDays(-6)).Name)
        });
    }
}

/// <summary>
/// Puts the window into a prepared state with example data, for screenshots and for a look
/// at the application without installing anything. Nothing here touches Docker, a network,
/// a file or this computer's settings; every name on screen is invented.
/// </summary>
public sealed class ShowcaseDirector(ITimeline timeline)
{
    public const string Overview = "overview";
    public const string Choices = "options";
    public const string Installing = "install";
    public const string SignIn = "signin";
    public const string Finished = "done";
    public const string RestoreTest = "test";
    public const string Restore = "restore";
    public const string TestProject = "project";

    public const string Machine = "workshop";
    public const string Home = @"C:\GitLab";

    // Built from parts: the placeholder is not a path anybody has.
    public static string Share { get; } =@"\\" + "nas" + @"\backup\gitlab";

    public static InstallOptions Options { get; } = new()
    {
        ImageTag = "19.6.1-ee.0",
        Hostname = Machine,
        WebPort = InstallOptions.DefaultWebPort,
        SshPort = InstallOptions.DefaultSshPort,
        PagesPort = InstallOptions.DefaultPagesPort,
        RegistryPort = InstallOptions.DefaultRegistryPort,
        WebProcesses = InstallOptions.DefaultWebProcesses
    };

    public static IReadOnlySet<string> Scenes { get; } =
        new HashSet<string> { Overview, Choices, Installing, SignIn, Finished, RestoreTest, Restore, TestProject };

    public static BackupSet Backup(DateTimeOffset made)
    {
        var name = BackupSet.NameFor(made);

        var manifest = new BackupManifest
        {
            CreatedUtc = made,
            BackupId = "example",
            Options = Options,
            Runner = true,
            RunnerVersion = "19.6.0",
            Machine = Machine,
            AppVersion = Installation.Version,
            Projects = 12,
            Users = 3,
            Variables = 7,
            Files = [new ManifestFile("example_gitlab_backup.tar", BackupManifest.DataKind, 3_650_000_000, new string('0', 64))]
        };

        return new BackupSet(name, Share + @"\backups\" + name, manifest, []);
    }

    public void Present(MainViewModel window, string scene)
    {
        if (scene == Overview)
        {
            window.Overview.Refresh();
            return;
        }

        var kind = scene switch
        {
            RestoreTest => JobKind.RestoreTest,
            Restore => JobKind.Restore,
            TestProject => JobKind.TestProject,
            _ => JobKind.Setup
        };

        var job = window.Open(kind, run: false);
        var session = job.Session;
        var order = job.Steps.Select(step => step.Id).ToList();

        Prepare(session);

        var (current, state, message) = scene switch
        {
            Choices => (StepIds.Options, StepState.NeedsInput, "Check the choices below and read what will happen. Nothing is changed until you press \"Start the setup\"."),
            Installing => (StepIds.Install, StepState.Running, "GitLab is starting. 3 min 20 s so far; this usually takes 3 to 8 minutes …"),
            SignIn => (StepIds.SignIn, StepState.NeedsInput, "Sign in to GitLab as \"root\" with the password shown below, then set a password of your own under Edit profile > Password. Come back and press \"I have changed the password\"."),
            RestoreTest => (StepIds.Verify, StepState.Done, DoneText[StepIds.Verify]),
            Restore => (StepIds.RestorePlan, StepState.NeedsInput, "Read what will happen below. Nothing is changed until you press \"Start the restore\"."),
            TestProject => (StepIds.ProjectCheck, StepState.Done, "It all works: the runner, CI/CD variables, the package registry, the container registry, Pages and releases. Version 1.0.1 of the test project is published."),
            _ => (StepIds.Finish, StepState.Done, "GitLab answers at " + Options.ExternalUrl + " and is backed up to " + Share + " every day.")
        };

        switch (scene)
        {
            case Choices:
                session.ChangesApproved = false;
                session.ApprovalIsFor = null;
                break;

            case SignIn:
                session.InitialPassword = "Example-Only-9fQ2hL7xTmV4";
                break;

            case RestoreTest:
                session.Backup = session.Backups[0];
                session.Restore = new RestoreReport(new InstanceCounts(12, 3, 7), new InstanceCounts(12, 3, 7), 0);
                break;

            case Restore:
                session.Backup = session.Backups[0];
                session.RestoreHostname = Machine;
                break;

            case TestProject:
                Project(session);
                break;

            case Finished:
                Finish(session);
                break;
        }

        var reached = order.IndexOf(current);
        var statuses = new List<StepStatus>();

        for (var index = 0; index < order.Count; index++)
        {
            if (index < reached)
            {
                statuses.Add(new StepStatus(order[index], StepState.Done, DoneText.GetValueOrDefault(order[index], "Done.")));
            }
            else if (index == reached)
            {
                statuses.Add(new StepStatus(current, state, message));
            }
        }

        job.Present(statuses, Activity(scene), running: state == StepState.Running, current);
    }

    private static readonly Dictionary<string, string> DoneText = new()
    {
        [StepIds.Machine] = "This computer can run GitLab.",
        [StepIds.Docker] = "Docker 28.5.1 is running.",
        [StepIds.Share] = "Backups will go to " + Share + ". It holds no backup yet.",
        [StepIds.Options] = "GitLab 19.6.1 will answer at " + Options.ExternalUrl + ".",
        [StepIds.Install] = "GitLab 19.6.1 is running and ready.",
        [StepIds.SignIn] = "The administrator \"root\" has a password of your own.",
        [StepIds.Settings] = "Public sign-up is off, and GitLab sends no usage statistics.",
        [StepIds.Runner] = "GitLab Runner 19.6.0 is installed as a service and in touch with GitLab.",
        [StepIds.Schedule] = "Windows backs GitLab up every day at 02:00. The first backup is on the share: 3.4 GB.",
        [StepIds.Pick] = "Testing the backup of 10 December 2026 at 01:00 UTC (GitLab 19.6.1, 3.4 GB).",
        [StepIds.TestStart] = "A test copy of GitLab 19.6.1 is running at http://localhost:18080. Only this computer can reach it.",
        [StepIds.RestoreData] = "The backup was restored into the test copy.",
        [StepIds.Verify] = "The backup restores: 12 project(s), 3 user(s), and every encrypted value can be read.",
        [StepIds.ProjectCreate] = "The test project is at " + ProjectUrl + ".",
        [StepIds.ProjectPipeline] = "Pipeline 1 passed with all 7 jobs."
    };

    /// <summary>What most scenes have in common: a computer that was looked at, and choices that were made.</summary>
    private void Prepare(SetupSession session)
    {
        var now = timeline.UtcNow;

        session.ShareInput = Share;
        session.ShareRoot = Share;
        session.Options = Options;
        session.Versions =
        [
            new GitLabVersion(19, 6, 1), new GitLabVersion(19, 6, 0), new GitLabVersion(19, 5, 4),
            new GitLabVersion(19, 5, 3), new GitLabVersion(19, 4, 6)
        ];
        session.Backups = [Backup(now.AddHours(-9)), Backup(now.AddHours(-33)), Backup(now.AddHours(-57))];
        session.Approve(session.PlanFingerprint());
    }

    private static void Finish(SetupSession session)
    {
        var live = Deployment.Live(Home);

        session.RecordChange(
            "Installed GitLab 19.6.1 as the Docker container \"" + live.Container + "\", with its data in the Docker volumes " + string.Join(", ", live.Volumes) + ".",
            "docker compose -p " + live.Project + " -f \"" + live.ComposeFile + "\" down   (add -v to delete all of GitLab's data as well)");
        session.RecordChange(
            "Docker Desktop now starts when you sign in to Windows, so GitLab is up whenever you are.",
            "Docker Desktop > Settings > General > untick \"Start Docker Desktop when you sign in to your computer\".");
        session.RecordChange(
            "Switched public sign-up off in GitLab.",
            "GitLab > Admin area > Settings > General > Sign-up restrictions.");
        session.RecordChange(
            "Installed the Windows service \"" + WindowsRunnerService.ServiceName + "\".",
            "In a terminal opened as administrator: \"" + System.IO.Path.Combine(Home, "runner", "gitlab-runner.exe") + "\" stop, then uninstall.");
        session.RecordChange(
            "Created the scheduled task \"" + ScheduledTask.BackupTaskName + "\" (every day at 02:00).",
            "Task Scheduler > Task Scheduler Library > right-click the task > Delete.");

        session.Remind("The NAS is now the only place besides this computer where your work exists. Have the NAS copy the backup folder somewhere else as well, for example with Synology Hyper Backup.");
        session.Remind("Keep the backup folder private. It holds the keys that protect everything GitLab stores encrypted.");
        session.Remind("GitLab runs while you are signed in to Windows. Signed out, it is down, and the backup waits for your next sign-in.");

        session.Undo =
        [
            new UndoItem("Stop the nightly backup",
            [
                "Open Task Scheduler and select Task Scheduler Library.",
                "Right-click \"" + ScheduledTask.BackupTaskName + "\" and choose Delete."
            ]),
            new UndoItem("Remove GitLab and all of its data from this computer",
            [
                "Make sure a backup you trust is on the share first.",
                "Run: docker compose -p " + live.Project + " -f \"" + live.ComposeFile + "\" down -v",
                "Delete the folder " + Home + "."
            ])
        ];
    }

    private static string ProjectUrl => Options.ExternalUrl + "/root/" + TestProjectContent.ProjectPath;

    private static void Project(SetupSession session)
    {
        var site = Options.PagesUrl + "/root/" + TestProjectContent.ProjectPath;

        session.TestProject = new TestProjectRun
        {
            FullPath = "root/" + TestProjectContent.ProjectPath,
            Url = ProjectUrl,
            PassedNumber = 1,
            SiteUrl = site
        };

        session.Remind("The project: " + ProjectUrl);
        session.Remind("Its releases, each with the application as a zip file: " + ProjectUrl + "/-/releases");
        session.Remind("Its packages: " + ProjectUrl + "/-/packages");
        session.Remind("Its site: " + site);
        session.Remind("The project is part of every backup from now on. \"Remove the test project\" on the overview takes it away again.");
    }

    private static List<StepActivity> Activity(string scene)
    {
        var lines = new List<StepActivity>();

        void Add(string step, int second, LogLevel level, string text) =>
            lines.Add(new StepActivity(step, At(second), level, text));

        switch (scene)
        {
            case Installing:
                Add(StepIds.Install, 2, LogLevel.Success, "Wrote the description of the installation to " + Deployment.Live(Home).ComposeFile + ".");
                Add(StepIds.Install, 95, LogLevel.Success, "GitLab 19.6.1 was downloaded.");
                Add(StepIds.Install, 99, LogLevel.Info, "The container \"gitlab\" was started.");
                break;

            case SignIn:
                Add(StepIds.SignIn, 4, LogLevel.Info, "GitLab still uses the password it made up for \"root\".");
                break;

            case RestoreTest:
                Add(StepIds.Verify, 12, LogLevel.Success, "Every encrypted value - CI variables, two-factor secrets, tokens - can be read.");
                Add(StepIds.Verify, 41, LogLevel.Success, "12 project(s), as recorded in the backup.");
                Add(StepIds.Verify, 41, LogLevel.Success, "3 user(s), as recorded in the backup.");
                Add(StepIds.Verify, 41, LogLevel.Success, "7 CI variable(s), as recorded in the backup.");
                break;

            case TestProject:
                Add(StepIds.ProjectCreate, 21, LogLevel.Success, "The project root/" + TestProjectContent.ProjectPath + " was created with " + TestProjectContent.Files.Count.ToString(CultureInfo.InvariantCulture) + " files.");
                Add(StepIds.ProjectPipeline, 70, LogLevel.Success, "The job \"variable\" passed: a job can read a CI/CD variable that GitLab keeps encrypted.");
                Add(StepIds.ProjectPipeline, 150, LogLevel.Success, "The job \"tests\" passed: the runner takes jobs, reaches GitLab and runs them in Docker.");
                Add(StepIds.ProjectPipeline, 230, LogLevel.Success, "The job \"library\" passed: the package registry accepts a NuGet package.");
                Add(StepIds.ProjectPipeline, 330, LogLevel.Success, "The job \"app\" passed: a build can use a package from the registry, and the registry accepts a download.");
                Add(StepIds.ProjectPipeline, 380, LogLevel.Success, "The job \"container\" passed: the container registry accepts an image.");
                Add(StepIds.ProjectPipeline, 380, LogLevel.Success, "The job \"pages\" passed: a site can be published with GitLab Pages.");
                Add(StepIds.ProjectPipeline, 410, LogLevel.Success, "The job \"release\" passed: a version can be put on the Releases page.");
                Add(StepIds.ProjectCheck, 432, LogLevel.Success, "The package registry holds the library " + TestProjectContent.Library + " 1.0.1.");
                Add(StepIds.ProjectCheck, 432, LogLevel.Success, "The package registry holds the application as a download.");
                Add(StepIds.ProjectCheck, 432, LogLevel.Success, "The release v1.0.1 is on the Releases page.");
                Add(StepIds.ProjectCheck, 432, LogLevel.Success, "The container registry holds the image " + TestProjectContent.Image + ":1.0.1.");
                Add(StepIds.ProjectCheck, 436, LogLevel.Success, "The Pages site answers at " + Options.PagesUrl + "/root/" + TestProjectContent.ProjectPath + " and says that the CI/CD variable could be read.");
                break;

            case Finished:
                Add(StepIds.Finish, 3, LogLevel.Success, Options.ExternalUrl + " answers.");
                break;
        }

        return lines;
    }

    /// <summary>A fixed evening, so two showcases of the same scene look the same.</summary>
    private static DateTimeOffset At(int second) =>
        new DateTimeOffset(new DateTime(2026, 12, 10, 20, 32, 0, DateTimeKind.Local)).AddSeconds(second);
}
