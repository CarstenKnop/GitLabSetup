using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.TestProject;

namespace GitLabSetup.Core.Tests.Fakes;

/// <summary>What GitLab keeps in /etc/gitlab: the key to everything it stores encrypted.</summary>
public sealed class FakeConfig
{
    public string? Secret { get; set; }

    public string? InitialPassword { get; set; }
}

public sealed class FakeRunner
{
    public string Token { get; init; } = string.Empty;

    public bool InTouch { get; set; }
}

/// <summary>What GitLab keeps in /var/opt/gitlab: the database, the repositories, the backups it wrote.</summary>
public sealed class FakeData
{
    public bool Initialised { get; set; }

    public int Projects { get; set; }

    public int Users { get; set; } = 1;

    public int Variables { get; set; }

    /// <summary>The seal of the secret the encrypted values were written with. They can be read only with that one.</summary>
    public string EncryptedWith { get; set; } = string.Empty;

    public bool RootPasswordChanged { get; set; }

    public bool SignupEnabled { get; set; } = true;

    public bool ServicePing { get; set; } = true;

    public Dictionary<string, FakeRunner> Runners { get; } = new(StringComparer.Ordinal);

    /// <summary>The archives in GitLab's backup folder, by file name.</summary>
    public Dictionary<string, string> Archives { get; } = new(StringComparer.Ordinal);

    public HashSet<string> ReadableByGitLab { get; } = new(StringComparer.Ordinal);

    public string? RestoredMarker { get; set; }

    /// <summary>The project at the test project's address, whoever made it.</summary>
    public FakeProject? TestProject { get; set; }
}

public sealed class FakePipeline
{
    public int Id { get; init; }

    /// <summary>Its number within the project.</summary>
    public int Number { get; init; }

    public string Status { get; set; } = "pending";

    public string ConfigError { get; set; } = string.Empty;

    /// <summary>How often GitLab was asked about it.</summary>
    public int Looks { get; set; }

    public List<(string Name, string Status)> Jobs { get; } = [];
}

/// <summary>A project in GitLab with what its pipelines published.</summary>
public sealed class FakeProject
{
    public string Description { get; set; } = string.Empty;

    public bool HasVariable { get; set; }

    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public int Commits { get; set; }

    public List<FakePipeline> Pipelines { get; } = [];

    public List<string> Libraries { get; } = [];

    public List<string> Downloads { get; } = [];

    public List<string> Images { get; } = [];

    public List<string> Releases { get; } = [];

    public string SiteUrl { get; set; } = string.Empty;
}

public sealed class FakeVolume
{
    public FakeConfig Config { get; } = new();

    public FakeData Data { get; } = new();
}

/// <summary>What a backup archive holds, written as text so a test can read and damage it.</summary>
public sealed record FakeArchive(
    string Version, int Projects, int Users, int Variables, string EncryptedWith,
    bool RootPasswordChanged, bool SignupEnabled, bool ServicePing, Dictionary<string, string> Runners);

public sealed class FakeContainer
{
    public string Name { get; init; } = string.Empty;

    public string Image { get; init; } = string.Empty;

    public string Compose { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public bool LocalOnly { get; init; }

    /// <summary>Set to use little memory: one web process, no monitoring.</summary>
    public bool Frugal { get; init; }

    /// <summary>The web processes the description asks for; 0 where GitLab decides.</summary>
    public int WebProcesses { get; init; }

    public string ConfigVolume { get; init; } = string.Empty;

    public string LogsVolume { get; init; } = string.Empty;

    public string DataVolume { get; init; } = string.Empty;

    public IReadOnlyList<int> Ports { get; init; } = [];

    public string State { get; set; } = "running";

    /// <summary>How many more looks at the container find it still starting.</summary>
    public int StartingFor { get; set; }

    /// <summary>
    /// True once GitLab has configured itself in this container. Until then the image's
    /// health check has nothing to ask and Docker calls the container healthy - as the
    /// real image does.
    /// </summary>
    public bool Configured { get; set; }

    /// <summary>How many more questions a GitLab that is configuring itself leaves unanswered.</summary>
    public int ConfiguringFor { get; set; }

    /// <summary>True when the website answers, which is when commands that need GitLab work.</summary>
    public bool Answers => State == "running" && Configured && StartingFor == 0;

    public HashSet<string> Stopped { get; } = new(StringComparer.Ordinal);

    /// <summary>Files outside the volumes, such as /tmp. Gone with the container.</summary>
    public Dictionary<string, string> Scratch { get; } = new(StringComparer.Ordinal);

    public string Health => State != "running" ? "none" : StartingFor > 0 ? "starting" : "healthy";

    public IReadOnlyList<string> Volumes => [ConfigVolume, LogsVolume, DataVolume];
}

/// <summary>
/// Docker, with a GitLab inside every container: it starts slowly, answers the questions
/// the steps ask, writes backups and restores them - and refuses what the real one refuses,
/// such as a backup from another version or an archive it may not read.
/// </summary>
public sealed partial class FakeDocker(FakeFileSystem files, IAppLog log) : IDocker
{
    public const string ConfigMarker = "GITLAB-CONFIG";

    private readonly Lock _gate = new();
    private int _counter;

    private int _pipelines;
    private int _engineStartsAfter = -1;

