using System.Globalization;
using System.Text.Json;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Backup;

/// <param name="ShareRoot">The folder on the share that holds the backups.</param>
/// <param name="KeepDays">Backups older than this many days are removed after a successful run.</param>
/// <param name="Options">What the installation looks like; written into the manifest.</param>
/// <param name="Runner">True when a CI runner belongs to the installation.</param>
/// <param name="RunnerVersion">The runner's version, for the manifest.</param>
/// <param name="Machine">This computer's name, for the manifest.</param>
public sealed record BackupRequest(string ShareRoot, int KeepDays, InstallOptions Options, bool Runner, string RunnerVersion, string Machine);

/// <param name="Ok">True when the backup is on the share, complete and checked.</param>
/// <param name="Message">One or two sentences for the person.</param>
/// <param name="SetName">The folder the backup is in.</param>
/// <param name="Bytes">Its size.</param>
/// <param name="Removed">How many old backups were removed afterwards.</param>
public sealed record BackupOutcome(bool Ok, string Message, string? SetName, long Bytes, int Removed);

/// <summary>What the last backup run reported, kept in a small file for the overview page.</summary>
public sealed record LastBackup(DateTimeOffset WhenUtc, bool Ok, string Message, string? SetName)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static LastBackup? Read(IFileSystem files, string path)
    {
        try
        {
            return files.FileExists(path) ? JsonSerializer.Deserialize<LastBackup>(files.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>What the last test of a restore found, kept in a small file for the overview page.</summary>
public sealed record LastRestoreTest(DateTimeOffset WhenUtc, bool Ok, string Message, string SetName)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static LastRestoreTest? Read(IFileSystem files, string path)
    {
        try
        {
            return files.FileExists(path) ? JsonSerializer.Deserialize<LastRestoreTest>(files.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Makes one backup and puts it on the share. The nightly task and the "Back up now"
/// button both end up here.
/// <para>
/// The order matters. The data archive and the configuration archive - which holds the
/// secrets without which the data cannot be read - go into one folder together, and the
/// manifest is written last. Old backups are removed only after the new one is safely on
/// the share, so a night on which the share is unreachable never costs an older backup.
/// </para>
/// </summary>
public sealed class BackupJob(IDocker docker, IFileSystem files, ITimeline timeline, IAppLog log, Locations locations)
{
    private const string Source = "Backup";

    public const string ConfigFileName = "gitlab-config.tar";
    public const string RunnerFileName = "runner-config.toml";

    public async Task<BackupOutcome> RunAsync(BackupRequest request, Action<string> progress, CancellationToken cancellationToken)
    {
        BackupOutcome outcome;

        try
        {
            outcome = await CreateAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is BackupException or GitLabCommandException or TimeoutException or CommandNotFoundException)
        {
            if (ex is GitLabCommandException command)
            {
                log.Error(Source, command.Detail);
            }

            outcome = new BackupOutcome(false, ex.Message, null, 0, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            outcome = new BackupOutcome(false,
                "A file could not be written or read: " + ex.Message + " Check that the share is reachable and has room.", null, 0, 0);
        }

        Remember(outcome);

        if (outcome.Ok)
        {
            log.Success(Source, outcome.Message);
        }
        else
        {
            log.Error(Source, "The backup failed: " + outcome.Message);
        }

        return outcome;
    }

    private async Task<BackupOutcome> CreateAsync(BackupRequest request, Action<string> progress, CancellationToken cancellationToken)
    {
        var version = request.Options.Version
            ?? throw new BackupException("The settings do not say which version of GitLab is installed. Run the set-up once.");

        var live = Deployment.Live(locations.HomeFolder);
        var gitlab = new GitLabInstance(docker, live.Container);
        var share = new ShareLayout(request.ShareRoot);

        progress("Looking at Docker and GitLab …");

        if (await docker.EngineAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            throw new BackupException("Docker is not running, so GitLab is not running either. Start Docker Desktop and try again.");
        }

        var state = await gitlab.StateAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new BackupException("There is no GitLab on this computer yet. Run the set-up first.");

        if (!state.IsHealthy)
        {
            throw new BackupException("GitLab is not ready (Docker says: " + state.State + ", " + state.Health + "). Wait until it has started, then try again.");
        }

        if (string.IsNullOrWhiteSpace(request.ShareRoot) || !files.DirectoryExists(request.ShareRoot))
        {
            throw new BackupException(
                "The backup folder " + request.ShareRoot + " cannot be reached. Open it once in File Explorer, "
                + "let Windows remember the sign-in, and try again.");
        }

        var now = timeline.UtcNow;
        var setName = BackupSet.NameFor(now);
        var backupId = string.Create(CultureInfo.InvariantCulture,
            $"{now.ToUnixTimeSeconds()}_{now.UtcDateTime:yyyy_MM_dd}_{version.Number}-ee");
        var staging = Path.Combine(locations.StagingFolder, setName);
        var target = share.SetFolder(setName);

        log.Info(Source, "Backup " + setName + " started (" + backupId + ").");

        try
        {
            files.CreateDirectory(staging);

            var entries = new List<(string Path, string Kind)>();

            progress("GitLab is writing the backup. This takes a while when there is a lot in it …");
            await gitlab.CreateBackupAsync(backupId, null, cancellationToken).ConfigureAwait(false);

            progress("Copying the backup out of the container …");
            var data = Path.Combine(staging, backupId + GitLabInstance.BackupSuffix);
            await gitlab.CopyBackupOutAsync(backupId, data, cancellationToken).ConfigureAwait(false);
            entries.Add((data, BackupManifest.DataKind));

            progress("Saving the configuration and the secrets file …");
            var config = Path.Combine(staging, ConfigFileName);
            await gitlab.SaveConfigurationAsync(config, cancellationToken).ConfigureAwait(false);
            entries.Add((config, BackupManifest.ConfigKind));

            if (request.Runner && files.FileExists(locations.RunnerConfig))
            {
                var runner = Path.Combine(staging, RunnerFileName);
                await files.CopyFileAsync(locations.RunnerConfig, runner, null, cancellationToken).ConfigureAwait(false);
                entries.Add((runner, BackupManifest.RunnerKind));
            }

            if (files.FileExists(live.ComposeFile))
            {
                var compose = Path.Combine(staging, Deployment.ComposeFileName);
                await files.CopyFileAsync(live.ComposeFile, compose, null, cancellationToken).ConfigureAwait(false);
                entries.Add((compose, BackupManifest.ComposeKind));
            }

            progress("Counting what is in GitLab …");
            var counts = await CountAsync(gitlab, cancellationToken).ConfigureAwait(false);

            var manifest = new BackupManifest
            {
                CreatedUtc = now,
                BackupId = backupId,
                Options = request.Options,
                Runner = request.Runner,
                RunnerVersion = request.RunnerVersion,
                Machine = request.Machine,
                AppVersion = locations.App.Version,
                Projects = counts.Projects,
                Users = counts.Users,
                Variables = counts.Variables
            };

            foreach (var (path, kind) in entries)
            {
                manifest.Files.Add(new ManifestFile(
                    Path.GetFileName(path), kind, files.FileSize(path),
                    await files.Sha256Async(path, cancellationToken).ConfigureAwait(false)));
            }

            files.CreateDirectory(target);

            foreach (var (path, _) in entries)
            {
                var name = Path.GetFileName(path);
                var size = files.FileSize(path);

                progress("Copying " + name + " to the share (" + Size.Text(size) + ") …");
                await files.CopyFileAsync(path, Path.Combine(target, name),
                    done => progress("Copying " + name + " to the share: " + Size.Text(done) + " of " + Size.Text(size) + " …"),
                    cancellationToken).ConfigureAwait(false);

                // Read the size back from the share itself: that is what will be there tomorrow.
                var written = files.FileSize(Path.Combine(target, name));

                if (written != size)
                {
                    throw new BackupException(
                        "The copy of " + name + " on the share has " + Size.Text(written) + " instead of " + Size.Text(size)
                        + ". The share may be full. Older backups were left alone.");
                }
            }

            // Last of all. A folder without a manifest is a backup that never finished.
            files.WriteAllText(Path.Combine(target, ShareLayout.ManifestName), manifest.ToJson());

            var keep = await gitlab.KeepOnlyBackupAsync(backupId, cancellationToken).ConfigureAwait(false);

            if (!keep.Ok)
            {
                log.Warning(Source, "Older backup archives inside the container could not be removed: " + keep.Tail(2));
            }

            progress("Removing backups older than " + request.KeepDays.ToString(CultureInfo.InvariantCulture) + " days …");
            var removed = Prune(share, now, request.KeepDays);

            await PublishAppAsync(share, cancellationToken).ConfigureAwait(false);

            return new BackupOutcome(true,
                "The backup " + setName + " is on the share: " + Size.Text(manifest.TotalBytes)
                + (removed > 0 ? ". " + removed.ToString(CultureInfo.InvariantCulture) + " old backup(s) were removed." : "."),
                setName, manifest.TotalBytes, removed);
        }
        catch (OperationCanceledException)
        {
            // Stopped half-way: what is on the share so far is not a backup.
            TryRemove(target);
            throw;
        }
        finally
        {
            // The staging folder held the secrets for a moment. It never outlives the run.
            TryRemove(staging);
        }
    }

    private async Task<InstanceCounts> CountAsync(GitLabInstance gitlab, CancellationToken cancellationToken)
    {
        try
        {
            return await gitlab.CountsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (GitLabCommandException ex)
        {
            // The numbers are a convenience for comparing after a restore; the backup is good without them.
            log.Warning(Source, "The contents could not be counted: " + ex.Detail);
            return new InstanceCounts(-1, -1, -1);
        }
    }

    private int Prune(ShareLayout share, DateTimeOffset now, int keepDays)
    {
        var removed = 0;

        foreach (var set in Retention.ToRemove(new BackupCatalog(files).List(share), now, keepDays))
        {
            try
            {
                files.DeleteDirectory(set.Folder);
                removed++;
                log.Info(Source, "Removed the old backup " + set.Name + (set.IsComplete ? "." : " (it never finished)."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warning(Source, "The old backup " + set.Name + " could not be removed: " + ex.Message);
            }
        }

        return removed;
    }

    /// <summary>
    /// Keeps a copy of this application and a short note on the share, so that on a new
    /// computer the share alone is enough to get GitLab back.
    /// </summary>
    private async Task PublishAppAsync(ShareLayout share, CancellationToken cancellationToken)
    {
        try
        {
            await AppCopy.EnsureAsync(files, locations.App, share.AppFolder, cancellationToken).ConfigureAwait(false);
            files.WriteAllText(share.ReadMe, ShareNote.Text(locations.App));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(Source, "The copy of this application on the share could not be refreshed: " + ex.Message);
        }
    }

    private void Remember(BackupOutcome outcome)
    {
        try
        {
            files.WriteAllText(locations.LastBackupFile,
                new LastBackup(timeline.UtcNow, outcome.Ok, outcome.Message, outcome.SetName).ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(Source, "The result of the backup could not be noted: " + ex.Message);
        }
    }

    private void TryRemove(string folder)
    {
        try
        {
            files.DeleteDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(Source, "The folder " + folder + " could not be removed: " + ex.Message);
        }
    }
}

/// <summary>Keeps a copy of the application's own files in another folder up to date.</summary>
public static class AppCopy
{
    /// <returns>True when files were copied; false when the copy was already this build.</returns>
    public static async Task<bool> EnsureAsync(IFileSystem files, AppIdentity app, string targetFolder, CancellationToken cancellationToken)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(app.Folder));
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder));

        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            // Running from the copy itself.
            return false;
        }

        var stamp = Path.Combine(target, Locations.StampFileName);

        if (files.FileExists(stamp) && files.ReadAllText(stamp).Trim() == app.Stamp)
        {
            return false;
        }

        files.DeleteDirectory(target);
        await files.CopyDirectoryAsync(source, target, cancellationToken).ConfigureAwait(false);
        files.WriteAllText(stamp, app.Stamp);

        return true;
    }
}

public static class ShareNote
{
    public static string Text(AppIdentity app) =>
        "GitLab backups\r\n" +
        "==============\r\n" +
        "\r\n" +
        "This folder is written by GitLab Setup " + app.Version + ".\r\n" +
        "\r\n" +
        "  backups\\   one folder per backup. Each holds GitLab's data archive, the\r\n" +
        "             configuration archive with the secrets file, and manifest.json.\r\n" +
        "  app\\       a copy of the GitLab Setup application.\r\n" +
        "\r\n" +
        "To get GitLab back on a new or reinstalled computer:\r\n" +
        "\r\n" +
        "  1. Start app\\" + app.ExecutableName + " from this folder.\r\n" +
        "  2. Choose \"Restore onto this computer\".\r\n" +
        "  3. Follow the steps. The application installs the same version of GitLab,\r\n" +
        "     puts the configuration and secrets back, and restores the newest backup.\r\n" +
        "\r\n" +
        "Keep this folder private. The configuration archive contains the keys that\r\n" +
        "protect everything GitLab stores encrypted. Anyone who can read this folder\r\n" +
        "can read all of it.\r\n" +
        "\r\n" +
        "Do not rename or edit the folders under backups\\. A backup is only used\r\n" +
        "when its manifest and its files match.\r\n";
}

public static class Size
{
    /// <summary>A file size the way a person says it: 812 MB, 3.4 GB.</summary>
    public static string Text(long bytes)
    {
        const double Kilo = 1024;

        return bytes switch
        {
            < 0 => "unknown size",
            < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " bytes",
            < 1024 * 1024 => (bytes / Kilo).ToString("0", CultureInfo.InvariantCulture) + " KB",
            < 1024L * 1024 * 1024 => (bytes / Kilo / Kilo).ToString("0", CultureInfo.InvariantCulture) + " MB",
            _ => (bytes / Kilo / Kilo / Kilo).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        };
    }
}
