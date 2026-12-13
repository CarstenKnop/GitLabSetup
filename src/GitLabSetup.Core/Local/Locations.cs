namespace GitLabSetup.Core.Local;

/// <summary>This copy of the application: which build it is and where it runs from.</summary>
/// <param name="Version">The version number, e.g. 1.0.0.</param>
/// <param name="BuildId">Different for every build, so a newer build of the same version is still told apart.</param>
/// <param name="Folder">The folder the application's files are in.</param>
/// <param name="ExecutableName">File name of the program to start, e.g. GitLabSetup.exe.</param>
public sealed record AppIdentity(string Version, string BuildId, string Folder, string ExecutableName)
{
    public string Stamp => Version + " " + BuildId;
}

/// <summary>
/// Where the application keeps things on this computer.
/// <para>
/// Two places, on purpose. What only this Windows account needs - settings, logs - is in
/// its own profile. What the GitLab installation consists of - the Compose file, the
/// runner, the installed copy of this application that the nightly task starts - is in one
/// plain folder on the local disk, never on a network drive.
/// </para>
/// </summary>
/// <param name="HomeFolder">The local folder of the installation, e.g. C:\GitLab.</param>
/// <param name="StateFolder">The application's folder in the user profile.</param>
/// <param name="App">This copy of the application.</param>
public sealed record Locations(string HomeFolder, string StateFolder, AppIdentity App)
{
    public const string StampFileName = "build.txt";

    public string RunnerFolder => Path.Combine(HomeFolder, "runner");

    public string RunnerExecutable => Path.Combine(RunnerFolder, "gitlab-runner.exe");

    public string RunnerConfig => Path.Combine(RunnerFolder, "config.toml");

    /// <summary>Where a backup rests for a moment between the container and the share.</summary>
    public string StagingFolder => Path.Combine(HomeFolder, "staging");

    /// <summary>The copy of this application that the scheduled task starts.</summary>
    public string InstalledAppFolder => Path.Combine(HomeFolder, "app");

    public string InstalledExecutable => Path.Combine(InstalledAppFolder, App.ExecutableName);

    /// <summary>What the last backup run reported; read by the overview page.</summary>
    public string LastBackupFile => Path.Combine(StateFolder, "last-backup.json");

    /// <summary>What the last test of a restore found; read by the overview page.</summary>
    public string LastRestoreTestFile => Path.Combine(StateFolder, "last-restore-test.json");

    public string SettingsFile => Path.Combine(StateFolder, "settings.json");
}

/// <summary>How the backup share is laid out. The same on every computer, so a restore finds everything.</summary>
public sealed record ShareLayout(string Root)
{
    public const string ManifestName = "manifest.json";
    public const string ReadMeName = "READ-ME-FIRST.txt";

    /// <summary>One folder per backup, named after the moment it was made.</summary>
    public string BackupsFolder => Path.Combine(Root, "backups");

    /// <summary>A copy of this application, so a new computer needs nothing but the share.</summary>
    public string AppFolder => Path.Combine(Root, "app");

    public string ReadMe => Path.Combine(Root, ReadMeName);

    public string SetFolder(string name) => Path.Combine(BackupsFolder, name);
}