    public bool Installed { get; set; } = true;

    public bool EngineRunning { get; set; } = true;

    public EngineInfo Engine { get; set; } = new("29.1.3", "linux", 24, 16L * 1024 * 1024 * 1024);

    public HashSet<string> Images { get; } = new(StringComparer.Ordinal);

    /// <summary>Images the registry does not have; a pull of one fails.</summary>
    public HashSet<string> UnknownImages { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, FakeVolume> Volumes { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, FakeContainer> Containers { get; } = new(StringComparer.Ordinal);

    /// <summary>Ports other programs on the computer listen on.</summary>
    public HashSet<int> BusyPorts { get; } = [];

    /// <summary>How many looks a new or restarted GitLab needs before it is healthy.</summary>
    public int StartupLooks { get; set; } = 3;

    /// <summary>A container that never gets past "starting".</summary>
    public bool NeverHealthy { get; set; }

    /// <summary>A container that falls over as soon as it is started.</summary>
    public bool FallsOver { get; set; }

    /// <summary>Commands inside a container that fail, by how they start, e.g. "gitlab-backup create".</summary>
    public HashSet<string> FailingCommands { get; } = new(StringComparer.Ordinal);

    /// <summary>The runner service on this computer, when it is running: where it asks for work, and with which token.</summary>
    public Func<(string Url, string Token)?>? RunnerAsksForWork { get; set; }

    /// <summary>What GitLab's own check complains about.</summary>
    public List<string> CheckProblems { get; } = [];

    /// <summary>What the containers that are not this application's use, in bytes; null when Docker does not say.</summary>
    public long? OtherMemoryInUse { get; set; } = 1L * 1024 * 1024 * 1024;

    /// <summary>What a GitLab that sizes itself to the computer takes, and one that was told to be frugal.</summary>
    public const long FullGitLab = 9L * 1024 * 1024 * 1024;

    public const long FrugalGitLab = 5L * 1024 * 1024 * 1024 / 2;

    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>How many of the next looks at a container Docker is too busy to answer.</summary>
    public int BusyLooks { get; set; }

    /// <summary>What a container's own log says, where a test wants something particular.</summary>
    public List<string>? ContainerLog { get; set; }

    /// <summary>What GitLab's restore program reports as an error of its own, if anything.</summary>
    public string? RestoreError { get; set; }

    /// <summary>How often GitLab is asked about a pipeline before it has finished.</summary>
    public int PipelineLooks { get; set; } = 2;

    /// <summary>False when no runner takes jobs: pipelines stay pending.</summary>
    public bool RunnerTakesJobs { get; set; } = true;

    /// <summary>The job of the test project's pipeline that fails, if any.</summary>
    public string? FailingJob { get; set; }

    /// <summary>What GitLab finds wrong with the pipeline file, if anything.</summary>
    public string? PipelineConfigError { get; set; }

    /// <summary>The pipeline publishes everything except this: "library", "download", "image", "release", "site" or "variable".</summary>
    public string? PipelineForgets { get; set; }

    /// <summary>The pages GitLab Pages serves, by address.</summary>
    public Dictionary<string, string> Sites { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Everything that changed something, in order. Looking never adds a line.</summary>
    public List<string> Changes { get; } = [];

    /// <summary>Every command run inside a container, as one line.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>The ports the running containers hold.</summary>
    public IEnumerable<int> PublishedPorts => Containers.Values.Where(container => container.State == "running").SelectMany(container => container.Ports);

    public FakeData Data(string container) => Volumes[Containers[container].DataVolume].Data;

    public FakeConfig Config(string container) => Volumes[Containers[container].ConfigVolume].Config;

    /// <summary>Docker Desktop was started: the engine answers after a few more questions.</summary>
    public void StartEngineAfter(int looks) => _engineStartsAfter = looks;

    /// <summary>The person signs in to GitLab and sets a password of their own.</summary>
    public void ChangeRootPassword(string container) => Data(container).RootPasswordChanged = true;

    /// <summary>A runner program reports to the GitLab at this address with its token.</summary>
    public bool RunnerReports(string url, string token)
    {
        foreach (var container in Containers.Values.Where(container => container.State == "running" && container.Url == url))
        {
            var runner = Volumes[container.DataVolume].Data.Runners.Values.FirstOrDefault(runner => runner.Token == token);

            if (runner is not null)
            {
                runner.InTouch = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a healthy GitLab answers at this address.</summary>
    public bool Answers(Uri address) =>
        Containers.Values.Any(container => container.Answers && address.ToString().StartsWith(container.Url + "/", StringComparison.OrdinalIgnoreCase));

    // ----- IDocker ---------------------------------------------------------------

    public Task<bool> IsInstalledAsync(CancellationToken cancellationToken) => Task.FromResult(Installed);

    public Task<EngineInfo?> EngineAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Installed)
        {
            return Task.FromResult<EngineInfo?>(null);
        }

        if (!EngineRunning && _engineStartsAfter >= 0 && _engineStartsAfter-- == 0)
        {
            EngineRunning = true;
        }

        return Task.FromResult(EngineRunning ? Engine : null);
    }

    public Task<long?> MemoryInUseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(OtherMemoryInUse is { } other && EngineRunning
            ? other + Containers.Values.Where(container => container.State == "running").Sum(container => container.Frugal ? FrugalGitLab : container.WebProcesses > 0 ? Gigabyte * (2 + container.WebProcesses) : FullGitLab)
            : (long?)null);
    }

    public Task<ContainerInfo?> ContainerAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (BusyLooks > 0)
        {
            BusyLooks--;

            throw new CommandTimeoutException("docker", "Look at container " + name, "45 seconds");
        }

        if (!EngineRunning || !Containers.TryGetValue(name, out var container))
        {
            return Task.FromResult<ContainerInfo?>(null);
        }

        var info = new ContainerInfo(container.Image, container.State, container.Health);

        if (container.State == "running" && container.StartingFor > 0 && !NeverHealthy)
        {
            container.StartingFor--;
        }

        return Task.FromResult<ContainerInfo?>(info);
    }

    public Task<bool> ImageExistsAsync(string image, CancellationToken cancellationToken) => Task.FromResult(Images.Contains(image));

    public Task<CommandResult> PullAsync(string image, Action<string>? onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!EngineRunning)
        {
            return Task.FromResult(Fail("Cannot connect to the Docker daemon."));
        }

        if (UnknownImages.Contains(image))
        {
            return Task.FromResult(Fail("Error response from daemon: manifest for " + image + " not found: manifest unknown"));
        }

        string[] lines =
        [
            "a1b2c3d4e5f6: Pulling fs layer", "0f9e8d7c6b5a: Pulling fs layer",
            "a1b2c3d4e5f6: Pull complete", "0f9e8d7c6b5a: Pull complete",
            "Status: Downloaded newer image for " + image
        ];

        foreach (var line in lines)
        {
            onLine?.Invoke(line);
        }

        Images.Add(image);
        Changes.Add("pull " + image);

        return Task.FromResult(new CommandResult(0, lines));
    }

    public Task<IReadOnlyList<string>> VolumesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. Volumes.Keys.Order(StringComparer.Ordinal)]);

