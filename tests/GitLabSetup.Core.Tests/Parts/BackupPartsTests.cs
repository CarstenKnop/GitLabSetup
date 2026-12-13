using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Tests.Fakes;

namespace GitLabSetup.Core.Tests.Parts;

/// <summary>The manifest, reading the share, and which backups may go.</summary>
public class BackupPartsTests
{
    private static readonly DateTimeOffset Now = FakeTimeline.Start;
    private static readonly ShareLayout Share = new(TestWorld.Share);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BackupSet Set(double daysOld, bool complete = true, bool manifest = true)
    {
        var created = Now - TimeSpan.FromDays(daysOld);
        var name = BackupSet.NameFor(created);

        return new BackupSet(
            name,
            Share.SetFolder(name),
            manifest ? new BackupManifest { BackupId = "1_2026_01_01_19.6.1-ee", CreatedUtc = created } : null,
            complete ? [] : ["gitlab-config.tar"]);
    }

    private static double[] AgesOf(IEnumerable<BackupSet> sets) =>
        [.. sets.Select(set => Math.Round((Now - set.CreatedUtc!.Value).TotalDays, 2))];

    // ----- which backups may go --------------------------------------------------

    [Fact]
    public void Backups_older_than_the_days_to_keep_go()
    {
        var remove = Retention.ToRemove([Set(1), Set(2), Set(3), Set(13.9), Set(14.1), Set(40)], Now, keepDays: 14);

        Assert.Equal(new[] { 14.1, 40 }, AgesOf(remove));
    }

    [Fact]
    public void The_newest_three_stay_however_old_they_are()
    {
        // A computer that was switched off for two months comes back.
        var remove = Retention.ToRemove([Set(60), Set(61), Set(62), Set(63), Set(64)], Now, keepDays: 14);

        Assert.Equal(new[] { 63.0, 64 }, AgesOf(remove));
        Assert.Empty(Retention.ToRemove([Set(300), Set(400), Set(500)], Now, keepDays: 1));
    }

    [Fact]
    public void The_order_the_list_arrives_in_does_not_matter()
    {
        var remove = Retention.ToRemove([Set(40), Set(1), Set(30), Set(3), Set(2)], Now, keepDays: 14);

        Assert.Equal(new[] { 30.0, 40 }, AgesOf(remove));
    }

    [Fact]
    public void A_backup_that_never_finished_goes_after_a_day_and_does_not_count_as_one_to_keep()
    {
        var sets = new[]
        {
            Set(0.1, manifest: false), Set(2, manifest: false), Set(3, complete: false),
            Set(20), Set(30), Set(40), Set(50)
        };

        var remove = Retention.ToRemove(sets, Now, keepDays: 14);

        Assert.Equal(new[] { 2.0, 3, 50 }, AgesOf(remove));
    }

    [Fact]
    public void Fewer_days_than_one_are_read_as_one()
    {
        var remove = Retention.ToRemove([Set(0.1), Set(0.2), Set(0.3), Set(0.5), Set(1.5)], Now, keepDays: 0);

        Assert.Equal(new[] { 1.5 }, AgesOf(remove));
    }

    // ----- names and the manifest ------------------------------------------------

    [Fact]
    public void A_backup_folder_is_named_after_the_moment_in_utc()
    {
        var moment = new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.FromHours(1));

