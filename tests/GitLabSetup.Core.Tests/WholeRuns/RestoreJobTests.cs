using System.Text.Json;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.WholeRuns;

/// <summary>"Restore onto this computer": the reason the backups exist.</summary>
public class RestoreJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A second computer that has never seen GitLab, opening the share the first one wrote to, five days later.</summary>
    private static TestWorld NewComputer(TestWorld old)
    {
        var world = new TestWorld("newbox");

        world.Files.Mirror(old.Files, TestWorld.Share);
        world.Timeline.Advance(TimeSpan.FromDays(5));

        return world;
    }

    /// <summary>Starts the job, types the share and presses "Start the restore" once that is all that is asked.</summary>
    private static async Task<JobRun> RestoreAsync(TestWorld world, Action<SetupSession>? choices = null)
    {
        var run = world.Start(JobKind.Restore);
        run.Session.ShareInput = TestWorld.Share;
        choices?.Invoke(run.Session);

        await run.RunAsync(Ct);

        var session = run.Session;

        if (run.State(StepIds.RestorePlan) == StepState.NeedsInput
            && session is { Backup: { } set, Options: { } options, OptionProblems.Count: 0 }
            && (!session.ExistingInstallation || session.ReplaceApproved))
        {
            session.Approve(RestorePlanStep.ApprovalFor(set.Name, options, session.ExistingInstallation));
            await run.RunAsync(Ct);
        }

        return run;
    }

    [Fact]
    public async Task On_a_new_computer_nothing_is_changed_before_the_person_says_go()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));
        var files = world.Files.Snapshot();

        var run = world.Start(JobKind.Restore);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.Equal("Read what will happen below. Nothing is changed until you press \"Start the restore\".", run.Message(StepIds.RestorePlan));
        Assert.Equal(world.Tools.Catalog.Newest(world.Layout)!.Name, run.Session.Backup!.Name);
        Assert.False(run.Session.ExistingInstallation);
        Assert.Empty(world.Docker.Changes);
        Assert.Equal(files, world.Files.Snapshot());
        Assert.Null(world.Settings.Current.Options);
    }

    [Fact]
    public async Task A_new_computer_gets_the_same_gitlab_back_with_everything_in_it()
    {
        var old = await TestWorld.WithBackupAsync(Ct);
        var world = NewComputer(old);

        var run = await RestoreAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);

        // The same version, with the secrets of the old computer in place before the first start.
        var container = world.Docker.Containers["gitlab"];
        var done = world.Docker.Changes;

        Assert.Equal("gitlab/gitlab-ee:19.6.1-ee.0", container.Image);
        Assert.Equal(old.Docker.Config("gitlab").Secret, world.Docker.Config("gitlab").Secret);
        Assert.True(done.IndexOf("pull gitlab/gitlab-ee:19.6.1-ee.0") < done.IndexOf("extract into gitlab_config"));
        Assert.True(done.IndexOf("extract into gitlab_config") < done.IndexOf("create gitlab"));
        Assert.True(done.IndexOf("create gitlab") < done.FindIndex(change => change.StartsWith("restore ", StringComparison.Ordinal)));

        // Everything that was in it, readable.
        Assert.Equal((3, 2, 5), (world.GitLab.Projects, world.GitLab.Users, world.GitLab.Variables));
        Assert.True(world.GitLab.RootPasswordChanged);
        Assert.False(world.GitLab.SignupEnabled);
        Assert.Equal(new RestoreReport(new(3, 2, 5), new(3, 2, 5), 0), run.Session.Restore);
        Assert.Equal("The backup restores: 3 project(s), 2 user(s), and every encrypted value can be read.", run.Message(StepIds.Verify));
        Assert.DoesNotContain(run.Engine.Steps, step => step.Id == StepIds.SignIn);

        // It answers to the new computer's name, because it answered to the old one's.
        Assert.Equal("newbox", run.Session.RestoreHostname);
        Assert.Equal("http://newbox:8081", container.Url);
        Assert.Equal(new[] { 8081, 2222, 8091, 5050 }, container.Ports);
        Assert.Equal("GitLab is back at http://newbox:8081 and is backed up to " + TestWorld.Share + " every day.", run.Message(StepIds.Finish));

        // A runner of this computer's own, beside the entry of the old one.
        Assert.Equal(new[] { "GitLab Setup runner on newbox", "GitLab Setup runner on workshop" }, world.GitLab.Runners.Keys.Order());
        Assert.True(world.GitLab.Runners["GitLab Setup runner on newbox"].InTouch);
        Assert.False(world.GitLab.Runners["GitLab Setup runner on workshop"].InTouch);
        Assert.Equal("http://newbox:8081", RunnerConfig.UrlIn(world.Files.Text(world.Locations.RunnerConfig)));
        Assert.Equal(ServiceState.Running, world.RunnerService.State);

        // The nightly backup is in place again and has already run once from here.
        var sets = world.Tools.Catalog.List(world.Layout);

        Assert.Equal("02:00", Assert.Single(world.Tasks.Tasks).Value.TimeText);
        Assert.Equal(3, sets.Count);
        Assert.Equal("newbox", sets[0].Manifest!.Machine);
        Assert.Equal("newbox", sets[0].Manifest!.Options.Hostname);
        Assert.Equal("workshop", sets[1].Manifest!.Machine);

        // What the application remembers on the new computer.
        var settings = world.Settings.Current;

        Assert.Equal(TestWorld.Share, settings.BackupShare);
        Assert.Equal(run.Session.Options, settings.Options);
        Assert.True(settings.Runner);
        Assert.Equal("19.6.2", settings.RunnerVersion);

        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Restored the backup of ", StringComparison.Ordinal));
        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Installed GitLab 19.6.1", StringComparison.Ordinal));
        Assert.True(world.Desktop.StartsAtSignIn);
    }

    [Fact]
    public async Task The_secrets_from_the_backup_pass_through_without_staying_anywhere()
    {
        var old = await TestWorld.WithBackupAsync(Ct);
        var world = NewComputer(old);

        var run = await RestoreAsync(world);

        var secret = world.Docker.Config("gitlab").Secret!;
        var password = world.Docker.Config("gitlab").InitialPassword!;
        var token = world.GitLab.Runners["GitLab Setup runner on newbox"].Token;

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Empty(world.Files.Below(world.Locations.StagingFolder));

        foreach (var value in new[] { secret, password, token })
        {
            Assert.DoesNotContain(value, world.Log.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(value, run.Shown, StringComparison.Ordinal);
            Assert.DoesNotContain(value, JsonSerializer.Serialize(world.Settings.Current), StringComparison.Ordinal);
            Assert.DoesNotContain(value, world.Files.AllText(TestWorld.State), StringComparison.Ordinal);
        }

        var holders = world.Files.Below(TestWorld.Home)
            .Where(path => new[] { secret, password, token }.Any(value => world.Files.Text(path).Contains(value, StringComparison.Ordinal)));

        Assert.Equal(new[] { world.Locations.RunnerConfig }, holders);
    }

    [Fact]
    public async Task A_gitlab_that_is_already_there_is_replaced_only_after_a_confirmation_of_its_own()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Work(projects: 9, users: 4, variables: 7);

        var changes = world.Docker.Changes.Count;
        var prompts = world.RunnerService.Prompts;
        var run = await RestoreAsync(world);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.StartsWith("There is already a GitLab on this computer. A restore removes it, with everything in it", run.Message(StepIds.RestorePlan), StringComparison.Ordinal);
        Assert.True(run.Session.ExistingInstallation);
        Assert.Equal(changes, world.Docker.Changes.Count);

        // Pressing "Start the restore" without the tick is not enough.
        run.Session.Approve(RestorePlanStep.ApprovalFor(run.Session.Backup!.Name, run.Session.Options!, replaces: true));
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.Equal(changes, world.Docker.Changes.Count);
        Assert.Equal(9, world.GitLab.Projects);

        // Neither is the tick without the button.
        run.Session.ChangesApproved = false;
        run.Session.ReplaceApproved = true;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.Equal(changes, world.Docker.Changes.Count);

        run.Session.Approve(RestorePlanStep.ApprovalFor(run.Session.Backup!.Name, run.Session.Options!, replaces: true));
        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal((3, 2, 5), (world.GitLab.Projects, world.GitLab.Users, world.GitLab.Variables));
        Assert.Contains("remove volume gitlab_data", world.Docker.Changes.Skip(changes));
        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Removed the GitLab that was on this computer", StringComparison.Ordinal));
        Assert.Equal("http://workshop:8081", world.Docker.Containers["gitlab"].Url);

        // The runner that was already installed finds its GitLab again by itself.
        Assert.Equal(prompts, world.RunnerService.Prompts);
        Assert.True(world.GitLab.Runners["GitLab Setup runner on workshop"].InTouch);
    }

    [Fact]
    public async Task A_second_run_of_the_same_restore_changes_nothing()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));
        var first = await RestoreAsync(world);

        Assert.True(first.Engine.IsComplete, first.Summary);

        world.Work(projects: 4, users: 2, variables: 5);

        var changes = world.Docker.Changes.Count;
        var files = world.Files.Snapshot();
        var settings = JsonSerializer.Serialize(world.Settings.Current);

        // Chosen by name: by now the newest backup on the share is the one made after the restore.
        var again = await RestoreAsync(world, session => session.SelectedBackup = first.Session.Backup!.Name);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.True(again.Session.AlreadyRestored);
        Assert.EndsWith("already. Nothing will be replaced.", again.Message(StepIds.RestorePlan), StringComparison.Ordinal);
        Assert.EndsWith("Nothing was changed.", again.Message(StepIds.RestoreInstall), StringComparison.Ordinal);
        Assert.EndsWith("Nothing was changed.", again.Message(StepIds.RestoreData), StringComparison.Ordinal);
        Assert.Equal(changes, world.Docker.Changes.Count);
        Assert.Equal(files, world.Files.Snapshot());
        Assert.Equal(settings, JsonSerializer.Serialize(world.Settings.Current));
        Assert.Empty(again.Session.Changes);

        // The work done since the restore is still there, and is not held against the backup.
        Assert.Equal(4, world.GitLab.Projects);
        Assert.Equal("GitLab holds 4 project(s), 2 user(s), and every encrypted value can be read.", again.Message(StepIds.Verify));
    }

    [Fact]
    public async Task The_name_gitlab_answers_to_can_be_changed_and_a_bad_one_is_refused()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));

        var bad = await RestoreAsync(world, session => session.RestoreHostname = "my new computer");

        Assert.Equal(StepState.NeedsInput, bad.State(StepIds.RestorePlan));
        Assert.StartsWith("The name may contain letters, digits, dots and hyphens only", bad.Message(StepIds.RestorePlan), StringComparison.Ordinal);
        Assert.Empty(world.Docker.Changes);

        var run = await RestoreAsync(world, session => session.RestoreHostname = "gitlab.example.com");

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal("http://gitlab.example.com:8081", world.Docker.Containers["gitlab"].Url);
        Assert.Equal("gitlab.example.com", world.Settings.Current.Options!.Hostname);
    }

    [Fact]
    public async Task A_port_another_program_uses_is_named_before_anything_is_changed()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));
        world.Docker.BusyPorts.Add(5050);

        var run = await RestoreAsync(world);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.Equal(
            "Port 5050 for the container registry is used by another program on this computer. Close that program, then press Check again.",
            run.Message(StepIds.RestorePlan));
        Assert.Empty(world.Docker.Changes);

        world.Docker.BusyPorts.Clear();
        await run.RunAsync(Ct);

        Assert.Equal("Read what will happen below. Nothing is changed until you press \"Start the restore\".", run.Message(StepIds.RestorePlan));
    }

    [Fact]
    public async Task An_approval_is_for_one_backup_under_one_name()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));
        var sets = world.Tools.Catalog.List(world.Layout);

        var run = world.Start(JobKind.Restore);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);
        run.Session.Approve(RestorePlanStep.ApprovalFor(sets[0].Name, run.Session.Options!, replaces: false));

        run.Session.SelectedBackup = sets[1].Name;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));

        run.Session.SelectedBackup = sets[0].Name;
        run.Session.RestoreHostname = "another-name";
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.RestorePlan));
        Assert.Empty(world.Docker.Changes);
    }

    [Fact]
    public async Task An_older_backup_can_be_restored_instead_of_the_newest()
    {
        var old = await TestWorld.WithBackupAsync(Ct);
        var world = NewComputer(old);
        var oldest = world.Tools.Catalog.List(world.Layout)[^1];

        var run = await RestoreAsync(world, session => session.SelectedBackup = oldest.Name);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal((0, 1, 0), (world.GitLab.Projects, world.GitLab.Users, world.GitLab.Variables));
        Assert.Equal(oldest.Manifest!.BackupId, world.GitLab.RestoredMarker);
    }

    [Fact]
    public async Task A_backup_without_a_runner_brings_no_runner_back()
    {
        var old = new TestWorld();
        await old.SetUpAsync(Ct, session => session.RunnerWanted = false);

        var world = NewComputer(old);
        var run = await RestoreAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.False(run.Session.RunnerWanted);
        Assert.Empty(world.Files.Below(world.Locations.RunnerFolder));
        Assert.Equal(0, world.RunnerService.Prompts);
        Assert.False(world.Settings.Current.Runner);
    }

    [Fact]
    public async Task A_share_without_a_backup_has_nothing_to_restore()
    {
        var world = new TestWorld("newbox");
        var run = await RestoreAsync(world);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Share));
        Assert.Contains("It should contain a folder called \"backups\".", run.Message(StepIds.Share), StringComparison.Ordinal);
        Assert.Equal(StepState.Pending, run.State(StepIds.RestorePlan));
    }

    [Fact]
    public async Task A_restore_that_fails_half_way_can_be_tried_again()
    {
        var world = NewComputer(await TestWorld.WithBackupAsync(Ct));
        world.Docker.FailingCommands.Add("gitlab-backup restore");

        var run = await RestoreAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.RestoreData));
        Assert.Equal(0, world.GitLab.Projects);

        world.Docker.FailingCommands.Clear();
        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(3, world.GitLab.Projects);
        Assert.Single(world.Docker.Changes, change => change == "create gitlab");
    }

    [Theory]
    [InlineData("workshop", "workshop", "newbox", "newbox")]
    [InlineData("WORKSHOP", "workshop", "NewBox", "newbox")]
    [InlineData("workshop", "workshop", "workshop", "workshop")]
    [InlineData("gitlab.example.com", "workshop", "newbox", "gitlab.example.com")]
    [InlineData("localhost", "workshop", "newbox", "localhost")]
    [InlineData("workshop", "workshop", "new box", "workshop")]
    public void The_name_follows_the_computer_only_when_it_was_the_computers_name(string saved, string savedMachine, string thisMachine, string expected)
    {
        Assert.Equal(expected, RestorePlanStep.DefaultHostname(saved, savedMachine, thisMachine));
    }

    [Fact]
    public void A_restore_never_produces_a_copy_that_answers_on_this_computer_only()
    {
        var manifest = new BackupManifest
        {
            BackupId = "1_2026_01_15_19.6.1-ee",
            Options = new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "workshop", LocalOnly = true, Frugal = true, WebProcesses = 4 }
        };

        var options = RestorePlanStep.OptionsFor(manifest, "  newbox ");

        // What the person chose for the real GitLab comes back with it.
        Assert.Equal(4, options.WebProcesses);

        Assert.False(options.LocalOnly);
        Assert.False(options.Frugal);
        Assert.Equal("newbox", options.Hostname);
        Assert.Equal("19.6.1-ee.0", options.ImageTag);
        Assert.NotEqual(
            RestorePlanStep.ApprovalFor("20260115-120000", options, replaces: false),
            RestorePlanStep.ApprovalFor("20260115-120000", options, replaces: true));
    }
}
