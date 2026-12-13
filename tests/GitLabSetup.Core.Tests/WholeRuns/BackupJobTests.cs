using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.Core.Tests.WholeRuns;

/// <summary>"Back up now" - which is also what the nightly task runs.</summary>
public class BackupJobTests
{
    private readonly TestWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IReadOnlyList<BackupSet> Sets => _world.Tools.Catalog.List(_world.Layout);

    private LastBackup? Noted => LastBackup.Read(_world.Files, _world.Locations.LastBackupFile);

    private async Task<JobRun> BackUpAsync(CancellationToken? cancellationToken = null)
    {
        var run = _world.Start(JobKind.Backup);
        await run.RunAsync(cancellationToken ?? Ct);

        return run;
    }

    [Fact]
    public async Task A_backup_puts_everything_a_restore_needs_into_one_folder()
    {
        await _world.SetUpAsync(Ct);
        _world.Work(projects: 3, users: 2, variables: 5);
        _world.Timeline.Advance(TimeSpan.FromDays(1));

        var moment = _world.Timeline.UtcNow;
        var name = BackupSet.NameFor(moment);
        var id = moment.ToUnixTimeSeconds() + "_" + moment.UtcDateTime.ToString("yyyy_MM_dd", System.Globalization.CultureInfo.InvariantCulture) + "_19.6.1-ee";

        var run = await BackUpAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(2, Sets.Count);

        var set = Sets[0];
        var manifest = set.Manifest!;

        Assert.Equal(name, set.Name);
        Assert.True(set.IsComplete);
        Assert.Equal(id, manifest.BackupId);
        Assert.Equal(moment, manifest.CreatedUtc);
        Assert.Equal((3, 2, 5), (manifest.Projects, manifest.Users, manifest.Variables));
        Assert.Equal("workshop", manifest.Machine);
        Assert.Equal("1.0.0", manifest.AppVersion);
        Assert.True(manifest.Runner);
        Assert.Equal("19.6.2", manifest.RunnerVersion);
        Assert.Equal(_world.Settings.Current.Options, manifest.Options);
        Assert.Equal(
            new[] { id + "_gitlab_backup.tar", "gitlab-config.tar", "runner-config.toml", "docker-compose.yml" },
            manifest.Files.Select(file => file.Name));

        // What the manifest says about each file is true of the copy on the share.
        foreach (var file in manifest.Files)
        {
            var path = Path.Combine(set.Folder, file.Name);

            Assert.Equal(file.Size, _world.Files.FileSize(path));
            Assert.Equal(file.Sha256, await _world.Files.Sha256Async(path, Ct));
        }

        Assert.Equal(_world.Files.Text(_world.Locations.RunnerConfig), _world.Files.Text(Path.Combine(set.Folder, "runner-config.toml")));
        Assert.Equal(_world.Files.Text(_world.Tools.Live.ComposeFile), _world.Files.Text(Path.Combine(set.Folder, "docker-compose.yml")));

        // Nothing is left lying around: not on the local disk, not in the container.
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));
        Assert.Empty(_world.Docker.Containers["gitlab"].Scratch);
        Assert.Equal(new[] { id + "_gitlab_backup.tar" }, _world.GitLab.Archives.Keys);

        // And the person and the overview page are told.
        Assert.Equal("The backup " + name + " is on the share: " + Size.Text(manifest.TotalBytes) + ".", run.Message(StepIds.Backup));
        Assert.Equal(new LastBackup(_world.Timeline.UtcNow, true, run.Message(StepIds.Backup), name), Noted);
        Assert.Equal(TestWorld.Share, run.Session.ShareRoot);
        Assert.Equal(manifest.TotalBytes, run.Session.LastBackup!.Bytes);
    }

    [Fact]
    public async Task The_share_also_gets_the_application_and_a_note_on_how_to_restore()
    {
        await _world.SetUpAsync(Ct);

        var app = _world.Layout.AppFolder;

        Assert.Equal("the application", _world.Files.Text(Path.Combine(app, TestWorld.Executable)));
        Assert.Equal("a file in a folder below", _world.Files.Text(Path.Combine(app, "runtimes", "native.dll")));
        Assert.Equal("1.0.0 build-7", _world.Files.Text(Path.Combine(app, Locations.StampFileName)));

        var note = _world.Files.Text(_world.Layout.ReadMe);

        Assert.Contains("Start app\\GitLabSetup.exe from this folder.", note, StringComparison.Ordinal);
        Assert.Contains("Choose \"Restore onto this computer\".", note, StringComparison.Ordinal);
        Assert.Contains("Keep this folder private.", note, StringComparison.Ordinal);

        // The next backup finds the copy up to date and leaves it alone.
        var before = _world.Files.Snapshot(app);
        _world.Timeline.Advance(TimeSpan.FromDays(1));
        await _world.BackUpAsync(Ct);

        Assert.Equal(before, _world.Files.Snapshot(app));
    }

    [Fact]
    public async Task Without_a_set_up_there_is_nothing_to_back_up()
    {
        var run = await BackUpAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.Backup));
        Assert.StartsWith("GitLab has not been set up with this application on this computer yet", run.Message(StepIds.Backup), StringComparison.Ordinal);
        Assert.Empty(_world.Docker.Commands);
        Assert.Null(Noted);
    }

    // ----- old backups -----------------------------------------------------------

    [Fact]
    public async Task Old_backups_go_only_after_a_new_one_is_safe_and_never_the_newest_three()
    {
        await _world.SetUpAsync(Ct);

        var removed = new List<int>();

        for (var i = 0; i < 4; i++)
        {
            _world.Timeline.Advance(TimeSpan.FromDays(10));
            removed.Add((await _world.BackUpAsync(Ct)).Session.LastBackup!.Removed);
        }

        // Day 0, 10, 20, 30, 40 with 14 days to keep: on day 30 and on day 40 the fourth-newest goes.
        Assert.Equal(new[] { 0, 0, 1, 1 }, removed);
        Assert.Equal(3, Sets.Count);
        Assert.All(Sets, set => Assert.True(set.IsComplete));
        Assert.Equal(TimeSpan.FromDays(20), _world.Timeline.UtcNow - Sets[^1].CreatedUtc!.Value);
        Assert.Contains(_world.Log.Messages(LogLevel.Info), line => line.StartsWith("Removed the old backup ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_folder_that_never_became_a_backup_goes_after_a_day_and_foreign_folders_stay()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromHours(2));

        var backups = _world.Layout.BackupsFolder;
        var young = BackupSet.NameFor(_world.Timeline.UtcNow - TimeSpan.FromHours(1));

        _world.Files.Put(Path.Combine(backups, "20260101-000000", "half.tar"), "half a backup");
        _world.Files.Put(Path.Combine(backups, young, "half.tar"), "being written by another run");
        _world.Files.Put(Path.Combine(backups, "holiday-photos", "beach.jpg"), "not ours");

        var run = await _world.BackUpAsync(Ct);

        Assert.Equal(1, run.Session.LastBackup!.Removed);
        Assert.False(_world.Files.DirectoryExists(Path.Combine(backups, "20260101-000000")));
        Assert.True(_world.Files.FileExists(Path.Combine(backups, young, "half.tar")));
        Assert.True(_world.Files.FileExists(Path.Combine(backups, "holiday-photos", "beach.jpg")));
        Assert.EndsWith("1 old backup(s) were removed.", run.Message(StepIds.Backup), StringComparison.Ordinal);
    }

    // ----- nights on which something is wrong ------------------------------------

    [Fact]
    public async Task A_night_without_the_share_costs_no_older_backup()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(30));
        _world.Files.Unreachable.Add(TestWorld.Share);

        var changes = _world.Docker.Changes.Count;
        var run = await BackUpAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.Backup));
        Assert.StartsWith("The backup folder " + TestWorld.Share + " cannot be reached.", run.Message(StepIds.Backup), StringComparison.Ordinal);
        Assert.Equal(changes, _world.Docker.Changes.Count);
        Assert.False(Noted!.Ok);
        Assert.Null(Noted.SetName);
        Assert.Contains(_world.Log.Messages(LogLevel.Error), line => line.StartsWith("The backup failed: The backup folder", StringComparison.Ordinal));

        _world.Files.Unreachable.Clear();

        Assert.True(Assert.Single(Sets).IsComplete);
    }

    [Fact]
    public async Task A_share_that_is_full_is_noticed_by_reading_the_sizes_back()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(30));
        _world.Files.CutShort["gitlab-config.tar"] = 3;

        var run = await BackUpAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.Backup));
        Assert.StartsWith("The copy of gitlab-config.tar on the share has 3 bytes instead of ", run.Message(StepIds.Backup), StringComparison.Ordinal);
        Assert.EndsWith("The share may be full. Older backups were left alone.", run.Message(StepIds.Backup), StringComparison.Ordinal);

        // What was written is not offered as a backup, and the one from before is still there.
        Assert.Equal(2, Sets.Count);
        Assert.False(Sets[0].IsComplete);
        Assert.Null(Sets[0].Manifest);
        Assert.Equal(Sets[1].Name, _world.Tools.Catalog.Newest(_world.Layout)!.Name);
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));

        // The next good night clears the half backup away.
        _world.Files.CutShort.Clear();
        _world.Timeline.Advance(TimeSpan.FromHours(25));

        var next = await _world.BackUpAsync(Ct);

        Assert.Equal(1, next.Session.LastBackup!.Removed);
        Assert.Equal(2, Sets.Count);
        Assert.All(Sets, set => Assert.True(set.IsComplete));
    }

    [Fact]
    public async Task A_write_error_is_reported_in_plain_words()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(1));
        _world.Files.BeforeCopy = target =>
        {
            if (target.StartsWith(TestWorld.Share, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("There is not enough space on the disk.");
            }
        };

        var run = await BackUpAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.Backup));
        Assert.Equal(
            "A file could not be written or read: There is not enough space on the disk. Check that the share is reachable and has room.",
            run.Message(StepIds.Backup));
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));
        Assert.Equal(1, Sets.Count(set => set.IsComplete));
    }

    [Fact]
    public async Task Docker_or_gitlab_not_being_up_is_said_as_it_is()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(1));

        _world.Docker.NeverHealthy = true;
        _world.Docker.Containers["gitlab"].StartingFor = 5;

        Assert.Equal(
            "GitLab is not ready (Docker says: running, starting). Wait until it has started, then try again.",
            (await BackUpAsync()).Message(StepIds.Backup));

        _world.Docker.EngineRunning = false;

        Assert.Equal(
            "Docker is not running, so GitLab is not running either. Start Docker Desktop and try again.",
            (await BackUpAsync()).Message(StepIds.Backup));

        _world.Docker.EngineRunning = true;
        _world.Docker.Containers.Clear();

        Assert.Equal(
            "There is no GitLab on this computer yet. Run the set-up first.",
            (await BackUpAsync()).Message(StepIds.Backup));

        Assert.True(Assert.Single(Sets).IsComplete);
        Assert.False(Noted!.Ok);
    }

    [Fact]
    public async Task A_backup_gitlab_cannot_write_fails_with_the_reason_in_the_log()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(1));
        _world.Docker.FailingCommands.Add("gitlab-backup create");

        var run = await BackUpAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.Backup));
        Assert.Equal("GitLab could not create the backup. The diagnostic log has the details.", run.Message(StepIds.Backup));
        Assert.Contains(_world.Log.Messages(LogLevel.Error), line => line.Contains("rake aborted!", StringComparison.Ordinal));
        Assert.Single(Sets);
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));
    }

    [Fact]
    public async Task A_backup_is_good_even_when_its_contents_could_not_be_counted()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(1));
        _world.Docker.FailingCommands.Add("gitlab-rails");

        var run = await BackUpAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal((-1, -1, -1), (Sets[0].Manifest!.Projects, Sets[0].Manifest!.Users, Sets[0].Manifest!.Variables));
        Assert.Contains(_world.Log.Messages(LogLevel.Warning), line => line.StartsWith("The contents could not be counted:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_half_way_leaves_no_half_backup_on_the_share()
    {
        await _world.SetUpAsync(Ct);
        _world.Timeline.Advance(TimeSpan.FromDays(1));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        _world.Files.BeforeCopy = target =>
        {
            if (target.StartsWith(TestWorld.Share, StringComparison.OrdinalIgnoreCase))
            {
                stop.Cancel();
                stop.Token.ThrowIfCancellationRequested();
            }
        };

        var run = await BackUpAsync(stop.Token);

        Assert.Equal(StepState.Pending, run.State(StepIds.Backup));
        Assert.Equal("Stopped. Press Continue to carry on from here.", run.Message(StepIds.Backup));
        Assert.True(Assert.Single(Sets).IsComplete);
        Assert.Single(_world.Files.Directories(_world.Layout.BackupsFolder));
        Assert.Empty(_world.Files.Below(_world.Locations.StagingFolder));
    }

    // ----- the copy of the application --------------------------------------------

    [Fact]
    public async Task A_newer_build_replaces_the_copy_and_an_equal_one_is_left_alone()
    {
        var files = new FakeFileSystem()
            .Put(@"D:\Tools\App\GitLabSetup.exe", "new program")
            .Put(@"D:\Tools\App\lib\new.dll", "new library")
            .Put(@"C:\GitLab\app\GitLabSetup.exe", "old program")
            .Put(@"C:\GitLab\app\old.dll", "a file the new build no longer has")
            .Put(@"C:\GitLab\app\build.txt", "1.0.0 build-7");

        var app = new AppIdentity("1.0.0", "build-8", @"D:\Tools\App", "GitLabSetup.exe");

        Assert.True(await AppCopy.EnsureAsync(files, app, @"C:\GitLab\app", Ct));
        Assert.Equal(
            new[] { @"C:\GitLab\app\build.txt", @"C:\GitLab\app\GitLabSetup.exe", @"C:\GitLab\app\lib\new.dll" },
            files.Below(@"C:\GitLab\app"));
        Assert.Equal("new program", files.Text(@"C:\GitLab\app\GitLabSetup.exe"));
        Assert.Equal("1.0.0 build-8", files.Text(@"C:\GitLab\app\build.txt"));

        var changes = files.Changes;

        Assert.False(await AppCopy.EnsureAsync(files, app, @"C:\GitLab\app\", Ct));
        Assert.Equal(changes, files.Changes);
    }

    [Fact]
    public async Task The_application_started_from_its_own_copy_does_not_copy_itself()
    {
        var files = new FakeFileSystem().Put(@"C:\GitLab\app\GitLabSetup.exe", "program");
        var app = new AppIdentity("1.0.0", "build-8", @"C:\GitLab\App\", "GitLabSetup.exe");

        Assert.False(await AppCopy.EnsureAsync(files, app, @"C:\GitLab\app", Ct));
        Assert.Equal(new[] { @"C:\GitLab\app\GitLabSetup.exe" }, files.Below(@"C:\GitLab\app"));
    }

    [Theory]
    [InlineData(-1, "unknown size")]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1023 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(850_000_000, "811 MB")]
    [InlineData(3_650_722_201, "3.4 GB")]
    public void A_size_reads_the_way_a_person_says_it(long bytes, string expected)
    {
        Assert.Equal(expected, Size.Text(bytes));
    }

    [Fact]
    public void What_the_last_run_reported_survives_being_written_and_read()
    {
        var files = new FakeFileSystem();
        var last = new LastBackup(FakeTimeline.Start, false, "The share was off.", null);

        files.WriteAllText(@"C:\State\last-backup.json", last.ToJson());

        Assert.Equal(last, LastBackup.Read(files, @"C:\State\last-backup.json"));
        Assert.Null(LastBackup.Read(files, @"C:\State\nothing.json"));

        files.Put(@"C:\State\last-backup.json", "{ not json");

        Assert.Null(LastBackup.Read(files, @"C:\State\last-backup.json"));
        Assert.Null(LastRestoreTest.Read(files, @"C:\State\last-backup.json"));
    }

    [Fact]
    public async Task Only_a_backup_name_this_application_wrote_reaches_a_command()
    {
        var gitlab = new GitLabInstance(_world.Docker, "gitlab");

        await Assert.ThrowsAsync<ArgumentException>(() => gitlab.CreateBackupAsync("x; rm -rf /", null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => gitlab.MarkRestoredAsync("it's", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => gitlab.CopyBackupOutAsync("../../etc/gitlab", @"C:\x", Ct));

        Assert.Empty(_world.Docker.Commands);
    }
}
