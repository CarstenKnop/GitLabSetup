using System.Text.Json;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.WholeRuns;

/// <summary>"Test a restore": the newest backup goes into a throw-away GitLab beside the real one.</summary>
public class RestoreTestJobTests
{
    private const string Copy = "gitlab-restore-test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts the job and presses "Start the test" for whatever backup was proposed.</summary>
    private static async Task<JobRun> TestAsync(TestWorld world, string? backup = null)
    {
        var run = world.Start(JobKind.RestoreTest);
        run.Session.SelectedBackup = backup;

        await run.RunAsync(Ct);

        if (run.State(StepIds.Pick) == StepState.NeedsInput && run.Session.Backup is { } set)
        {
            run.Session.Approve(PickStep.ApprovalFor(set.Name));
            await run.RunAsync(Ct);
        }

        return run;
    }

    private static LastRestoreTest? Noted(TestWorld world) =>
        LastRestoreTest.Read(world.Files, world.Locations.LastRestoreTestFile);

    // ----- found in the first real test: two GitLabs in one Docker ---------------------

    [Fact]
    public async Task The_copy_is_set_to_use_little_memory_and_the_real_gitlab_is_not()
    {
        // A backup that fails its check leaves the copy standing, so it can be looked at.
        var world = new TestWorld();
        await world.SetUpAsync(Ct);
        world.Work(projects: 3, users: 2, variables: 5);
        world.GitLab.EncryptedWith = FakeDocker.Seal("the secrets file of some other GitLab");
        world.Timeline.Advance(TimeSpan.FromDays(2));
        await world.BackUpAsync(Ct);

        var run = await TestAsync(world);
        var copy = world.Docker.Containers[Copy];

        Assert.True(copy.Frugal, run.Summary);
        Assert.Contains("        puma['worker_processes'] = 2\n        sidekiq['concurrency'] = 5\n        prometheus_monitoring['enable'] = false\n", copy.Compose, StringComparison.Ordinal);
        Assert.DoesNotContain("puma['worker_processes'] = 0", copy.Compose, StringComparison.Ordinal);
        Assert.False(world.Docker.Containers["gitlab"].Frugal);
        Assert.DoesNotContain("sidekiq[", world.Docker.Containers["gitlab"].Compose, StringComparison.Ordinal);
        Assert.DoesNotContain("prometheus_monitoring", world.Docker.Containers["gitlab"].Compose, StringComparison.Ordinal);
        Assert.Contains("of memory free; the test copy needs about 6.0 GB", run.Shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_room_for_a_second_gitlab_the_test_says_so_and_starts_nothing()
    {
        var world = await TestWorld.WithBackupAsync(Ct);

        // 16 GB in all, 4 for the real GitLab with its two web processes, 8 for other containers: 4 are left.
        world.Docker.OtherMemoryInUse = 8L * 1024 * 1024 * 1024;

        var changes = world.Docker.Changes.Count;
        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.TestStart));
        Assert.Contains("not enough free memory in Docker", run.Message(StepIds.TestStart), StringComparison.Ordinal);
        Assert.Contains("Docker has 16.0 GB for containers, 12.0 GB of it are in use, and the test copy needs about 6.0 GB", run.Message(StepIds.TestStart), StringComparison.Ordinal);
        Assert.Contains(".wslconfig", run.Message(StepIds.TestStart), StringComparison.Ordinal);
        Assert.DoesNotContain(Copy, world.Docker.Containers.Keys);
        Assert.Equal(changes, world.Docker.Changes.Count);

        // Room is made: the same run goes on.
        world.Docker.OtherMemoryInUse = 1L * 1024 * 1024 * 1024;

        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
    }

