using System.Text.Json;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.WholeRuns;

/// <summary>The job "Set up GitLab on this computer", from the first look to the summary.</summary>
public class SetupJobTests
{
    private readonly TestWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- the whole run ---------------------------------------------------------

    [Fact]
    public async Task Nothing_is_changed_before_the_person_says_go()
    {
        var before = _world.Files.Snapshot();
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;

        await run.RunAsync(Ct);

        Assert.Equal(StepState.Done, run.State(StepIds.Machine));
        Assert.Equal(StepState.Done, run.State(StepIds.Docker));
        Assert.Equal(StepState.Done, run.State(StepIds.Share));
        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.Equal(StepState.Pending, run.State(StepIds.Install));
        Assert.Contains("Nothing is changed until you press \"Start the setup\"", run.Message(StepIds.Options), StringComparison.Ordinal);

        Assert.Empty(_world.Docker.Changes);
        Assert.Empty(_world.Docker.Commands);
        Assert.Empty(_world.Tasks.Tasks);
        Assert.Equal(0, _world.RunnerService.Prompts);
        Assert.Equal(before, _world.Files.Snapshot());
        Assert.Null(_world.Settings.Current.Options);
        Assert.Empty(run.Session.Changes);
    }

    [Fact]
    public async Task The_choices_are_filled_in_from_what_the_computer_is_like()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;

        await run.RunAsync(Ct);

        var options = run.Session.Options!;

