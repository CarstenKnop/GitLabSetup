using System.Globalization;
using System.Text.Json;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Backup;

public sealed record ManifestFile(string Name, string Kind, long Size, string Sha256);

/// <summary>
/// What one backup consists of and which GitLab it came from. Written last, so a folder
/// without it is a backup that never finished.
/// <para>
/// Nothing here is a secret. The secrets are inside the configuration archive beside it.
/// </para>
/// </summary>
public sealed record BackupManifest
{
    public const int CurrentFormat = 1;

    public const string DataKind = "data";
    public const string ConfigKind = "config";
    public const string RunnerKind = "runner";
    public const string ComposeKind = "compose";

    public int Format { get; init; } = CurrentFormat;

    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>The name GitLab knows the backup by; needed to restore it.</summary>
    public string BackupId { get; init; } = string.Empty;

    public InstallOptions Options { get; init; } = new();

    /// <summary>True when a CI runner was part of the installation.</summary>
    public bool Runner { get; init; }

    /// <summary>Version of the runner program, so the same one is installed again.</summary>
    public string RunnerVersion { get; init; } = string.Empty;

    /// <summary>The computer the backup was made on. Only ever written to the share.</summary>
    public string Machine { get; init; } = string.Empty;

    public string AppVersion { get; init; } = string.Empty;

    /// <summary>How many projects, users and CI variables GitLab held; -1 when it could not be counted.</summary>
    public int Projects { get; init; } = -1;

    public int Users { get; init; } = -1;

    public int Variables { get; init; } = -1;

    public List<ManifestFile> Files { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public long TotalBytes => Files.Sum(file => file.Size);

    public ManifestFile? File(string kind) => Files.FirstOrDefault(file => file.Kind == kind);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static BackupManifest? FromJson(string json)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<BackupManifest>(json, Json);

            return manifest is { Format: >= 1 and <= CurrentFormat } && manifest.BackupId.Length > 0 ? manifest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <param name="Name">The folder's name, e.g. 20261210-020000.</param>
/// <param name="Folder">Full path on the share.</param>
/// <param name="Manifest">Null when the backup never finished or the manifest cannot be read.</param>
/// <param name="Missing">Files the manifest lists that are not there, or have another size.</param>
public sealed record BackupSet(string Name, string Folder, BackupManifest? Manifest, IReadOnlyList<string> Missing)
{
    public const string NameFormat = "yyyyMMdd-HHmmss";

    public bool IsComplete => Manifest is not null && Missing.Count == 0;

    /// <summary>When the backup was made: from the manifest, else from the folder's name.</summary>
    public DateTimeOffset? CreatedUtc => Manifest?.CreatedUtc ?? TimeFromName(Name);

    public static string NameFor(DateTimeOffset utc) =>
        utc.UtcDateTime.ToString(NameFormat, CultureInfo.InvariantCulture);

    public static DateTimeOffset? TimeFromName(string name) =>
        DateTime.TryParseExact(name, NameFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? new DateTimeOffset(time, TimeSpan.Zero)
            : null;
}

/// <summary>A backup or a restore was not possible; the message says why, for the person.</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>Reads what is on the share.</summary>
public sealed class BackupCatalog(IFileSystem files)
{
    /// <summary>Every backup folder on the share, newest first. Folders this application did not name are ignored.</summary>
    public IReadOnlyList<BackupSet> List(ShareLayout share)
    {
        var sets = new List<BackupSet>();

        foreach (var folder in files.Directories(share.BackupsFolder))
        {
            var name = Path.GetFileName(folder);

            if (BackupSet.TimeFromName(name) is null)
            {
                continue;
            }

            sets.Add(Read(name, folder));
        }

        return [.. sets.OrderByDescending(set => set.Name, StringComparer.Ordinal)];
    }

    public BackupSet? Newest(ShareLayout share) => List(share).FirstOrDefault(set => set.IsComplete);

    private BackupSet Read(string name, string folder)
    {
        var path = Path.Combine(folder, ShareLayout.ManifestName);

        if (!files.FileExists(path))
        {
            return new BackupSet(name, folder, null, []);
        }

        BackupManifest? manifest;

        try
        {
            manifest = BackupManifest.FromJson(files.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            manifest = null;
        }

        if (manifest is null)
        {
            return new BackupSet(name, folder, null, []);
        }

        var present = files.Files(folder).ToDictionary(file => file.Name, file => file.Size, StringComparer.OrdinalIgnoreCase);
        var missing = manifest.Files
            .Where(file => !present.TryGetValue(file.Name, out var size) || size != file.Size)
            .Select(file => file.Name)
            .ToList();

        return new BackupSet(name, folder, manifest, missing);
    }

    /// <summary>
    /// Copies one file of a backup from the share to this computer and checks it against
    /// the fingerprint in the manifest. A damaged backup is found here, not halfway
    /// through a restore.
    /// </summary>
    public async Task<string> FetchAsync(BackupSet set, string kind, string localFolder, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        var entry = set.Manifest?.File(kind)
            ?? throw new BackupException("The backup " + set.Name + " has no " + kind + " file.");

        var local = Path.Combine(localFolder, entry.Name);

        files.CreateDirectory(localFolder);
        await files.CopyFileAsync(Path.Combine(set.Folder, entry.Name), local, onBytes, cancellationToken).ConfigureAwait(false);

        var hash = await files.Sha256Async(local, cancellationToken).ConfigureAwait(false);

        if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            files.DeleteFile(local);

            throw new BackupException(
                "The file " + entry.Name + " in backup " + set.Name + " is not what was written when the backup was made. "
                + "It is damaged; choose another backup.");
        }

        return local;
    }
}

/// <summary>Decides which backups on the share may go.</summary>
public static class Retention
{
    public const int AlwaysKeep = 3;

    /// <summary>
    /// Complete backups older than <paramref name="keepDays"/> go - but never the newest
    /// three, however old: a computer that was switched off for a month must not come
    /// back and delete everything. Unfinished ones go after a day.
    /// </summary>
    public static IReadOnlyList<BackupSet> ToRemove(IReadOnlyList<BackupSet> sets, DateTimeOffset nowUtc, int keepDays)
    {
        var remove = new List<BackupSet>();
        var limit = nowUtc - TimeSpan.FromDays(Math.Max(1, keepDays));
        var kept = 0;

        foreach (var set in sets.OrderByDescending(set => set.Name, StringComparer.Ordinal))
        {
            var created = set.CreatedUtc;

            if (!set.IsComplete)
            {
                if (created is not null && created < nowUtc - TimeSpan.FromDays(1))
                {
                    remove.Add(set);
                }

                continue;
            }

            kept++;

            if (kept > AlwaysKeep && created is not null && created < limit)
            {
                remove.Add(set);
            }
        }

        return remove;
    }
}