    [Fact]
    public async Task When_docker_does_not_say_how_much_memory_is_in_use_the_test_goes_ahead()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Docker.OtherMemoryInUse = null;

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
    }

    [Fact]
    public async Task Waiting_for_gitlab_goes_on_while_docker_is_too_busy_to_answer()
    {
        var world = new TestWorld();
        await world.SetUpAsync(Ct);

        var gitlab = world.Tools.GitLab(world.Tools.Live);
        var ticks = 0;

        world.Docker.BusyLooks = 4;

        await gitlab.WaitUntilHealthyAsync(world.Timeline, _ => ticks++, TimeSpan.FromMinutes(30), Ct);

        Assert.Equal(0, world.Docker.BusyLooks);
        Assert.Equal(4, ticks);

        // Outside a wait, a question Docker does not answer is still a failure - with a sentence.
        world.Docker.BusyLooks = 1;

        var failure = await Assert.ThrowsAsync<CommandTimeoutException>(() => gitlab.StateAsync(Ct));

        Assert.Equal("docker", failure.Program);
        Assert.IsAssignableFrom<TimeoutException>(failure);
    }

    [Fact]
    public async Task What_the_restore_program_prints_is_explained_and_not_poured_into_the_log()
    {
        var world = await TestWorld.WithBackupAsync(Ct);

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Contains("printed 4 line(s) like \"ERROR: must be owner of extension …\". They are expected", run.Shown, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Activities, activity => activity.Level == LogLevel.Warning && activity.StepId == StepIds.RestoreData);

        // The lines that say what happened are in the log; the statements and the refusals are not.
        Assert.Contains("Restoring database ... done", world.Log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE", world.Log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("must be owner of extension pg_trgm", world.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_of_the_restore_program_that_is_not_one_of_the_expected_ones_is_shown()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Docker.RestoreError = "relation \"projects\" does not exist";

        var run = await TestAsync(world);

        Assert.Contains(run.Activities, activity =>
            activity.Level == LogLevel.Warning
            && activity.StepId == StepIds.RestoreData
            && activity.Message.Contains("reported 1 error(s)", StringComparison.Ordinal)
            && activity.Message.Contains("relation \"projects\" does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_is_started_before_the_person_says_so()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var changes = world.Docker.Changes.Count;
        var files = world.Files.Snapshot();

        var run = world.Start(JobKind.RestoreTest);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Pick));
        Assert.Contains("into a second, throw-away GitLab beside the real one", run.Message(StepIds.Pick), StringComparison.Ordinal);
        Assert.Contains("GitLab 19.6.1", run.Message(StepIds.Pick), StringComparison.Ordinal);
        Assert.Equal(world.Tools.Catalog.Newest(world.Layout)!.Name, run.Session.Backup!.Name);
        Assert.Equal(changes, world.Docker.Changes.Count);
        Assert.Equal(files, world.Files.Snapshot());
    }

    [Fact]
    public async Task A_good_backup_passes_and_the_real_gitlab_is_never_touched()
    {
        var world = await TestWorld.WithBackupAsync(Ct);

        var live = JsonSerializer.Serialize(world.GitLab);
        var share = world.Files.Snapshot(TestWorld.Share);
        var changes = world.Docker.Changes.Count;
        var commands = world.Docker.Commands.Count;
        var newest = world.Tools.Catalog.Newest(world.Layout)!;

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal("A test copy of GitLab 19.6.1 is running at http://localhost:18080, reachable from this computer only.", run.Message(StepIds.TestStart));
        Assert.Equal("The backup restores: 3 project(s), 2 user(s), and every encrypted value can be read.", run.Message(StepIds.Verify));
        Assert.Equal("The test copy was removed. The real GitLab was never touched.", run.Message(StepIds.CleanUp));
        Assert.Equal(new RestoreReport(new(3, 2, 5), new(3, 2, 5), 0), run.Session.Restore);

        // The secrets are in place before GitLab starts for the first time.
        var done = world.Docker.Changes.Skip(changes).ToList();

        Assert.True(done.IndexOf("extract into gitlab_restore_test_config") < done.IndexOf("create " + Copy));
        Assert.Contains("restore " + newest.Manifest!.BackupId + " into " + Copy, done);

        // Everything that was changed or run was the copy.
        Assert.All(done, change => Assert.Matches("restore[-_]test", change));
        Assert.All(world.Docker.Commands.Skip(commands), command => Assert.StartsWith(Copy + ": ", command, StringComparison.Ordinal));
        Assert.Equal(live, JsonSerializer.Serialize(world.GitLab));
        Assert.Equal("healthy", world.Docker.Containers["gitlab"].Health);
        Assert.Equal(share, world.Files.Snapshot(TestWorld.Share));

        // And nothing of the copy is left.
        Assert.Equal(new[] { "gitlab" }, world.Docker.Containers.Keys);
        Assert.Equal(new[] { "gitlab_config", "gitlab_data", "gitlab_logs" }, world.Docker.Volumes.Keys.Order());
        Assert.Empty(world.Files.Below(world.Tools.Test.ComposeFolder));
        Assert.Empty(world.Files.Below(world.Locations.StagingFolder));
        Assert.Null(run.Session.TestUrl);

        Assert.Equal(new LastRestoreTest(world.Timeline.UtcNow, true, run.Message(StepIds.Verify), newest.Name), Noted(world)! with { WhenUtc = world.Timeline.UtcNow });
        Assert.Empty(run.Session.Changes);
    }

    [Fact]
    public async Task A_backup_whose_secrets_do_not_fit_its_data_fails_and_the_copy_stays_to_look_at()
    {
        var world = new TestWorld();
        await world.SetUpAsync(Ct);
        world.Work(projects: 3, users: 2, variables: 5);
        world.GitLab.EncryptedWith = FakeDocker.Seal("the secrets file of some other GitLab");
        world.Timeline.Advance(TimeSpan.FromDays(2));
        await world.BackUpAsync(Ct);

        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.Verify));
        Assert.Equal(
            "5 encrypted value(s) cannot be read: the secrets file does not belong to this data. "
            + "The test copy is still running at http://localhost:18080 so you can look. Start the test again to remove it.",
            run.Message(StepIds.Verify));
        Assert.Equal(StepState.Pending, run.State(StepIds.CleanUp));
        Assert.Equal(5, run.Session.Restore!.UnreadableSecrets);
        Assert.False(Noted(world)!.Ok);

        // The copy answers on this computer only, on ports of its own, without Pages or registry.
        var copy = world.Docker.Containers[Copy];

        Assert.True(copy.LocalOnly);
        Assert.Equal(new[] { 18080, 18022 }, copy.Ports);
        Assert.Equal(world.Docker.Containers["gitlab"].Image, copy.Image);
        Assert.DoesNotContain("pages_external_url", copy.Compose, StringComparison.Ordinal);
        Assert.DoesNotContain("registry_external_url", copy.Compose, StringComparison.Ordinal);

        // Starting the test again clears the old copy away first.
        var again = await TestAsync(world);

        Assert.Contains(again.Activities, activity => activity.Message == "An earlier test copy was removed first.");
        Assert.Equal(StepState.Failed, again.State(StepIds.Verify));
    }

    [Fact]
    public async Task A_damaged_configuration_archive_is_found_before_anything_is_started()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var set = world.Tools.Catalog.Newest(world.Layout)!;
        var path = Path.Combine(set.Folder, BackupJob.ConfigFileName);

        world.Files.Put(path, world.Files.Text(path)[..^1] + "~");

        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.TestStart));
        Assert.Equal(
            "The file gitlab-config.tar in backup " + set.Name + " is not what was written when the backup was made. It is damaged; choose another backup.",
            run.Message(StepIds.TestStart));
        Assert.DoesNotContain(Copy, world.Docker.Containers.Keys);
        Assert.Empty(world.Files.Below(world.Locations.StagingFolder));
    }

    [Fact]
    public async Task A_damaged_data_archive_is_found_before_it_is_restored()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var set = world.Tools.Catalog.Newest(world.Layout)!;
        var path = Path.Combine(set.Folder, set.Manifest!.File(BackupManifest.DataKind)!.Name);

        world.Files.Put(path, world.Files.Text(path)[..^1] + "~");

        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.RestoreData));
        Assert.Contains("It is damaged; choose another backup.", run.Message(StepIds.RestoreData), StringComparison.Ordinal);
        Assert.DoesNotContain(world.Docker.Changes, change => change.StartsWith("restore ", StringComparison.Ordinal));
        Assert.Empty(world.Files.Below(world.Locations.StagingFolder));
    }

    [Fact]
    public async Task A_backup_with_a_file_missing_is_not_offered()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var newest = world.Tools.Catalog.Newest(world.Layout)!;

        world.Files.DeleteFile(Path.Combine(newest.Folder, BackupJob.ConfigFileName));

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.NotEqual(newest.Name, run.Session.Backup!.Name);
        Assert.Contains(run.Activities, activity => activity.Message.StartsWith("1 folder(s) hold a backup that never finished or is damaged", StringComparison.Ordinal));

        // It was the backup made during the set-up, before there was any work in GitLab.
        Assert.Equal("The backup restores: 0 project(s), 1 user(s), and every encrypted value can be read.", run.Message(StepIds.Verify));
    }

    [Fact]
    public async Task What_the_restored_gitlab_holds_is_compared_with_what_the_backup_recorded()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var set = world.Tools.Catalog.Newest(world.Layout)!;
        var path = Path.Combine(set.Folder, ShareLayout.ManifestName);

        world.Files.Put(path, world.Files.Text(path).Replace("\"Projects\": 3", "\"Projects\": 4", StringComparison.Ordinal));

        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.Verify));
        Assert.StartsWith("The backup recorded 4 project(s); the restored GitLab has 3.", run.Message(StepIds.Verify), StringComparison.Ordinal);
        Assert.Contains(run.Activities, activity => activity.Message == "2 user(s), as recorded in the backup.");
        Assert.False(Noted(world)!.Ok);
    }

    [Fact]
    public async Task An_older_backup_can_be_chosen_and_one_that_is_gone_is_said_to_be_gone()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var oldest = world.Tools.Catalog.List(world.Layout)[^1];

        var run = await TestAsync(world, oldest.Name);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(oldest.Name, Noted(world)!.SetName);
        Assert.StartsWith("The backup restores: 0 project(s)", run.Message(StepIds.Verify), StringComparison.Ordinal);

        var gone = await TestAsync(world, "20200101-000000");

        Assert.Equal(StepState.NeedsInput, gone.State(StepIds.Pick));
        Assert.Equal("The backup 20200101-000000 is not on the share any more. Choose another one.", gone.Message(StepIds.Pick));
        Assert.Null(gone.Session.Backup);
    }

    [Fact]
    public async Task An_approval_is_for_one_backup_and_no_other()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var sets = world.Tools.Catalog.List(world.Layout);
        var changes = world.Docker.Changes.Count;

        var run = world.Start(JobKind.RestoreTest);
        await run.RunAsync(Ct);
        run.Session.Approve(PickStep.ApprovalFor(sets[0].Name));
        run.Session.SelectedBackup = sets[1].Name;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Pick));
        Assert.Equal(sets[1].Name, run.Session.Backup!.Name);
        Assert.Equal(changes, world.Docker.Changes.Count);
    }

    [Fact]
    public async Task Ports_that_are_taken_are_stepped_over()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Docker.BusyPorts.Add(18080);
        world.Docker.BusyPorts.Add(18022);
        world.Docker.BusyPorts.Add(18023);

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Contains("http://localhost:18081", run.Message(StepIds.TestStart), StringComparison.Ordinal);
        Assert.Contains("create " + Copy, world.Docker.Changes);
    }

    [Fact]
    public async Task A_share_without_a_backup_has_nothing_to_test()
    {
        var world = new TestWorld();
        var written = world.Files.Changes;
        var run = world.Start(JobKind.RestoreTest);
        run.Session.ShareInput = TestWorld.Share;

        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Share));
        Assert.StartsWith("There is no complete backup in " + TestWorld.Share + ".", run.Message(StepIds.Share), StringComparison.Ordinal);

        // A test never writes to the share, not even to try it out.
        Assert.Equal(written, world.Files.Changes);
    }

    [Fact]
    public async Task What_gitlabs_own_check_complains_about_is_shown_without_failing_the_test()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Docker.CheckProblems.Add("Init script up-to-date? ... no");

        var run = await TestAsync(world);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Contains(run.Activities, activity =>
            activity.Level == LogLevel.Warning && activity.Message == "GitLab's own check reports: Init script up-to-date? ... no");
    }

    [Fact]
    public async Task A_restore_gitlab_refuses_fails_the_step_with_the_reason_in_the_log()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        world.Docker.FailingCommands.Add("gitlab-backup restore");

        var run = await TestAsync(world);

        Assert.Equal(StepState.Failed, run.State(StepIds.RestoreData));
        Assert.Equal("GitLab could not restore the backup. The diagnostic log has the details.", run.Message(StepIds.RestoreData));
        Assert.Contains(world.Log.Messages(LogLevel.Error), line => line.Contains("rake aborted!", StringComparison.Ordinal));
        Assert.Empty(world.Files.Below(world.Locations.StagingFolder));
        Assert.Null(Noted(world));
    }

    [Fact]
    public async Task The_archive_is_handed_to_gitlab_and_the_database_is_stopped_before_the_restore()
    {
        var world = await TestWorld.WithBackupAsync(Ct);
        var commands = world.Docker.Commands.Count;

        var run = await TestAsync(world);
        var id = run.Session.Backup!.Manifest!.BackupId;
        var all = world.Docker.Commands.Skip(commands).Select(command => command[(Copy.Length + 2)..]).ToList();

        // Between the steps the application asks whether GitLab answers, as often as it takes.
        var ran = all.Where(command => !command.Contains("gitlab-healthcheck", StringComparison.Ordinal)).ToList();
        Assert.Contains(all, command => command.StartsWith("sh -c test -f /opt/gitlab/etc/gitlab-healthcheck-rc && ", StringComparison.Ordinal));
        var archive = "/var/opt/gitlab/backups/" + id + "_gitlab_backup.tar";

        Assert.Equal(
            new[]
            {
                "cat /var/opt/gitlab/.gitlab-setup-restored",
                "chown git:git " + archive,
                "gitlab-ctl stop puma",
                "gitlab-ctl stop sidekiq",
                "gitlab-backup restore BACKUP=" + id + " force=yes",
                "sh -c printf '%s' '" + id + "' > /var/opt/gitlab/.gitlab-setup-restored",
                "gitlab-psql -c SET statement_timeout = 0; ANALYZE;",
                "rm -f " + archive,
                "gitlab-rake gitlab:doctor:secrets",
                "gitlab-rails runner …",
                "gitlab-rake gitlab:check SANITIZE=true"
            },
            ran);
    }
}