    public Task<CommandResult> ComposeUpAsync(string composeFile, string project, Action<string>? onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!EngineRunning)
        {
            return Task.FromResult(Fail("Cannot connect to the Docker daemon."));
        }

        if (!files.FileExists(composeFile))
        {
            return Task.FromResult(Fail("open " + composeFile + ": The system cannot find the file specified."));
        }

        var text = files.ReadAllText(composeFile);
        var name = Value(ContainerName(), text);
        var image = Value(ImageLine(), text);

        if (!Images.Contains(image))
        {
            return Task.FromResult(Fail("pull access denied for " + image + ", the image is not on this computer"));
        }

        if (Containers.TryGetValue(name, out var existing) && existing.Compose == text)
        {
            if (existing.State != "running")
            {
                Start(existing);
                Changes.Add("start " + name);
            }

            return Task.FromResult(Ok("Container " + name + "  Running"));
        }

        var ports = PortLine().Matches(text).Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        var taken = ports.FirstOrDefault(port => BusyPorts.Contains(port)
            || Containers.Values.Any(other => other.Name != name && other.State == "running" && other.Ports.Contains(port)), -1);

        if (taken >= 0)
        {
            return Task.FromResult(Fail("Error response from daemon: Bind for 0.0.0.0:" + Text(taken) + " failed: port is already allocated"));
        }

        var container = new FakeContainer
        {
            Name = name,
            Image = image,
            Compose = text,
            Url = Value(UrlLine(), text),
            LocalOnly = text.Contains("127.0.0.1:", StringComparison.Ordinal),
            Frugal = text.Contains("prometheus_monitoring['enable'] = false", StringComparison.Ordinal),
            WebProcesses = WorkersLine().Match(text) is { Success: true } workers ? int.Parse(workers.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            ConfigVolume = Mounted(text, "/etc/gitlab"),
            LogsVolume = Mounted(text, "/var/log/gitlab"),
            DataVolume = Mounted(text, "/var/opt/gitlab"),
            Ports = ports
        };

        foreach (var volume in container.Volumes)
        {
            Volumes.TryAdd(volume, new FakeVolume());
        }

        var config = Volumes[container.ConfigVolume].Config;
        var data = Volumes[container.DataVolume].Data;

        // GitLab makes up secrets only when it finds none: a secrets file that is already
        // in the volume - put there from a backup - is kept.
        config.Secret ??= "fake-secrets-file-" + Text(++_counter);

        if (!data.Initialised)
        {
            data.Initialised = true;
            data.EncryptedWith = Seal(config.Secret);
            config.InitialPassword ??= TestSecrets.InitialPassword + Text(++_counter);
        }

        Changes.Add((existing is null ? "create " : "recreate ") + name);
        Containers[name] = container;
        Start(container);

        return Task.FromResult(Ok("Container " + name + "  Started"));
    }

    public Task<CommandResult> ComposeDownAsync(string composeFile, string project, bool removeVolumes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!files.FileExists(composeFile))
        {
            return Task.FromResult(Fail("open " + composeFile + ": The system cannot find the file specified."));
        }

        var text = files.ReadAllText(composeFile);
        var name = Value(ContainerName(), text);

        if (Containers.Remove(name))
        {
            Changes.Add("remove " + name);
        }

