using System.Text.Json;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard;

/// <summary>
/// What the application remembers between runs: the choices the person made. The nightly
/// backup reads the same file to learn where the share is and how long to keep backups.
/// Nothing here is a secret: no password, no token, no key.
/// </summary>
public sealed class WizardSettings
{
    public const int DefaultBackupHour = 2;
    public const int DefaultKeepDays = 14;

    /// <summary>
    /// The local folder the installation lives in. Empty means the default, a folder
    /// called GitLab on the system drive.
    /// </summary>
    public string HomeFolder { get; set; } = string.Empty;

    /// <summary>The folder on the share that holds the backups.</summary>
    public string BackupShare { get; set; } = string.Empty;

    /// <summary>What the installation looks like. Null until the set-up has been approved once.</summary>
    public InstallOptions? Options { get; set; }

    public bool Runner { get; set; } = true;

    /// <summary>Version of the runner program that was installed.</summary>
    public string RunnerVersion { get; set; } = string.Empty;

    public int BackupHour { get; set; } = DefaultBackupHour;

    public int BackupMinute { get; set; }

    /// <summary>Backups older than this many days are removed from the share.</summary>
    public int KeepDays { get; set; } = DefaultKeepDays;

    public bool DisableSignup { get; set; } = true;

    public bool ServicePing { get; set; }

    /// <summary>
    /// The choices for which the person pressed "Start the setup". A later run with the
    /// same choices does not ask again; changed choices do.
    /// </summary>
    public string ApprovedPlan { get; set; } = string.Empty;

    /// <summary>The test project was put into GitLab with this application and not removed since.</summary>
    public bool TestProject { get; set; }

    /// <summary>When its pipeline last passed with everything in place, or null.</summary>
    public DateTimeOffset? TestProjectPassedUtc { get; set; }

    /// <summary>The request the nightly task and "Back up now" hand to the backup, or null when the set-up has not been done.</summary>
    public BackupRequest? ToBackupRequest(string machine) =>
        Options is null || string.IsNullOrWhiteSpace(BackupShare)
            ? null
            : new BackupRequest(BackupShare, KeepDays, Options, Runner, RunnerVersion, machine);
}

public interface ISettingsStore
{
    WizardSettings Load();

    void Save(WizardSettings settings);
}

public static class SettingsStoreExtensions
{
    /// <summary>Reads, changes and writes in one go, so two steps never overwrite each other's values.</summary>
    public static WizardSettings Remember(this ISettingsStore store, Action<WizardSettings> change)
    {
        var settings = store.Load();
        change(settings);
        store.Save(settings);

        return settings;
    }
}

/// <summary>Keeps the settings as a small JSON file. A missing or damaged file just means defaults.</summary>
public sealed class JsonSettingsStore(string path, IAppLog log) : ISettingsStore
{
    private const string Source = "Settings";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public WizardSettings Load()
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<WizardSettings>(File.ReadAllText(path), Options) ?? new WizardSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log.Warning(Source, "The saved settings could not be read and were ignored: " + ex.Message);
        }

        return new WizardSettings();
    }

    public void Save(WizardSettings settings)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(Source, "The settings could not be saved: " + ex.Message);
        }
    }
}