        Assert.Equal("workshop", options.Hostname);
        Assert.Equal("19.6.1-ee.0", options.ImageTag);
        Assert.Equal(8081, options.WebPort);
        Assert.Equal(2222, options.SshPort);
        Assert.True(options.Pages);
        Assert.True(options.Registry);
        Assert.Equal("http://workshop:8081", options.ExternalUrl);
        Assert.True(run.Session.RunnerWanted);
        Assert.Equal(2, run.Session.BackupHour);
        Assert.Equal(14, run.Session.KeepDays);
        Assert.True(run.Session.DisableSignup);
        Assert.False(run.Session.ServicePing);
    }

    [Fact]
    public async Task The_whole_set_up_runs_to_the_end()
    {
        var run = await _world.SetUpAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);

        // GitLab itself.
        var live = _world.Tools.Live;
        var container = _world.Docker.Containers[live.Container];

        Assert.Equal("gitlab/gitlab-ee:19.6.1-ee.0", container.Image);
        Assert.Equal("healthy", container.Health);
        Assert.Equal(new[] { 8081, 2222, 8091, 5050 }, container.Ports);
        Assert.False(container.LocalOnly);
        Assert.Equal(new[] { "gitlab_config", "gitlab_data", "gitlab_logs" }, _world.Docker.Volumes.Keys.Order());
        Assert.Equal(ComposeFile.Render(run.Session.Options!, live), _world.Files.Text(live.ComposeFile));
        Assert.True(_world.Desktop.StartsAtSignIn);

        // The person's part, and the settings of a private instance.
        Assert.True(_world.GitLab.RootPasswordChanged);
        Assert.False(_world.GitLab.SignupEnabled);
        Assert.False(_world.GitLab.ServicePing);

        // The runner.
        var runner = Assert.Single(_world.GitLab.Runners);

        Assert.Equal("GitLab Setup runner on workshop", runner.Key);
        Assert.True(runner.Value.InTouch);
        Assert.Equal(FakeRunnerDownloads.Program("19.6.2"), _world.Files.Text(_world.Locations.RunnerExecutable));
        Assert.Equal(runner.Value.Token, RunnerConfig.TokenIn(_world.Files.Text(_world.Locations.RunnerConfig)));
        Assert.Equal(ServiceState.Running, _world.RunnerService.State);
        Assert.Equal(1, _world.RunnerService.Prompts);

        // The nightly task starts the copy on the local disk.
        var task = Assert.Single(_world.Tasks.Tasks).Value;

        Assert.Equal(ScheduledTask.BackupTaskName, task.Name);
        Assert.Equal(@"C:\GitLab\app\GitLabSetup.exe", task.Command);
        Assert.Equal("--backup", task.Arguments);
        Assert.Equal("02:00", task.TimeText);
        Assert.Equal("WORKSHOP\\builder", task.UserId);
        Assert.Equal("the application", _world.Files.Text(task.Command));
        Assert.Equal("a file in a folder below", _world.Files.Text(@"C:\GitLab\app\runtimes\native.dll"));

        // The first backup is on the share, complete.
        var set = Assert.Single(_world.Tools.Catalog.List(_world.Layout));

        Assert.True(set.IsComplete);
        Assert.Equal(
            new[] { BackupManifest.DataKind, BackupManifest.ConfigKind, BackupManifest.RunnerKind, BackupManifest.ComposeKind },
            set.Manifest!.Files.Select(file => file.Kind));
        Assert.Equal("workshop", set.Manifest.Machine);
        Assert.Equal(run.Session.Options, set.Manifest.Options);
        Assert.True(run.Session.LastBackup!.Ok);
        Assert.True(LastBackup.Read(_world.Files, _world.Locations.LastBackupFile)!.Ok);

        // What the application remembers.
        var settings = _world.Settings.Current;

        Assert.Equal(TestWorld.Share, settings.BackupShare);
        Assert.Equal(run.Session.Options, settings.Options);
        Assert.Equal("19.6.2", settings.RunnerVersion);
        Assert.Equal(run.Session.PlanFingerprint(), settings.ApprovedPlan);

        // What the person is told at the end.
        Assert.Equal("GitLab answers at http://workshop:8081 and is backed up to " + TestWorld.Share + " every day.", run.Message(StepIds.Finish));
        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Installed GitLab 19.6.1", StringComparison.Ordinal));
        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Created the scheduled task", StringComparison.Ordinal));
        Assert.Contains(run.Session.Changes, change => change.What.StartsWith("Installed the Windows service", StringComparison.Ordinal));
        Assert.All(run.Session.Changes, change => Assert.NotEmpty(change.Undo));
        Assert.Contains(run.Session.Undo, item => item.Title == "Remove the CI runner");
        Assert.Contains(run.Session.Reminders, reminder => reminder.Contains("Hyper Backup", StringComparison.Ordinal));
        Assert.Contains(run.Session.Reminders, reminder => reminder.Contains("insecure-registries", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_run_changes_nothing()
    {
        await _world.SetUpAsync(Ct);

        var docker = _world.Docker.Changes.Count;
        var files = _world.Files.Snapshot();
        var settings = JsonSerializer.Serialize(_world.Settings.Current);
        var tasks = _world.Tasks.Created;
        var prompts = _world.RunnerService.Prompts;
        var downloads = _world.RunnerDownloads.Downloads;

        var again = _world.Start(JobKind.Setup);
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(docker, _world.Docker.Changes.Count);
        Assert.Equal(files, _world.Files.Snapshot());
        Assert.Equal(settings, JsonSerializer.Serialize(_world.Settings.Current));
        Assert.Equal(tasks, _world.Tasks.Created);
        Assert.Equal(prompts, _world.RunnerService.Prompts);
        Assert.Equal(downloads, _world.RunnerDownloads.Downloads);
        Assert.Empty(again.Session.Changes);

        Assert.EndsWith("Nothing was changed.", again.Message(StepIds.Install), StringComparison.Ordinal);
        Assert.EndsWith("Nothing was changed.", again.Message(StepIds.Settings), StringComparison.Ordinal);
        Assert.Contains("The newest backup on the share is", again.Message(StepIds.Schedule), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_secret_reaches_the_log_the_settings_or_the_window()
    {
        var run = await _world.SetUpAsync(Ct);
        var again = _world.Start(JobKind.Setup);
        await again.RunAsync(Ct);

        var live = _world.Tools.Live.Container;
        string[] secrets =
        [
            _world.Docker.Config(live).InitialPassword!,
            _world.Docker.Config(live).Secret!,
            _world.GitLab.Runners.Values.Single().Token
        ];

        Assert.NotEmpty(_world.Log.Entries);

        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, _world.Log.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, JsonSerializer.Serialize(_world.Settings.Current), StringComparison.Ordinal);
            Assert.DoesNotContain(secret, run.Shown, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, again.Shown, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, _world.Files.AllText(TestWorld.State), StringComparison.Ordinal);
            Assert.DoesNotContain(secret, string.Join("\n", run.Session.Changes.Select(change => change.What + change.Undo)), StringComparison.Ordinal);
        }

        // On the local disk the runner's token is in the runner's own configuration and
        // nowhere else; the secrets file and the first password are not on it at all.
        var holders = _world.Files.Below(TestWorld.Home)
            .Where(path => secrets.Any(secret => _world.Files.Text(path).Contains(secret, StringComparison.Ordinal)));

        Assert.Equal(new[] { _world.Locations.RunnerConfig }, holders);
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));

        // On the share they are in the two files that exist to carry them.
        var set = _world.Tools.Catalog.Newest(_world.Layout)!;
        var carriers = _world.Files.Below(TestWorld.Share)
            .Where(path => secrets.Any(secret => _world.Files.Text(path).Contains(secret, StringComparison.Ordinal)))
            .Select(path => Path.GetFileName(path)!);

        Assert.Equal(new[] { BackupJob.ConfigFileName, BackupJob.RunnerFileName }, carriers);
        Assert.DoesNotContain(secrets[1], _world.Files.Text(Path.Combine(set.Folder, ShareLayout.ManifestName)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_password_is_shown_once_and_then_forgotten()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);
        run.Session.Approve(run.Session.PlanFingerprint());

        await run.RunAsync(Ct);

        var password = _world.Docker.Config("gitlab").InitialPassword!;

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.SignIn));
        Assert.Equal(password, run.Session.InitialPassword);
        Assert.Equal("It is " + Redactor.Mask + ".", _world.Secrets.Scrub("It is " + password + "."));
        Assert.Equal(StepState.Pending, run.State(StepIds.Settings));

        // Pressing the button without having changed it changes nothing.
        await run.RunAsync(Ct);
        Assert.Equal(StepState.NeedsInput, run.State(StepIds.SignIn));

        _world.Docker.ChangeRootPassword("gitlab");
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Done, run.State(StepIds.SignIn));
        Assert.Null(run.Session.InitialPassword);
        Assert.True(run.Engine.IsComplete, run.Summary);
    }

    [Fact]
    public async Task A_new_container_that_docker_calls_healthy_at_once_is_waited_for_until_gitlab_answers()
    {
        // What the real image does: its own health check has nothing to ask in a new
        // container, so Docker says "healthy" minutes before GitLab is there.
        _world.Docker.StartupLooks = 4;

        var run = await _world.SetUpAsync(Ct);

        var commands = _world.Docker.Commands;
        var firstQuestion = commands.FindIndex(command => command.Contains("gitlab-rails", StringComparison.Ordinal));
        var asked = commands.Take(firstQuestion).Count(command => command.Contains("gitlab-healthcheck", StringComparison.Ordinal));

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.True(asked >= 4, "GitLab was asked a question after only " + asked + " looks at whether it answers.");
    }

    [Fact]
    public async Task Changed_choices_ask_again_and_keep_the_data()
    {
        await _world.SetUpAsync(Ct);
        _world.Work(projects: 3, users: 2, variables: 5);

        var changes = _world.Docker.Changes.Count;
        var again = _world.Start(JobKind.Setup);
        again.Session.Options = again.Session.Options! with { Pages = false };

        await again.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, again.State(StepIds.Options));
        Assert.Equal(changes, _world.Docker.Changes.Count);

        again.Session.Approve(again.Session.PlanFingerprint());
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(new[] { "recreate gitlab" }, _world.Docker.Changes.Skip(changes));
        Assert.Equal(new[] { 8081, 2222, 5050 }, _world.Docker.Containers["gitlab"].Ports);
        Assert.DoesNotContain("pages_external_url", _world.Files.Text(_world.Tools.Live.ComposeFile), StringComparison.Ordinal);
        Assert.Equal(3, _world.GitLab.Projects);
        Assert.False(_world.Settings.Current.Options!.Pages);
    }

    // ----- web processes: found when a restore test ran the computer out of memory ----

    [Fact]
    public async Task A_new_set_up_proposes_two_web_processes()
    {
        var run = await _world.SetUpAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(2, _world.Settings.Current.Options!.WebProcesses);
        Assert.Equal(2, _world.Docker.Containers["gitlab"].WebProcesses);
        Assert.Contains("        puma['worker_processes'] = 2\n", _world.Files.Text(_world.Tools.Live.ComposeFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gitlab_from_before_the_choice_is_left_alone_until_the_person_changes_it()
    {
        // Installed when GitLab decided for itself.
        var first = _world.Start(JobKind.Setup);
        first.Session.ShareInput = TestWorld.Share;

        await first.RunAsync(Ct);

        first.Session.Options = first.Session.Options! with { WebProcesses = 0 };
        first.Session.Approve(first.Session.PlanFingerprint());

        await first.RunAsync(Ct);

        _world.Docker.ChangeRootPassword(_world.Tools.Live.Container);

        await first.RunAsync(Ct);

        Assert.True(first.Engine.IsComplete, first.Summary);
        Assert.DoesNotContain("worker_processes", _world.Files.Text(_world.Tools.Live.ComposeFile), StringComparison.Ordinal);
        Assert.DoesNotContain("web:", _world.Settings.Current.ApprovedPlan!, StringComparison.Ordinal);

        _world.Work(projects: 3, users: 2, variables: 5);

        // A later check asks nothing and changes nothing.
        var changes = _world.Docker.Changes.Count;
        var check = _world.Start(JobKind.Setup);

        await check.RunAsync(Ct);

        Assert.True(check.Engine.IsComplete, check.Summary);
        Assert.Equal(0, check.Session.Options!.WebProcesses);
        Assert.Equal(changes, _world.Docker.Changes.Count);

        // The person asks for two: approved once more, the container is made again, the data stays.
        var again = _world.Start(JobKind.Setup);
        again.Session.Options = again.Session.Options! with { WebProcesses = 2 };

        await again.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, again.State(StepIds.Options));
        Assert.Equal(changes, _world.Docker.Changes.Count);

        again.Session.Approve(again.Session.PlanFingerprint());
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(new[] { "recreate gitlab" }, _world.Docker.Changes.Skip(changes));
        Assert.Equal(2, _world.Docker.Containers["gitlab"].WebProcesses);
        Assert.Equal(3, _world.GitLab.Projects);
        Assert.Equal(2, _world.Settings.Current.Options!.WebProcesses);
    }

    [Fact]
    public async Task One_web_process_is_refused()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;

        await run.RunAsync(Ct);

        run.Session.Options = run.Session.Options! with { WebProcesses = 1 };
        run.Session.Approve(run.Session.PlanFingerprint());

        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.StartsWith("The number of web processes has to be between 2 and 64, or 0 to let GitLab decide.", run.Message(StepIds.Options), StringComparison.Ordinal);
        Assert.Empty(_world.Docker.Containers);
    }

    [Fact]
    public async Task Without_a_runner_nothing_of_a_runner_is_installed()
    {
        var run = await _world.SetUpAsync(Ct, session => session.RunnerWanted = false);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.StartsWith("No CI runner was asked for.", run.Message(StepIds.Runner), StringComparison.Ordinal);
        Assert.Empty(_world.Files.Below(_world.Locations.RunnerFolder));
        Assert.Empty(_world.GitLab.Runners);
        Assert.Equal(0, _world.RunnerService.Prompts);
        Assert.Null(_world.Tools.Catalog.Newest(_world.Layout)!.Manifest!.File(BackupManifest.RunnerKind));
        Assert.False(_world.Tools.Catalog.Newest(_world.Layout)!.Manifest!.Runner);
        Assert.DoesNotContain(run.Session.Undo, item => item.Title == "Remove the CI runner");

        // The nightly task still has its copy of the application.
        Assert.True(_world.Files.FileExists(_world.Locations.InstalledExecutable));
    }

    // ----- this computer and Docker ----------------------------------------------

    [Fact]
    public async Task A_computer_that_is_too_small_is_told_so_before_anything_else()
    {
        _world.Machine.MemoryBytes = 4L * 1024 * 1024 * 1024;
        _world.Machine.Cores = 2;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Machine));
        Assert.StartsWith("GitLab cannot run on this computer as it is.", run.Message(StepIds.Machine), StringComparison.Ordinal);
        Assert.Contains("2 processor cores", run.Message(StepIds.Machine), StringComparison.Ordinal);
        Assert.Contains("4 GB of memory", run.Message(StepIds.Machine), StringComparison.Ordinal);
        Assert.Equal(StepState.Pending, run.State(StepIds.Docker));
    }

    [Fact]
    public async Task Docker_that_is_not_running_is_started_and_waited_for()
    {
        _world.Docker.EngineRunning = false;

        var run = await _world.SetUpAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(1, _world.Desktop.Starts);
        Assert.Equal("Docker 29.1.3 is running.", run.Message(StepIds.Docker));
        Assert.Contains(run.Statuses, status => status.Message.StartsWith("Starting Docker Desktop …", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Docker_that_never_comes_up_ends_the_wait_after_five_minutes()
    {
        _world.Docker.EngineRunning = false;
        _world.Desktop.Works = false;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Docker));
        Assert.StartsWith("Docker Desktop did not start within 5 minutes.", run.Message(StepIds.Docker), StringComparison.Ordinal);
        Assert.InRange(_world.Timeline.Elapsed, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(6));
        Assert.Contains(run.Statuses, status => status.State == StepState.WaitingForYou && status.Message.Contains("its terms", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Docker_that_is_missing_is_installed_only_when_the_person_asks_for_it()
    {
        _world.Docker.Installed = false;
        _world.Docker.EngineRunning = false;
        _world.Desktop.IsInstalled = false;
        _world.Commands.Programs["winget"] = _ =>
        {
            _world.Docker.Installed = true;
            _world.Desktop.IsInstalled = true;
            return new CommandResult(0, ["Successfully installed"]);
        };

        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Docker));
        Assert.True(run.Session.DockerMissing);
        Assert.Empty(_world.Commands.Started);

        run.Session.DockerInstallApproved = true;
        await run.RunAsync(Ct);

        var winget = Assert.Single(_world.Commands.Started);

        Assert.Equal("winget", winget.FileName);
        Assert.Equal(
            new[] { "install", "--exact", "--id", "Docker.DockerDesktop", "--source", "winget", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity" },
            winget.Arguments);
        Assert.Equal(StepState.Done, run.State(StepIds.Docker));
        Assert.False(run.Session.DockerMissing);
        Assert.Equal(1, _world.Desktop.Starts);
    }

    [Fact]
    public async Task Without_winget_the_person_is_sent_to_install_docker_themselves()
    {
        _world.Docker.Installed = false;
        _world.Desktop.IsInstalled = false;

        var run = _world.Start(JobKind.Setup);
        run.Session.DockerInstallApproved = true;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Docker));
        Assert.Contains("winget", run.Message(StepIds.Docker), StringComparison.Ordinal);
        Assert.Contains("docker.com", run.Message(StepIds.Docker), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Docker_installed_a_moment_ago_needs_the_application_to_be_opened_again()
    {
        _world.Docker.Installed = false;

        var run = _world.Start(JobKind.Setup);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Docker));
        Assert.Contains("Close this application and open it again.", run.Message(StepIds.Docker), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Docker_set_to_windows_containers_is_refused()
    {
        _world.Docker.Engine = _world.Docker.Engine with { OsType = "windows" };

        var run = _world.Start(JobKind.Setup);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Docker));
        Assert.Contains("Switch to Linux containers", run.Message(StepIds.Docker), StringComparison.Ordinal);
    }

    // ----- the share -------------------------------------------------------------

    [Theory]
    [InlineData("", "Type the folder on the NAS the backups should go to")]
    [InlineData("   ", "Type the folder on the NAS the backups should go to")]
    [InlineData("backup", "\"backup\" is not a complete path.")]
    [InlineData(@"X:\nowhere", @"The folder X:\nowhere cannot be opened.")]
    public async Task A_share_that_cannot_be_used_is_asked_for_again(string typed, string expected)
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = typed;

        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Share));
        Assert.StartsWith(expected, run.Message(StepIds.Share), StringComparison.Ordinal);
        Assert.Null(run.Session.ShareRoot);
        Assert.Equal(string.Empty, _world.Settings.Current.BackupShare);
    }

    [Fact]
    public async Task A_share_that_is_switched_off_or_read_only_is_explained()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = "\"" + TestWorld.Share + "\\\" ";

        _world.Files.Unreachable.Add(TestWorld.Share);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Share));
        Assert.Contains("Remember my credentials", run.Message(StepIds.Share), StringComparison.Ordinal);

        _world.Files.Unreachable.Clear();
        _world.Files.ReadOnly.Add(TestWorld.Share);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Share));
        Assert.Contains("can be opened but not written to", run.Message(StepIds.Share), StringComparison.Ordinal);

        _world.Files.ReadOnly.Clear();
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Done, run.State(StepIds.Share));
        Assert.Equal(TestWorld.Share, run.Session.ShareRoot);
        Assert.Equal("Backups will go to " + TestWorld.Share + ". It holds no backup yet.", run.Message(StepIds.Share));
        Assert.Empty(_world.Files.Below(TestWorld.Share));
    }

    [Fact]
    public async Task A_folder_on_the_same_disk_is_accepted_with_a_warning()
    {
        _world.Files.Folder(@"C:\Backups");

        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = @"C:\Backups";
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Done, run.State(StepIds.Share));
        Assert.Contains(run.Activities, activity => activity.Level == LogLevel.Warning && activity.Message.Contains("same disk", StringComparison.Ordinal));
    }

    // ----- the choices -----------------------------------------------------------

    [Fact]
    public async Task A_port_that_is_taken_is_avoided_in_the_proposal_and_refused_when_typed()
    {
        _world.Docker.BusyPorts.Add(8081);
        _world.Docker.BusyPorts.Add(2222);

        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);

        Assert.Equal(8929, run.Session.Options!.WebPort);
        Assert.Equal(2223, run.Session.Options.SshPort);
        Assert.Equal("http://workshop:8929", run.Session.Options.ExternalUrl);
        Assert.Empty(run.Session.OptionProblems);

        run.Session.Options = run.Session.Options with { WebPort = 8081 };
        run.Session.Approve(run.Session.PlanFingerprint());
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.Equal(
            new[] { "Port 8081 for the GitLab website is already used by another program on this computer. Choose another number." },
            run.Session.OptionProblems);
        Assert.Empty(_world.Docker.Changes);
    }

    [Fact]
    public async Task Choices_that_make_no_sense_are_all_listed()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        run.Session.Options = new InstallOptions { ImageTag = "latest", Hostname = "my computer", WebPort = 80, SshPort = 80 };
        run.Session.BackupHour = 24;
        run.Session.KeepDays = 0;

        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.Equal(5, run.Session.OptionProblems.Count);
        Assert.EndsWith("(4 more below.)", run.Message(StepIds.Options), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_list_of_versions_the_person_types_one()
    {
        _world.Versions.Versions.Clear();

        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.StartsWith("The list of GitLab versions could not be fetched.", run.Message(StepIds.Options), StringComparison.Ordinal);

        run.Session.Options = run.Session.Options! with { ImageTag = "19.5.4-ee.0" };
        run.Session.Approve(run.Session.PlanFingerprint());
        await run.RunAsync(Ct);

        Assert.Equal("gitlab/gitlab-ee:19.5.4-ee.0", _world.Docker.Containers["gitlab"].Image);
    }

    [Fact]
    public async Task An_approval_does_not_carry_over_to_other_choices()
    {
        var run = _world.Start(JobKind.Setup);
        run.Session.ShareInput = TestWorld.Share;
        await run.RunAsync(Ct);

        run.Session.Approve(run.Session.PlanFingerprint());
        run.Session.KeepDays = 30;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.Options));
        Assert.Empty(_world.Docker.Changes);
    }

    [Fact]
    public async Task The_version_of_an_installed_gitlab_is_not_changed()
    {
        await _world.SetUpAsync(Ct);
        _world.Versions.Versions.Insert(0, new GitLabVersion(19, 7, 0));

        var again = _world.Start(JobKind.Setup);
        again.Session.Options = again.Session.Options! with { ImageTag = "19.7.0-ee.0" };
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal("19.6.1-ee.0", again.Session.Options.ImageTag);
        Assert.Equal(new GitLabVersion(19, 6, 1), again.Session.InstalledVersion);
        Assert.Equal("gitlab/gitlab-ee:19.6.1-ee.0", _world.Docker.Containers["gitlab"].Image);
    }

    // ----- installing ------------------------------------------------------------

    [Fact]
    public async Task A_version_that_does_not_exist_fails_the_download()
    {
        _world.Docker.UnknownImages.Add("gitlab/gitlab-ee:19.6.1-ee.0");

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Install));
        Assert.StartsWith("The image gitlab/gitlab-ee:19.6.1-ee.0 could not be downloaded.", run.Message(StepIds.Install), StringComparison.Ordinal);
        Assert.Contains(_world.Log.Messages(LogLevel.Error), line => line.Contains("manifest unknown", StringComparison.Ordinal));
        Assert.Empty(_world.Docker.Containers);
    }

    [Fact]
    public async Task A_port_taken_in_the_meantime_fails_the_start_with_the_reason()
    {
        var session = new SetupSession(JobKind.Setup)
        {
            Options = new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "workshop" }
        };

        _world.Docker.BusyPorts.Add(5050);

        var result = await new InstallStep(_world.Tools).RunAsync(session, new RecordingReporter(), Ct);

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("a port that another program took in the meantime", result.Message, StringComparison.Ordinal);
        Assert.Contains("port is already allocated", result.Detail, StringComparison.Ordinal);
        Assert.Empty(_world.Docker.Containers);
        Assert.Empty(session.Changes);
    }

    [Fact]
    public async Task A_container_that_keeps_falling_over_is_not_waited_for()
    {
        _world.Docker.FallsOver = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Install));
        Assert.StartsWith("The GitLab container does not stay running.", run.Message(StepIds.Install), StringComparison.Ordinal);
        Assert.Contains(_world.Log.Messages(LogLevel.Error), line => line.Contains("There was an error running gitlab-ctl reconfigure", StringComparison.Ordinal));
        Assert.InRange(_world.Timeline.Elapsed, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_web_server_that_cannot_load_is_reported_after_minutes_not_after_half_an_hour()
    {
        _world.Docker.NeverHealthy = true;
        _world.Docker.ContainerLog = ["Configuring GitLab...", .. Enumerable.Repeat(Parts.RestoreTestPartsTests.CannotLoad, 6), "Puma starting in single mode..."];

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Install));
        Assert.StartsWith(
            "GitLab's web server cannot load and is started again and again (6 times in the recent log), so waiting will not help. "
            + "GitLab says: ArgumentError: Can't reinstall subscriptions.",
            run.Message(StepIds.Install),
            StringComparison.Ordinal);
        Assert.InRange(_world.Timeline.Elapsed, GitLabInstance.LogLookAfter, GitLabInstance.LogLookAfter + TimeSpan.FromMinutes(1));

        // Once is a passing moment of a start, not a reason to give up.
        var world = new TestWorld();
        world.Docker.NeverHealthy = true;
        world.Docker.ContainerLog = ["Configuring GitLab...", Parts.RestoreTestPartsTests.CannotLoad];

        var patient = await world.SetUpAsync(Ct);

        Assert.StartsWith("GitLab did not become ready within 30 minutes.", patient.Message(StepIds.Install), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gitlab_that_takes_too_long_can_be_checked_again_later()
    {
        _world.Docker.NeverHealthy = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Install));
        Assert.StartsWith("GitLab did not become ready within 30 minutes.", run.Message(StepIds.Install), StringComparison.Ordinal);

        var changes = _world.Docker.Changes.Count;
        _world.Docker.NeverHealthy = false;
        await run.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, run.State(StepIds.SignIn));
        Assert.Equal(changes, _world.Docker.Changes.Count);
    }

    [Fact]
    public async Task A_stopped_gitlab_is_started_again()
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.Containers["gitlab"].State = "exited";

        var changes = _world.Docker.Changes.Count;
        var again = _world.Start(JobKind.Setup);
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(new[] { "start gitlab" }, _world.Docker.Changes.Skip(changes));
        Assert.Equal("healthy", _world.Docker.Containers["gitlab"].Health);
    }

    // ----- settings, runner, schedule, finish ------------------------------------

    [Fact]
    public async Task The_instance_settings_follow_the_choices()
    {
        var run = await _world.SetUpAsync(Ct, session =>
        {
            session.DisableSignup = false;
            session.ServicePing = true;
        });

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.True(_world.GitLab.SignupEnabled);
        Assert.True(_world.GitLab.ServicePing);
        Assert.Equal("Visitors can create accounts; usage statistics are sent to GitLab Inc. Nothing was changed.", run.Message(StepIds.Settings));
        Assert.DoesNotContain("settings of gitlab", _world.Docker.Changes);
    }

    [Fact]
    public async Task Answering_no_to_windows_fails_the_runner_step_and_trying_again_carries_on()
    {
        _world.RunnerService.Decline = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Runner));
        Assert.Equal(
            "Windows asked for administrator rights and the answer was No. Nothing was changed. Press Try again when you are ready to answer Yes.",
            run.Message(StepIds.Runner));
        Assert.Equal(StepState.Pending, run.State(StepIds.Schedule));
        Assert.Equal(ServiceState.NotInstalled, _world.RunnerService.State);

        _world.RunnerService.Decline = false;
        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Single(_world.GitLab.Runners);
        Assert.Equal(1, _world.RunnerDownloads.Downloads);
        Assert.Equal(2, _world.RunnerService.Prompts);
    }

    [Fact]
    public async Task A_runner_program_that_does_not_match_its_fingerprint_is_deleted_and_never_started()
    {
        _world.RunnerDownloads.Tampered = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Runner));
        Assert.StartsWith("The downloaded runner program does not match the fingerprint GitLab publishes for it.", run.Message(StepIds.Runner), StringComparison.Ordinal);
        Assert.Empty(_world.Files.Below(_world.Locations.RunnerFolder));
        Assert.Equal(0, _world.RunnerService.Prompts);
        Assert.Empty(_world.GitLab.Runners);
    }

    [Fact]
    public async Task A_runner_gitlab_never_hears_from_is_reported()
    {
        _world.RunnerService.Deaf = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Runner));
        Assert.StartsWith("The runner service is running, but GitLab has not heard from it.", run.Message(StepIds.Runner), StringComparison.Ordinal);

        _world.RunnerService.Deaf = false;
        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(1, _world.RunnerService.Prompts);
    }

    [Fact]
    public async Task A_new_address_gives_the_runner_a_new_configuration_and_restarts_it()
    {
        await _world.SetUpAsync(Ct);

        var token = _world.GitLab.Runners.Values.Single().Token;
        var again = _world.Start(JobKind.Setup);
        again.Session.Options = again.Session.Options! with { WebPort = 8929 };
        await again.RunAsync(Ct);
        again.Session.Approve(again.Session.PlanFingerprint());
        await again.RunAsync(Ct);

        var toml = _world.Files.Text(_world.Locations.RunnerConfig);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal("http://workshop:8929", RunnerConfig.UrlIn(toml));
        Assert.Equal(token, RunnerConfig.TokenIn(toml));
        Assert.Single(_world.GitLab.Runners);
        Assert.Equal(2, _world.RunnerService.Prompts);
        Assert.Contains(again.Session.Changes, change => change.What.StartsWith("Wrote the runner's configuration", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_task_windows_does_not_keep_fails_the_step()
    {
        _world.Tasks.Forgetful = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Schedule));
        Assert.Contains("it is not there as it was asked for", run.Message(StepIds.Schedule), StringComparison.Ordinal);
        Assert.Empty(_world.Tools.Catalog.List(_world.Layout));
    }

    [Fact]
    public async Task Another_time_for_the_backup_replaces_the_task()
    {
        await _world.SetUpAsync(Ct);

        var again = _world.Start(JobKind.Setup);
        again.Session.BackupHour = 23;
        again.Session.BackupMinute = 30;
        await again.RunAsync(Ct);
        again.Session.Approve(again.Session.PlanFingerprint());
        await again.RunAsync(Ct);

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal("23:30", Assert.Single(_world.Tasks.Tasks).Value.TimeText);
        Assert.Equal(2, _world.Tasks.Created);
        Assert.Equal(23, _world.Settings.Current.BackupHour);
    }

    [Fact]
    public async Task A_first_backup_that_fails_fails_the_step_but_leaves_the_task()
    {
        _world.Docker.FailingCommands.Add("gitlab-backup create");

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Schedule));
        Assert.StartsWith("The task is in place, but the first backup did not work. GitLab could not create the backup.", run.Message(StepIds.Schedule), StringComparison.Ordinal);
        Assert.Single(_world.Tasks.Tasks);

        _world.Docker.FailingCommands.Clear();
        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(1, _world.Tasks.Created);
    }

    [Fact]
    public async Task An_address_that_does_not_answer_is_reported_at_the_end()
    {
        _world.Web.Silent = true;

        var run = await _world.SetUpAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(StepIds.Finish));
        Assert.StartsWith("GitLab is running, but http://workshop:8081 does not answer from this computer.", run.Message(StepIds.Finish), StringComparison.Ordinal);
        Assert.Equal(new Uri("http://workshop:8081/users/sign_in"), Assert.Single(_world.Web.Asked));

        _world.Web.Silent = false;
        _world.Web.Always = 502;
        await run.RunAsync(Ct);

        Assert.Contains("(it answered 502)", run.Message(StepIds.Finish), StringComparison.Ordinal);
    }
}