        if (removeVolumes)
        {
            foreach (Match match in AnyVolumeLine().Matches(text))
            {
                if (Volumes.Remove(match.Groups[1].Value))
                {
                    Changes.Add("remove volume " + match.Groups[1].Value);
                }
            }
        }

        return Task.FromResult(Ok("Removed"));
    }

    public Task<CommandResult> ExecAsync(string container, IReadOnlyList<string> command, ExecOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var line = string.Join(' ', command);
        Commands.Add(container + ": " + (command.Count > 2 && command[0] == "gitlab-rails" ? "gitlab-rails runner …" : line));

        CommandResult result;

        if (!EngineRunning || !Containers.TryGetValue(container, out var target))
        {
            result = Fail("Error response from daemon: No such container: " + container);
        }
        else if (target.State != "running")
        {
            result = Fail("Error response from daemon: container " + container + " is not running");
        }
        else if (FailingCommands.Any(start => line.StartsWith(start, StringComparison.Ordinal)))
        {
            result = Fail("rake aborted!", "The command failed because the test said so.");
        }
        else
        {
            result = Run(target, command, options);
        }

        foreach (var text in result.Lines)
        {
            if (options.LogOutput)
            {
                // What the real process runner does with the output of a command.
                log.Trace("Command", "  " + text);
            }

            options.OnLine?.Invoke(text);
        }

        return Task.FromResult(result);
    }

    public Task<CommandResult> CopyOutAsync(string container, string containerPath, string localPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Containers.TryGetValue(container, out var target) || Read(target, containerPath) is not { } content)
        {
            return Task.FromResult(Fail("Error response from daemon: Could not find the file " + containerPath + " in container " + container));
        }

        files.Put(localPath, content);

        return Task.FromResult(Ok("Successfully copied to " + localPath));
    }

    public Task<CommandResult> CopyInAsync(string localPath, string container, string containerPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Containers.TryGetValue(container, out var target) || !files.FileExists(localPath))
        {
            return Task.FromResult(Fail("lstat " + localPath + ": no such file or directory"));
        }

        var data = Volumes[target.DataVolume].Data;
        var name = FileName(containerPath, GitLabInstance.BackupFolder);

        if (name is null)
        {
            return Task.FromResult(Fail("The test does not know the folder of " + containerPath));
        }

        data.Archives[name] = files.ReadAllText(localPath);
        data.ReadableByGitLab.Remove(name);
        Changes.Add("copy " + name + " into " + container);

        return Task.FromResult(Ok("Successfully copied to " + container + ":" + containerPath));
    }

    public Task<CommandResult> ExtractIntoVolumeAsync(string image, string volume, string mountPath, string tarFile, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Images.Contains(image))
        {
            return Task.FromResult(Fail("Unable to find image '" + image + "' locally"));
        }

        var parts = files.ReadAllText(tarFile).Split('|');

        if (parts.Length != 3 || parts[0] != ConfigMarker || mountPath != "/etc/gitlab")
        {
            return Task.FromResult(Fail("tar: This does not look like a tar archive"));
        }

        Volumes.TryAdd(volume, new FakeVolume());

        var config = Volumes[volume].Config;
        config.Secret = parts[1];
        config.InitialPassword = parts[2].Length == 0 ? null : parts[2];

        Changes.Add("extract into " + volume);

        return Task.FromResult(Ok());
    }

    public Task<CommandResult> RestartAsync(string container, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Containers.TryGetValue(container, out var target))
        {
            return Task.FromResult(Fail("Error response from daemon: No such container: " + container));
        }

        Start(target);
        Changes.Add("restart " + container);

        return Task.FromResult(Ok(container));
    }

    public Task<CommandResult> LogsAsync(string container, int tail, CancellationToken cancellationToken) =>
        Task.FromResult(ContainerLog is { } log
            ? new CommandResult(0, [.. log.TakeLast(tail)])
            : Ok("Thank you for using GitLab Docker Image!", "Configuring GitLab...", "Running handlers:", "There was an error running gitlab-ctl reconfigure"));

    public Task<CommandResult> RemoveContainerAsync(string name, CancellationToken cancellationToken)
    {
        if (Containers.Remove(name))
        {
            Changes.Add("remove " + name);
        }

        return Task.FromResult(Ok(name));
    }

    public Task<CommandResult> RemoveVolumeAsync(string name, CancellationToken cancellationToken)
    {
        if (Containers.Values.Any(container => container.Volumes.Contains(name)))
        {
            return Task.FromResult(Fail("Error response from daemon: remove " + name + ": volume is in use"));
        }

        if (Volumes.Remove(name))
        {
            Changes.Add("remove volume " + name);
        }

        return Task.FromResult(Ok(name));
    }

    // ----- the GitLab inside -----------------------------------------------------

    private CommandResult Run(FakeContainer container, IReadOnlyList<string> command, ExecOptions options)
    {
        var config = Volumes[container.ConfigVolume].Config;
        var data = Volumes[container.DataVolume].Data;
        var line = string.Join(' ', command);

        switch (command[0])
        {
            case "cat" when command[1] == "/etc/gitlab/initial_root_password":
                return config.InitialPassword is null
                    ? Fail("cat: /etc/gitlab/initial_root_password: No such file or directory")
                    : Ok("# WARNING: This value is valid only in the following conditions", string.Empty, "Password: " + config.InitialPassword, string.Empty);

            case "cat" when command[1] == GitLabInstance.RestoredMarker:
                return data.RestoredMarker is null ? Fail("cat: " + command[1] + ": No such file or directory") : Ok(data.RestoredMarker);

            case "sh" when line.Contains("gitlab-healthcheck", StringComparison.Ordinal):
                if (!container.Configured && !NeverHealthy && container.State == "running" && --container.ConfiguringFor <= 0)
                {
                    container.Configured = true;
                }

                return container.Answers ? Ok() : Fail();

            case "gitlab-rails" when !container.Answers:
                return Fail("Errno::ECONNREFUSED: GitLab is not ready yet");

            case "gitlab-rails":
                return Rails(container, config, data, command[2], options);

            case "gitlab-backup" when command[1] == "create":
            {
                var id = command[2]["BACKUP=".Length..];
                var archive = new FakeArchive(
                    Tag(container), data.Projects, data.Users, data.Variables, data.EncryptedWith, data.RootPasswordChanged,
                    data.SignupEnabled, data.ServicePing, data.Runners.ToDictionary(entry => entry.Key, entry => Flip(entry.Value.Token)));

                data.Archives[id + GitLabInstance.BackupSuffix] = JsonSerializer.Serialize(archive);
                data.ReadableByGitLab.Add(id + GitLabInstance.BackupSuffix);
                Changes.Add("backup " + id);

                return Ok("Dumping database ... done", "Dumping repositories ... done", "Backup " + id + " is done.");
            }

            case "gitlab-backup" when command[1] == "restore":
                return Restore(container, data, command[2]["BACKUP=".Length..], options);

            case "gitlab-ctl" when command[1] == "stop":
                container.Stopped.Add(command[2]);
                Changes.Add("stop " + command[2] + " in " + container.Name);
                return Ok("ok: down: " + command[2] + ": 0s, normally up");

            case "gitlab-ctl" when command[1] == "reconfigure":
                Changes.Add("reconfigure " + container.Name);
                return Ok("gitlab Reconfigured!");

            case "gitlab-rake" when command[1] == "gitlab:doctor:secrets":
            {
                var unreadable = data.EncryptedWith == Seal(config.Secret ?? string.Empty) ? 0 : Math.Max(1, data.Variables);

                // As the real task prints it: a logger prefix, colour codes, a sum at the end.
                return Ok(
                    "I, [2026-01-15T12:00:00.000000 #1234]  INFO -- : Checking encrypted values in the database",
                    "I, [2026-01-15T12:00:01.000000 #1234]  INFO -- : \u001b[" + (unreadable > 0 ? "31" : "32") + "m- Ci::Variable failures: " + Text(unreadable) + "\u001b[0m",
                    "I, [2026-01-15T12:00:01.000000 #1234]  INFO -- : \u001b[32m- User failures: 0\u001b[0m",
                    "I, [2026-01-15T12:00:02.000000 #1234]  INFO -- : Total: " + Text(unreadable) + " row(s) affected",
                    "I, [2026-01-15T12:00:02.000000 #1234]  INFO -- : Done!");
            }

            case "gitlab-psql" when command[^1].Contains("ANALYZE", StringComparison.Ordinal):
                return Ok("SET", "ANALYZE");

            case "gitlab-rake" when command[1] == "gitlab:check":
                return Ok([
                    "Checking GitLab subtasks ...", "Git configured correctly? ... yes", "Redis version >= 6.2.14? ... yes",
                    "Database contains orphaned GroupMembers? ... no",
                    .. CheckProblems, "Checking GitLab subtasks ... Finished"]);

            case "sh" when line.Contains("tar ", StringComparison.Ordinal) && line.Contains(GitLabInstance.ConfigArchive, StringComparison.Ordinal):
                container.Scratch[GitLabInstance.ConfigArchive] = string.Join('|', ConfigMarker, config.Secret, config.InitialPassword);
                return Ok();

            case "sh" when line.Contains("> " + GitLabInstance.RestoredMarker, StringComparison.Ordinal):
                data.RestoredMarker = MarkerValue().Match(line).Groups[1].Value;
                Changes.Add("mark " + container.Name + " as restored from " + data.RestoredMarker);
                return Ok();

            case "rm":
            {
                var path = command[^1];

                if (!container.Scratch.Remove(path) && FileName(path, GitLabInstance.BackupFolder) is { } name && data.Archives.Remove(name))
                {
                    Changes.Add("remove " + name + " from " + container.Name);
                }

                return Ok();
            }

            case "find" when command[1] == GitLabInstance.BackupFolder:
            {
                var keep = command[^2];

                foreach (var name in data.Archives.Keys.Where(name => name != keep).ToList())
                {
                    data.Archives.Remove(name);
                    Changes.Add("remove " + name + " from " + container.Name);
                }

                return Ok();
            }

            case "chown" when FileName(command[^1], GitLabInstance.BackupFolder) is { } name && data.Archives.ContainsKey(name):
                data.ReadableByGitLab.Add(name);
                return Ok();

            default:
                return Fail("The stand-in for GitLab does not know the command: " + line);
        }
    }

    private CommandResult Rails(FakeContainer container, FakeConfig config, FakeData data, string script, ExecOptions options)
    {
        if (script == RailsScripts.RootPassword)
        {
            // GitLab's own code runs as a user that cannot read root's file: the first
            // password has to arrive on the input.
            var offered = options.Input?.Trim();

            return Ok("@@root=" + (!data.RootPasswordChanged && !string.IsNullOrEmpty(offered) && offered == config.InitialPassword ? "initial" : "changed"));
        }

        if (script == RailsScripts.ReadSettings)
        {
            return Ok("@@signup=" + Ruby(data.SignupEnabled), "@@ping=" + Ruby(data.ServicePing));
        }

        if (script == RailsScripts.Counts)
        {
            return Ok("@@projects=" + Text(data.Projects), "@@users=" + Text(data.Users), "@@variables=" + Text(data.Variables));
        }

        if (WriteSettings().Match(script) is { Success: true } write)
        {
            data.SignupEnabled = write.Groups[1].Value == "true";
            data.ServicePing = write.Groups[2].Value == "true";
            Changes.Add("settings of " + container.Name);

            return Ok("@@saved=true");
        }

        if (script.StartsWith("d = '", StringComparison.Ordinal))
        {
            var description = script[5..script.IndexOf('\'', 5)];
            var lines = new List<string> { "warning: something GitLab prints before the answer" };

            if (!data.Runners.TryGetValue(description, out var runner))
            {
                runner = new FakeRunner { Token = TestSecrets.RunnerToken[..^2] + (++_counter).ToString("00", CultureInfo.InvariantCulture) };
                data.Runners[description] = runner;
                Changes.Add("runner \"" + description + "\" in " + container.Name);
                lines.Add("@@created=true");
            }

            lines.Add("@@token=" + runner.Token);

            return new CommandResult(0, lines);
        }

        if (script == RailsScripts.TestProjectState)
        {
            return ProjectState(container, data);
        }

        if (script == RailsScripts.CreateTestProject)
        {
            return CreateProject(container, data, options.Input);
        }

        if (script == RailsScripts.StartTestPipeline)
        {
            if (data.TestProject is not { } project || !IsOurs(project))
            {
                return Ok("@@error=there is no test project");
            }

            return Ok("@@pipeline=" + Text(NewPipeline(project).Id));
        }

        if (script == RailsScripts.TestProjectResults)
        {
            return data.TestProject is not { } project
                ? Ok("@@project=none")
                : Ok(
                    "@@project=root/" + TestProjectContent.ProjectPath,
                    "@@nuget=" + string.Join('|', project.Libraries),
                    "@@generic=" + string.Join('|', project.Downloads),
                    "@@images=" + string.Join('|', project.Images),
                    "@@releases=" + string.Join('|', project.Releases),
                    "@@pagesurl=" + project.SiteUrl);
        }

        if (script == RailsScripts.RemoveTestProject)
        {
            if (data.TestProject is not { } project)
            {
                return Ok("@@removed=none");
            }

            if (!IsOurs(project))
            {
                return Ok("@@removed=foreign");
            }

            Sites.Remove(project.SiteUrl);
            data.TestProject = null;
            data.Projects--;
            data.Variables--;
            Changes.Add("removed the test project from " + container.Name);

            return Ok("@@removed=true");
        }

        if (RunnerOnline().Match(script) is { Success: true } online)
        {
            // A runner service that is running asks GitLab for work every few seconds.
            if (RunnerAsksForWork?.Invoke() is { } asking)
            {
                RunnerReports(asking.Url, asking.Token);
            }

            return Ok("@@online=" + Ruby(data.Runners.TryGetValue(online.Groups[1].Value, out var runner) && runner.InTouch));
        }

        return Fail("The stand-in for GitLab does not know the script: " + script);
    }

    // ----- the test project ----------------------------------------------------------

    private static readonly string[] PipelineJobs = ["tests", "variable", "library", "app", "container", "pages", "release"];

    private static bool IsOurs(FakeProject project) => project.Description.StartsWith(TestProjectContent.Mark, StringComparison.Ordinal);

    private CommandResult CreateProject(FakeContainer container, FakeData data, string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return Fail("JSON::ParserError: unexpected end of input");
        }

        using var json = JsonDocument.Parse(input);
        var root = json.RootElement;
        var lines = new List<string>();

        if (root.GetProperty("path").GetString() != TestProjectContent.ProjectPath)
        {
            return Fail("The stand-in for GitLab only knows the test project.");
        }

        if (data.TestProject is not { } project)
        {
            project = new FakeProject { Description = root.GetProperty("description").GetString()! };
            data.TestProject = project;
            data.Projects++;
            Changes.Add("test project in " + container.Name);
            lines.Add("@@created=true");
        }

        if (!project.Description.StartsWith(root.GetProperty("mark").GetString()!, StringComparison.Ordinal))
        {
            return Ok("@@error=foreign");
        }

        if (!project.HasVariable)
        {
            project.HasVariable = true;
            data.Variables++;
        }

        var changed = 0;

        foreach (var file in root.GetProperty("files").EnumerateArray())
        {
            var path = file.GetProperty("path").GetString()!;
            var content = file.GetProperty("content").GetString()!;

            if (!project.Files.TryGetValue(path, out var present) || present != content)
            {
                project.Files[path] = content;
                changed++;
            }
        }

        if (changed > 0)
        {
            project.Commits++;
            Changes.Add("commit to the test project in " + container.Name);
            NewPipeline(project);
            lines.Add("@@commit=made");
        }
        else
        {
            lines.Add("@@commit=none");
        }

        lines.Add("@@project=root/" + TestProjectContent.ProjectPath);
        lines.Add("@@url=" + container.Url + "/root/" + TestProjectContent.ProjectPath);

        return new CommandResult(0, lines);
    }

    private FakePipeline NewPipeline(FakeProject project)
    {
        var pipeline = new FakePipeline { Id = 40 + ++_pipelines, Number = project.Pipelines.Count + 1 };

        if (PipelineConfigError is { } error)
        {
            pipeline.Status = "failed";
            pipeline.ConfigError = error;
        }
        else
        {
            pipeline.Jobs.AddRange(PipelineJobs.Select(name => (name, "pending")));
        }

        project.Pipelines.Add(pipeline);

        return pipeline;
    }

    private CommandResult ProjectState(FakeContainer container, FakeData data)
    {
        if (data.TestProject is not { } project)
        {
            return Ok("@@project=none");
        }

        var lines = new List<string>
        {
            "@@project=root/" + TestProjectContent.ProjectPath,
            "@@url=" + container.Url + "/root/" + TestProjectContent.ProjectPath,
            "@@ours=" + Ruby(IsOurs(project))
        };

        if (project.Pipelines.LastOrDefault() is { } pipeline)
        {
            Advance(container, project, pipeline);

            lines.Add("@@pipeline=" + Text(pipeline.Id));
            lines.Add("@@number=" + Text(pipeline.Number));
            lines.Add("@@status=" + pipeline.Status);
            lines.Add("@@config=" + pipeline.ConfigError);
            lines.Add("@@jobs=" + string.Join('|', pipeline.Jobs.Select(job => job.Name)));

            foreach (var (name, status) in pipeline.Jobs)
            {
                lines.Add("@@job:" + name + "=" + status);

                if (status == "failed")
                {
                    lines.Add("@@log:" + name + ":0=$ dotnet nuget push");
                    lines.Add("@@log:" + name + ":1=error: Response status code does not indicate success: 404 (Not Found).");
                    lines.Add("@@log:" + name + ":2=ERROR: Job failed: exit code 1");
                }
            }
        }

        return new CommandResult(0, lines);
    }

    /// <summary>A pipeline moves on every time GitLab is asked about it, as long as a runner takes its jobs.</summary>
    private void Advance(FakeContainer container, FakeProject project, FakePipeline pipeline)
    {
        if (pipeline.Status is "success" or "failed" || !RunnerTakesJobs)
        {
            return;
        }

        pipeline.Looks++;

        if (pipeline.Looks < PipelineLooks)
        {
            pipeline.Status = "running";

            for (var index = 0; index < pipeline.Jobs.Count; index++)
            {
                pipeline.Jobs[index] = (pipeline.Jobs[index].Name, index < 2 ? "success" : index == 2 ? "running" : "created");
            }

            return;
        }

        var failed = false;

        for (var index = 0; index < pipeline.Jobs.Count; index++)
        {
            var name = pipeline.Jobs[index].Name;

            pipeline.Jobs[index] = (name, failed ? "skipped" : name == FailingJob ? "failed" : "success");
            failed |= name == FailingJob;
        }

        pipeline.Status = failed ? "failed" : "success";

        if (failed)
        {
            return;
        }

        var version = TestProjectContent.Version(pipeline.Number);

        void Publish(string what, Action publish)
        {
            if (PipelineForgets != what)
            {
                publish();
            }
        }

        Publish("library", () => project.Libraries.Add(TestProjectContent.Library + " " + version));
        Publish("download", () => project.Downloads.Add(TestProjectContent.Download + " " + version));
        Publish("image", () => project.Images.Add(TestProjectContent.Image + " " + version));
        Publish("release", () => project.Releases.Add("v" + version));
        Publish("site", () =>
        {
            // The address GitLab gives a site is its own business: only GitLab knows it.
            project.SiteUrl = "http://" + new Uri(container.Url).Host + ":8091/" + TestProjectContent.ProjectPath + "-1a2b3c";
            Sites[project.SiteUrl] = project.Files.GetValueOrDefault("site/index.html", string.Empty)
                .Replace("@VERSION@", version, StringComparison.Ordinal)
                .Replace("@SECRET@", project.HasVariable && PipelineForgets != "variable" ? "could be read" : "is missing", StringComparison.Ordinal);
        });
    }

    private CommandResult Restore(FakeContainer container, FakeData data, string id, ExecOptions options)
    {
        var name = id + GitLabInstance.BackupSuffix;

        if (!data.Archives.TryGetValue(name, out var content))
        {
            return Fail("The backup file " + name + " does not exist!");
        }

        if (!data.ReadableByGitLab.Contains(name))
        {
            return Fail("tar: " + name + ": Cannot open: Permission denied");
        }

        if (!options.Environment.Any(pair => pair is { Key: "GITLAB_ASSUME_YES", Value: "1" }))
        {
            return Fail("Do you want to continue (yes/no)? Quitting...");
        }

        if (!container.Stopped.IsSupersetOf(["puma", "sidekiq"]))
        {
            return Fail("Please stop puma and sidekiq before restoring: the database is in use.");
        }

        FakeArchive? archive;

        try
        {
            archive = JsonSerializer.Deserialize<FakeArchive>(content);
        }
        catch (JsonException)
        {
            archive = null;
        }

        if (archive is null)
        {
            return Fail("tar: This does not look like a tar archive");
        }

        if (archive.Version != Tag(container))
        {
            return Fail("GitLab version mismatch:", "Your current GitLab version (" + Tag(container) + ") differs from the GitLab version in the backup (" + archive.Version + ")!");
        }

        data.Projects = archive.Projects;
        data.Users = archive.Users;
        data.Variables = archive.Variables;
        data.EncryptedWith = archive.EncryptedWith;
        data.RootPasswordChanged = archive.RootPasswordChanged;
        data.SignupEnabled = archive.SignupEnabled;
        data.ServicePing = archive.ServicePing;
        data.Runners.Clear();

        foreach (var runner in archive.Runners)
        {
            data.Runners[runner.Key] = new FakeRunner { Token = Flip(runner.Value) };
        }

        Changes.Add("restore " + id + " into " + container.Name);

        // What the real program prints: a line for every statement, refusals that mean
        // nothing, and the few lines that say what happened.
        var lines = new List<string>
        {
            "2026-01-15 12:00:00 UTC -- Unpacking backup ... done",
            "2026-01-15 12:00:01 UTC -- Restoring database ... ",
            "ERROR:  must be owner of extension pg_trgm",
            "ERROR:  must be owner of extension btree_gist",
            "ERROR:  must be owner of extension amcheck",
            "SET",
            "ALTER TABLE",
            "ALTER TABLE",
            "WARNING:  no privileges could be revoked for \"public\"",
            "2026-01-15 12:00:09 UTC -- Restoring database ... done",
            "2026-01-15 12:00:12 UTC -- Restore task is done."
        };

        if (RestoreError is { } error)
        {
            lines.Insert(5, "ERROR:  " + error);
        }

        return new CommandResult(0, lines);
    }

    private void Start(FakeContainer container)
    {
        container.State = FallsOver ? "restarting" : "running";

        // A container that was configured before goes through "starting"; a new one is
        // called healthy at once and answers only after it has configured itself.
        container.StartingFor = container.Configured ? StartupLooks : 0;
        container.ConfiguringFor = container.Configured ? 0 : StartupLooks;
        container.Stopped.Clear();
    }

    private string? Read(FakeContainer container, string path)
    {
        if (container.Scratch.TryGetValue(path, out var scratch))
        {
            return scratch;
        }

        return FileName(path, GitLabInstance.BackupFolder) is { } name
            && Volumes[container.DataVolume].Data.Archives.TryGetValue(name, out var archive)
            ? archive
            : null;
    }

    /// <summary>
    /// What a value encrypted with a secret looks like in the data: it names the secret it
    /// needs without being it. The data and its backups never hold the secret itself.
    /// </summary>
    public static string Seal(string secret) =>
        "sealed-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)))[..16];

    /// <summary>A token as the database keeps it: not in the clear.</summary>
    private static string Flip(string text) => new([.. text.Reverse()]);

    private static string? FileName(string path, string folder) =>
        path.StartsWith(folder + "/", StringComparison.Ordinal) ? path[(folder.Length + 1)..] : null;

    private static string Tag(FakeContainer container) => container.Image[(container.Image.LastIndexOf(':') + 1)..];

    private static string Value(Regex pattern, string text) => pattern.Match(text).Groups[1].Value;

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Ruby(bool value) => value ? "true" : "false";

    private static CommandResult Ok(params string[] lines) => new(0, lines);

    private static CommandResult Fail(params string[] lines) => new(1, lines);

    private static string Mounted(string text, string mount) =>
        MountLine().Matches(text).FirstOrDefault(match => match.Groups[2].Value == mount)?.Groups[1].Value ?? string.Empty;

    [GeneratedRegex(@"^\s+- ([A-Za-z0-9_]+):(/\S+)$", RegexOptions.Multiline)]
    private static partial Regex MountLine();

    [GeneratedRegex(@"puma\['worker_processes'\] = (\d+)")]
    private static partial Regex WorkersLine();

    [GeneratedRegex(@"^\s+container_name: (\S+)$", RegexOptions.Multiline)]
    private static partial Regex ContainerName();

    [GeneratedRegex(@"^\s+image: (\S+)$", RegexOptions.Multiline)]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"^\s+external_url '([^']+)'$", RegexOptions.Multiline)]
    private static partial Regex UrlLine();

    [GeneratedRegex(@"^\s+- '(?:127\.0\.0\.1:)?(\d+):\d+'$", RegexOptions.Multiline)]
    private static partial Regex PortLine();

    [GeneratedRegex(@"^\s+name: (\S+)$", RegexOptions.Multiline)]
    private static partial Regex AnyVolumeLine();

    [GeneratedRegex(@"signup_enabled: (true|false), usage_ping_enabled: (true|false)")]
    private static partial Regex WriteSettings();

    [GeneratedRegex(@"^r = Ci::Runner\.instance_type\.find_by\(description: '([^']+)'\); puts '@@online='")]
    private static partial Regex RunnerOnline();

    [GeneratedRegex(@"printf '%s' '([^']+)'")]
    private static partial Regex MarkerValue();
}