        Assert.Equal("20261210-020000", BackupSet.NameFor(moment));
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero), BackupSet.TimeFromName("20261210-020000"));
        Assert.Null(BackupSet.TimeFromName("holiday-photos"));
        Assert.Null(BackupSet.TimeFromName("20261340-020000"));
        Assert.Null(BackupSet.TimeFromName("20261210-020000-copy"));
    }

    [Fact]
    public void A_manifest_survives_being_written_and_read()
    {
        var manifest = new BackupManifest
        {
            CreatedUtc = Now,
            BackupId = "1768478400_2026_01_15_19.6.1-ee",
            Options = new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "workshop", Pages = false },
            Runner = true,
            RunnerVersion = "19.6.2",
            Machine = "workshop",
            AppVersion = "1.0.0",
            Projects = 3,
            Users = 2,
            Variables = 5,
            Files =
            [
                new ManifestFile("1768478400_2026_01_15_19.6.1-ee_gitlab_backup.tar", BackupManifest.DataKind, 1000, "aa"),
                new ManifestFile("gitlab-config.tar", BackupManifest.ConfigKind, 24, "bb")
            ]
        };

        var json = manifest.ToJson();
        var read = BackupManifest.FromJson(json);

        Assert.NotNull(read);
        Assert.Equal(json, read.ToJson());
        Assert.Equal(manifest.Options, read.Options);
        Assert.Equal(manifest.Files, read.Files);
        Assert.Equal(1024, read.TotalBytes);
        Assert.Equal("gitlab-config.tar", read.File(BackupManifest.ConfigKind)!.Name);
        Assert.Null(read.File(BackupManifest.RunnerKind));

        // What a person can check by opening the file, and what must not be in it.
        Assert.Contains("\"Projects\": 3", json, StringComparison.Ordinal);
        Assert.DoesNotContain("TotalBytes", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ExternalUrl", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"Format\":2,\"BackupId\":\"x\"}")]
    [InlineData("{\"Format\":0,\"BackupId\":\"x\"}")]
    [InlineData("{\"Format\":1,\"BackupId\":\"\"}")]
    public void What_is_not_a_manifest_of_this_application_is_not_read_as_one(string json)
    {
        Assert.Null(BackupManifest.FromJson(json));
    }

    // ----- reading the share -----------------------------------------------------

    private static async Task<(FakeFileSystem Files, BackupSet Set)> ShareWithOneBackupAsync()
    {
        var files = new FakeFileSystem();
        var folder = Share.SetFolder("20260110-020000");
        var data = Path.Combine(folder, "1_2026_01_10_19.6.1-ee_gitlab_backup.tar");
        var config = Path.Combine(folder, "gitlab-config.tar");

        files.Put(data, "all the projects").Put(config, "the configuration");

        var manifest = new BackupManifest
        {
            CreatedUtc = Now - TimeSpan.FromDays(5),
            BackupId = "1_2026_01_10_19.6.1-ee",
            Files =
            [
                new ManifestFile(Path.GetFileName(data), BackupManifest.DataKind, files.FileSize(data), await files.Sha256Async(data, Ct)),
                new ManifestFile(Path.GetFileName(config), BackupManifest.ConfigKind, files.FileSize(config), await files.Sha256Async(config, Ct))
            ]
        };

        files.Put(Path.Combine(folder, ShareLayout.ManifestName), manifest.ToJson());

        return (files, new BackupCatalog(files).List(Share).Single());
    }

    [Fact]
    public async Task The_share_is_read_newest_first_and_only_finished_backups_count()
    {
        var (files, good) = await ShareWithOneBackupAsync();
        var backups = Share.BackupsFolder;

        files.Put(Path.Combine(backups, "20260112-020000", "half.tar"), "no manifest yet");
        files.Put(Path.Combine(backups, "20260111-020000", ShareLayout.ManifestName), "{ damaged");
        files.Put(Path.Combine(backups, "holiday-photos", ShareLayout.ManifestName), files.Text(Path.Combine(good.Folder, ShareLayout.ManifestName)));
        files.Put(Path.Combine(backups, "notes.txt"), "a file, not a folder");

        var catalog = new BackupCatalog(files);
        var sets = catalog.List(Share);

        Assert.Equal(new[] { "20260112-020000", "20260111-020000", "20260110-020000" }, sets.Select(set => set.Name));
        Assert.Equal(new[] { false, false, true }, sets.Select(set => set.IsComplete));
        Assert.Equal("20260110-020000", catalog.Newest(Share)!.Name);

        // Without a manifest the folder's name still says how old it is.
        Assert.Equal(new DateTimeOffset(2026, 1, 12, 2, 0, 0, TimeSpan.Zero), sets[0].CreatedUtc);
        Assert.Equal(Now - TimeSpan.FromDays(5), sets[2].CreatedUtc);
    }

    [Fact]
    public async Task A_backup_with_a_file_missing_or_cut_short_is_not_complete()
    {
        var (files, set) = await ShareWithOneBackupAsync();
        var catalog = new BackupCatalog(files);

        files.Put(Path.Combine(set.Folder, "gitlab-config.tar"), "cut");

        Assert.Equal(new[] { "gitlab-config.tar" }, catalog.List(Share).Single().Missing);

        files.DeleteFile(Path.Combine(set.Folder, "gitlab-config.tar"));

        Assert.Equal(new[] { "gitlab-config.tar" }, catalog.List(Share).Single().Missing);
        Assert.Null(catalog.Newest(Share));
        Assert.Empty(new BackupCatalog(new FakeFileSystem()).List(Share));
    }

    [Fact]
    public async Task A_file_is_fetched_and_checked_against_the_fingerprint_in_the_manifest()
    {
        var (files, set) = await ShareWithOneBackupAsync();
        var catalog = new BackupCatalog(files);
        var seen = new List<long>();

        var local = await catalog.FetchAsync(set, BackupManifest.ConfigKind, @"C:\GitLab\staging\x", seen.Add, Ct);

        Assert.Equal(@"C:\GitLab\staging\x\gitlab-config.tar", local);
        Assert.Equal("the configuration", files.Text(local));
        Assert.NotEmpty(seen);

        // Same length, other content: only the fingerprint can tell.
        files.Put(Path.Combine(set.Folder, "gitlab-config.tar"), "the configuratioN");

        var damaged = await Assert.ThrowsAsync<BackupException>(() => catalog.FetchAsync(set, BackupManifest.ConfigKind, @"C:\GitLab\staging\y", null, Ct));

        Assert.Equal(
            "The file gitlab-config.tar in backup 20260110-020000 is not what was written when the backup was made. It is damaged; choose another backup.",
            damaged.Message);
        Assert.Empty(files.Below(@"C:\GitLab\staging\y"));

        var missing = await Assert.ThrowsAsync<BackupException>(() => catalog.FetchAsync(set, BackupManifest.RunnerKind, @"C:\GitLab\staging\z", null, Ct));

        Assert.Equal("The backup 20260110-020000 has no runner file.", missing.Message);
    }

    [Fact]
    public void The_places_on_the_share_and_on_the_local_disk()
    {
        Assert.Equal(TestWorld.Share + @"\backups", Share.BackupsFolder);
        Assert.Equal(TestWorld.Share + @"\backups\20260110-020000", Share.SetFolder("20260110-020000"));
        Assert.Equal(TestWorld.Share + @"\app", Share.AppFolder);
        Assert.Equal(TestWorld.Share + @"\READ-ME-FIRST.txt", Share.ReadMe);

        var locations = new Locations(TestWorld.Home, TestWorld.State, new AppIdentity("1.0.0", "build-7", TestWorld.AppFolder, TestWorld.Executable));

        Assert.Equal(@"C:\GitLab\runner\gitlab-runner.exe", locations.RunnerExecutable);
        Assert.Equal(@"C:\GitLab\runner\config.toml", locations.RunnerConfig);
        Assert.Equal(@"C:\GitLab\staging", locations.StagingFolder);
        Assert.Equal(@"C:\GitLab\app\GitLabSetup.exe", locations.InstalledExecutable);
        Assert.Equal(@"C:\Profile\GitLabSetup\last-backup.json", locations.LastBackupFile);
        Assert.Equal(@"C:\Profile\GitLabSetup\settings.json", locations.SettingsFile);
        Assert.Equal("1.0.0 build-7", locations.App.Stamp);

        // Nothing the application remembers is kept inside the folder a backup copies.
        Assert.False(locations.StateFolder.StartsWith(locations.HomeFolder, StringComparison.OrdinalIgnoreCase));
    }
}
