using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.Wizard;

/// <summary>The first page: how things stand, and which steps make up which job.</summary>
public class OverviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Overview> ReadAsync(TestWorld world) => new OverviewProbe(world.Tools).ReadAsync(Ct);

    [Fact]
    public async Task On_a_computer_that_has_not_seen_the_application_there_is_nothing_yet()
    {
        var world = new TestWorld();
        var changes = world.Files.Changes;

        var overview = await ReadAsync(world);

        Assert.True(overview.DockerInstalled);
        Assert.NotNull(overview.Engine);
        Assert.Null(overview.GitLab);
        Assert.Null(overview.Version);
        Assert.Null(overview.Url);
        Assert.False(overview.IsSetUp);
        Assert.False(overview.RunnerWanted);
        Assert.Equal(ServiceState.NotInstalled, overview.Runner);
        Assert.Null(overview.Task);
        Assert.Equal(string.Empty, overview.Share);
        Assert.False(overview.ShareReachable);
        Assert.Equal(0, overview.Backups);
        Assert.Null(overview.NewestBackup);
        Assert.Null(overview.BackupAge(world.Timeline.UtcNow));
        Assert.Null(overview.LastRun);
        Assert.Null(overview.LastTest);
        Assert.False(overview.TestCopyPresent);

        // Looking changes nothing.
        Assert.Empty(world.Docker.Changes);
        Assert.Equal(changes, world.Files.Changes);
    }

    [Fact]
    public async Task After_the_set_up_everything_is_found_as_it_is()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Timeline.Advance(TimeSpan.FromHours(7));

        var docker = world.Docker.Changes.Count;
        var files = world.Files.Snapshot();
        var overview = await ReadAsync(world);

        Assert.True(overview.IsSetUp);
        Assert.False(overview.IsUnfinished);
        Assert.True(overview.GitLab!.IsHealthy);
        Assert.Equal(new GitLabVersion(19, 6, 1), overview.Version);
        Assert.Equal("http://workshop:8081", overview.Url);
        Assert.True(overview.RunnerWanted);
        Assert.Equal(ServiceState.Running, overview.Runner);
        Assert.Equal("02:00", overview.Task!.TimeText);
        Assert.Equal(ScheduledTask.BackupTaskName, overview.Task.Name);
        Assert.Equal(TestWorld.Share, overview.Share);
        Assert.True(overview.ShareReachable);
        Assert.Equal(2, overview.Backups);
        Assert.Equal(world.Tools.Catalog.Newest(world.Layout)!.Name, overview.NewestBackup!.Name);
        Assert.Equal(TimeSpan.FromHours(7), overview.BackupAge(world.Timeline.UtcNow));
        Assert.True(overview.LastRun!.Ok);
        Assert.Equal(overview.NewestBackup.Name, overview.LastRun.SetName);
        Assert.Null(overview.LastTest);
        Assert.False(overview.TestCopyPresent);

        Assert.Equal(docker, world.Docker.Changes.Count);
        Assert.Equal(files, world.Files.Snapshot());
    }

    [Fact]
    public void Without_docker_the_saved_choices_say_whether_gitlab_was_set_up()
    {
        var engine = new EngineInfo("29.1.3", "linux", 24, 16L * 1024 * 1024 * 1024);

        Assert.True(new Overview { Url = "http://workshop:8081" }.IsSetUp);
        Assert.False(new Overview().IsSetUp);

        // Docker runs and shows no GitLab: then there is none, whatever was saved.
        Assert.False(new Overview { Url = "http://workshop:8081", Engine = engine }.IsSetUp);
    }

    [Fact]
    public void A_set_up_that_stopped_before_its_first_backup_counts_as_unfinished()
    {
        var stopped = new Overview { GitLab = new ContainerInfo("gitlab/gitlab-ee:19.6.1-ee.0", "running", "healthy"), Url = "http://workshop:8081" };

        Assert.True(stopped.IsSetUp);
        Assert.True(stopped.IsUnfinished);
        Assert.False((stopped with { Backups = 1 }).IsUnfinished);
        Assert.False((stopped with { LastRun = new LastBackup(DateTimeOffset.UnixEpoch, false, "The share could not be reached.", null) }).IsUnfinished);
        Assert.False(new Overview().IsUnfinished);
    }

    [Fact]
    public async Task A_share_that_is_switched_off_and_a_docker_that_is_not_running_are_shown_as_that()
    {
        var world = await TestWorld.WithBackupAsync(Ct);

        world.Files.Unreachable.Add(TestWorld.Share);
        world.Docker.EngineRunning = false;

        var overview = await ReadAsync(world);

        Assert.True(overview.DockerInstalled);
        Assert.Null(overview.Engine);
        Assert.Null(overview.GitLab);

        // A GitLab that is switched off is still the one that was set up here: the jobs
        // offered are the ones for it, not a new set-up.
        Assert.True(overview.IsSetUp);
        Assert.False(overview.IsUnfinished);

        // What is known without Docker and without the share is still told.
        Assert.Equal(new GitLabVersion(19, 6, 1), overview.Version);
        Assert.Equal("http://workshop:8081", overview.Url);
        Assert.Equal(TestWorld.Share, overview.Share);
        Assert.False(overview.ShareReachable);
        Assert.Equal(0, overview.Backups);
        Assert.True(overview.LastRun!.Ok);
        Assert.NotNull(overview.Task);
    }

    [Fact]
    public async Task Docker_counts_as_installed_when_either_the_program_or_docker_desktop_is_found()
    {
        var world = new TestWorld();

        world.Docker.Installed = false;
        world.Docker.EngineRunning = false;

        // Installed a moment ago: the program is not on the path of this application yet.
        Assert.True((await ReadAsync(world)).DockerInstalled);

        world.Desktop.IsInstalled = false;

        var overview = await ReadAsync(world);

        Assert.False(overview.DockerInstalled);
        Assert.Null(overview.Engine);
    }

    [Fact]
    public async Task A_test_copy_that_was_left_to_look_at_and_the_result_of_the_test_are_shown()
    {
        var world = new TestWorld();
        await world.SetUpAsync(Ct);
        world.Work(projects: 1, users: 1, variables: 2);
        world.GitLab.EncryptedWith = FakeDocker.Seal("another secrets file");
        world.Timeline.Advance(TimeSpan.FromDays(1));
        await world.BackUpAsync(Ct);

        var test = world.Start(JobKind.RestoreTest);
        await test.RunAsync(Ct);
        test.Session.Approve(PickStep.ApprovalFor(test.Session.Backup!.Name));
        await test.RunAsync(Ct);

        var overview = await ReadAsync(world);

        Assert.True(overview.TestCopyPresent);
        Assert.False(overview.LastTest!.Ok);
        Assert.Equal(test.Session.Backup.Name, overview.LastTest.SetName);
        Assert.True(overview.GitLab!.IsHealthy);
    }

    // ----- the jobs --------------------------------------------------------------

    [Fact]
    public void Each_job_is_its_own_list_of_steps_in_order()
    {
        var tools = new TestWorld().Tools;

        static string[] Ids(IReadOnlyList<ISetupStep> steps) => [.. steps.Select(step => step.Id)];

        Assert.Equal(
            new[]
            {
                StepIds.Machine, StepIds.Docker, StepIds.Share, StepIds.Options, StepIds.Install,
                StepIds.SignIn, StepIds.Settings, StepIds.Runner, StepIds.Schedule, StepIds.Finish
            },
            Ids(Jobs.For(JobKind.Setup, tools)));
        Assert.Equal(new[] { StepIds.Backup }, Ids(Jobs.For(JobKind.Backup, tools)));
        Assert.Equal(
            new[]
            {
                StepIds.Docker, StepIds.Share, StepIds.Pick, StepIds.TestStart, StepIds.RestoreData, StepIds.Verify, StepIds.CleanUp
            },
            Ids(Jobs.For(JobKind.RestoreTest, tools)));
        Assert.Equal(
            new[]
            {
                StepIds.Machine, StepIds.Docker, StepIds.Share, StepIds.RestorePlan, StepIds.RestoreInstall,
                StepIds.RestoreData, StepIds.Verify, StepIds.Runner, StepIds.Schedule, StepIds.Finish
            },
            Ids(Jobs.For(JobKind.Restore, tools)));

        foreach (var job in Enum.GetValues<JobKind>())
        {
            var steps = Jobs.For(job, tools);

            Assert.Equal(steps.Count, steps.Select(step => step.Id).Distinct().Count());
            Assert.All(steps, step => Assert.NotEmpty(step.Title));

            // Only what GitLab runs without can be skipped: its settings and the runner.
            Assert.All(steps, step => Assert.Equal(step.Id is StepIds.Settings or StepIds.Runner, step.CanSkip));
        }
    }

    [Fact]
    public void A_new_session_starts_from_what_the_settings_remember()
    {
        var options = new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "workshop" };
        var settings = new WizardSettings
        {
            BackupShare = TestWorld.Share,
            Options = options,
            Runner = false,
            BackupHour = 23,
            BackupMinute = 30,
            KeepDays = 30,
            DisableSignup = false,
            ServicePing = true
        };

        var setup = Jobs.NewSession(JobKind.Setup, settings);

        Assert.Equal(JobKind.Setup, setup.Job);
        Assert.Equal(TestWorld.Share, setup.ShareInput);
        Assert.Equal(options, setup.Options);
        Assert.False(setup.RunnerWanted);
        Assert.Equal((23, 30, 30), (setup.BackupHour, setup.BackupMinute, setup.KeepDays));
        Assert.False(setup.DisableSignup);
        Assert.True(setup.ServicePing);

        // Nothing is approved by having been approved before.
        Assert.False(setup.ChangesApproved);
        Assert.False(setup.ReplaceApproved);
        Assert.False(setup.DockerInstallApproved);

        // A restore takes its choices from the backup, not from this computer.
        Assert.Null(Jobs.NewSession(JobKind.Restore, settings).Options);
        Assert.Null(Jobs.NewSession(JobKind.RestoreTest, settings).Options);
    }

    [Fact]
    public void Only_a_test_works_on_the_throw_away_copy()
    {
        var tools = new TestWorld().Tools;

        Assert.Equal(tools.Test, tools.Target(new SetupSession(JobKind.RestoreTest)));
        Assert.Equal(tools.Live, tools.Target(new SetupSession(JobKind.Restore)));
        Assert.Equal(tools.Live, tools.Target(new SetupSession(JobKind.Setup)));
        Assert.Equal(tools.Live, tools.Target(new SetupSession(JobKind.Backup)));
        Assert.NotEqual(tools.Live.Container, tools.Test.Container);
    }
}
