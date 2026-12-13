using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;

namespace GitLabSetup.Core.Tests.Fakes;

/// <summary>This computer: its size, its name, and which ports are taken.</summary>
public sealed class FakeMachine(FakeDocker docker) : IMachine
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    public string Name { get; set; } = "workshop";

    public string UserId => Name.ToUpperInvariant() + "\\builder";

    public int Build { get; set; } = 26100;

    public int Cores { get; set; } = 24;

    public long MemoryBytes { get; set; } = 32 * Gigabyte;

    public long? FreeDiskBytes { get; set; } = 230 * Gigabyte;

    public MachineReport Read(string homeFolder) =>
        new(Name, "Microsoft Windows 10.0." + Build, true, true, Build, Cores, MemoryBytes, FreeDiskBytes, Path.GetPathRoot(homeFolder) ?? string.Empty);

    /// <summary>A port is taken by another program, or by a container that is running.</summary>
    public bool PortInUse(int port) => docker.BusyPorts.Contains(port) || docker.PublishedPorts.Contains(port);
}

/// <summary>The Docker Desktop application. Starting it brings the engine up a little later.</summary>
public sealed class FakeDockerDesktop(FakeDocker docker) : IDockerDesktop
{
    public bool IsInstalled { get; set; } = true;

    public bool StartsAtSignIn { get; set; }

    /// <summary>False for a Docker Desktop that sits at its terms and never brings the engine up.</summary>
    public bool Works { get; set; } = true;

    public int Starts { get; private set; }

    public void EnableStartAtSignIn() => StartsAtSignIn = true;

    public bool Start()
    {
        Starts++;

        if (IsInstalled && Works)
        {
            docker.StartEngineAfter(2);
        }

        return IsInstalled;
    }
}

/// <summary>Programs started on this computer. Each program a test expects is given an answer; any other is "not found".</summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    public Dictionary<string, Func<CommandSpec, CommandResult>> Programs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CommandSpec> Started { get; } = [];

    public Task<CommandResult> RunAsync(CommandSpec spec, Action<string>? onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Started.Add(spec);

        if (!Programs.TryGetValue(spec.FileName, out var program))
        {
            throw new CommandNotFoundException(spec.FileName);
        }

        var result = program(spec);

        foreach (var line in result.Lines)
        {
            onLine?.Invoke(line);
        }

        return Task.FromResult(result);
    }
}

public sealed class FakeVersionCatalog : IVersionCatalog
{
    public List<GitLabVersion> Versions { get; } = [new(19, 6, 1), new(19, 6, 0), new(19, 5, 4)];

    public int Asked { get; private set; }

    public Task<IReadOnlyList<GitLabVersion>> AvailableAsync(CancellationToken cancellationToken)
    {
        Asked++;

        return Task.FromResult<IReadOnlyList<GitLabVersion>>([.. Versions]);
    }
}

/// <summary>GitLab's download location for the runner program.</summary>
public sealed class FakeRunnerDownloads(FakeFileSystem files) : IRunnerDownloads
{
    /// <summary>True when what arrives is not what the published fingerprint describes.</summary>
    public bool Tampered { get; set; }

    public int Downloads { get; private set; }

    public static string Program(string version) => "gitlab-runner " + version + " (not a real program)";

    public Task<string> VersionForAsync(GitLabVersion gitlab, CancellationToken cancellationToken) =>
        Task.FromResult(gitlab.Major + "." + gitlab.Minor + ".2");

    public async Task<string> ChecksumAsync(string version, CancellationToken cancellationToken)
    {
        var scratch = new FakeFileSystem().Put(@"C:\x", Program(version));

        return await scratch.Sha256Async(@"C:\x", cancellationToken);
    }

    public Task DownloadAsync(string version, string toPath, Action<long, long?>? onBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var content = Program(version) + (Tampered ? " with something added" : string.Empty);

        files.Put(toPath, content);
        onBytes?.Invoke(content.Length, content.Length);
        Downloads++;

        return Task.CompletedTask;
    }
}

/// <summary>
/// The runner as a Windows service. Installing it needs the answer Yes to a Windows
/// prompt; once it runs, it reports to the GitLab named in its configuration.
/// </summary>
public sealed class FakeRunnerService(FakeFileSystem files, FakeDocker docker, Locations locations) : IRunnerService
{
    public ServiceState State { get; set; } = ServiceState.NotInstalled;

    /// <summary>The person answers No to the prompt.</summary>
    public bool Decline { get; set; }

    /// <summary>The service starts but never reaches GitLab.</summary>
    public bool Deaf { get; set; }

    public int Prompts { get; private set; }

    public Task<ServiceState> StateAsync(CancellationToken cancellationToken) => Task.FromResult(State);

    public Task<string?> InstalledVersionAsync(CancellationToken cancellationToken)
    {
        if (!files.FileExists(locations.RunnerExecutable))
        {
            return Task.FromResult<string?>(null);
        }

        var words = files.ReadAllText(locations.RunnerExecutable).Split(' ');

        return Task.FromResult<string?>(words.Length > 1 ? words[1] : null);
    }

    public Task<bool> InstallAndStartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Prompts++;

        if (Decline)
        {
            throw new ElevationDeclinedException();
        }

        // Windows starts the installed copy of the application; without it nothing happens.
        if (!files.FileExists(locations.InstalledExecutable)
            || !files.FileExists(locations.RunnerExecutable)
            || !files.FileExists(locations.RunnerConfig))
        {
            return Task.FromResult(false);
        }

        State = ServiceState.Running;
        docker.RunnerAsksForWork = Asking;

        return Task.FromResult(true);
    }

    private (string Url, string Token)? Asking()
    {
        if (State != ServiceState.Running || Deaf || !files.FileExists(locations.RunnerConfig))
        {
            return null;
        }

        var toml = files.ReadAllText(locations.RunnerConfig);

        return RunnerConfig.TokenIn(toml) is { } token && RunnerConfig.UrlIn(toml) is { } url ? (url, token) : null;
    }
}

public sealed class FakeScheduledTasks : IScheduledTasks
{
    public Dictionary<string, ScheduledTask> Tasks { get; } = new(StringComparer.Ordinal);

    /// <summary>Windows takes the task and then does not have it.</summary>
    public bool Forgetful { get; set; }

    public int Created { get; private set; }

    public Task<ScheduledTask?> FindAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(Tasks.GetValueOrDefault(name));

    public Task CreateAsync(ScheduledTask task, CancellationToken cancellationToken)
    {
        Created++;

        if (!Forgetful)
        {
            Tasks[task.Name] = task;
        }

        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Tasks.Remove(name));
}

/// <summary>A web address answers when a healthy GitLab stands behind it.</summary>
public sealed class FakeWebProbe(FakeDocker docker) : IWebProbe
{
    /// <summary>When set, this is the answer whatever is asked.</summary>
    public int? Always { get; set; }

    public bool Silent { get; set; }

    public List<Uri> Asked { get; } = [];

    public Task<int?> StatusAsync(Uri address, CancellationToken cancellationToken)
    {
        Asked.Add(address);

        return Task.FromResult(Silent ? null : Always ?? (docker.Answers(address) ? 200 : (int?)null));
    }

    public Task<string?> TextAsync(Uri address, CancellationToken cancellationToken)
    {
        Asked.Add(address);

        return Task.FromResult(!Silent && docker.Sites.TryGetValue(address.ToString().TrimEnd('/'), out var text) ? text : null);
    }
}
