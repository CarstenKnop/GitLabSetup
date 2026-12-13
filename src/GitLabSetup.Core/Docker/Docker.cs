using System.Globalization;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Docker;

/// <param name="ServerVersion">Version of the Docker engine.</param>
/// <param name="OsType">"linux" when Docker runs Linux containers, which GitLab needs.</param>
/// <param name="Cpus">Processors Docker may use.</param>
/// <param name="MemoryBytes">Memory Docker may use.</param>
/// <summary>Reads the column "MEM USAGE / LIMIT" of <c>docker stats</c>: "10.6GiB / 15.49GiB".</summary>
public static partial class MemoryUsage
{
    /// <summary>The sum of what the lines say is in use; null when no line could be read.</summary>
    public static long? Sum(IEnumerable<string> lines)
    {
        long? sum = null;

        foreach (var line in lines)
        {
            if (Used().Match(line) is { Success: true } match
                && double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                sum = (sum ?? 0) + (long)(number * Factor(match.Groups[2].Value));
            }
        }

        return sum;
    }

    private static double Factor(string unit) => unit.ToUpperInvariant() switch
    {
        "B" => 1,
        "KIB" or "KB" => 1024,
        "MIB" or "MB" => 1024d * 1024,
        "GIB" or "GB" => 1024d * 1024 * 1024,
        _ => 1024d * 1024 * 1024 * 1024
    };

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*([0-9]+(?:\.[0-9]+)?)\s*(B|KiB|MiB|GiB|TiB|kB|MB|GB|TB)\s*/", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Used();
}

public sealed record EngineInfo(string ServerVersion, string OsType, int Cpus, long MemoryBytes)
{
    public bool RunsLinuxContainers => string.Equals(OsType, "linux", StringComparison.OrdinalIgnoreCase);
}

/// <param name="Image">The image the container was created from, tag included.</param>
/// <param name="State">Docker's word: created, running, restarting, exited, paused, dead.</param>
/// <param name="Health">healthy, starting, unhealthy - or "none" when the image defines no health check.</param>
public sealed record ContainerInfo(string Image, string State, string Health)
{
    public bool IsRunning => State == "running";

    public bool IsHealthy => IsRunning && Health == "healthy";
}

/// <summary>How one command inside a container is run.</summary>
public sealed record ExecOptions
{
    public string Purpose { get; init; } = string.Empty;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>False when the output may carry a secret.</summary>
    public bool LogOutput { get; init; } = true;

    /// <summary>Environment for the command. Names and values are fixed by the application, never typed by the person.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Environment { get; init; } = [];

    public Action<string>? OnLine { get; init; }

    /// <summary>
    /// Text written to the command's input, which is then closed. This is how a secret
    /// reaches a command: it is on no command line and in no log.
    /// </summary>
    public string? Input { get; init; }
}

/// <summary>
/// Docker on this computer. Everything the steps do to containers, images and volumes goes
/// through here, so a test can stand in for Docker - and for the GitLab inside it.
/// </summary>
public interface IDocker
{
    /// <summary>True when the docker program itself is on this computer.</summary>
    Task<bool> IsInstalledAsync(CancellationToken cancellationToken);

    /// <summary>The running engine, or null when Docker is installed but not started.</summary>
    Task<EngineInfo?> EngineAsync(CancellationToken cancellationToken);

    Task<ContainerInfo?> ContainerAsync(string name, CancellationToken cancellationToken);

    /// <summary>The memory all running containers use together, in bytes; null when Docker did not say.</summary>
    Task<long?> MemoryInUseAsync(CancellationToken cancellationToken);

    Task<bool> ImageExistsAsync(string image, CancellationToken cancellationToken);

    Task<CommandResult> PullAsync(string image, Action<string>? onLine, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> VolumesAsync(CancellationToken cancellationToken);

    Task<CommandResult> ComposeUpAsync(string composeFile, string project, Action<string>? onLine, CancellationToken cancellationToken);

    Task<CommandResult> ComposeDownAsync(string composeFile, string project, bool removeVolumes, CancellationToken cancellationToken);

    Task<CommandResult> ExecAsync(string container, IReadOnlyList<string> command, ExecOptions options, CancellationToken cancellationToken);

    Task<CommandResult> CopyOutAsync(string container, string containerPath, string localPath, CancellationToken cancellationToken);

    Task<CommandResult> CopyInAsync(string localPath, string container, string containerPath, CancellationToken cancellationToken);

    /// <summary>
    /// Unpacks a tar archive into a volume, using a short-lived container of the given
    /// image. This is how the saved configuration reaches a volume before GitLab starts
    /// for the first time, so GitLab never invents new secrets of its own.
    /// </summary>
    Task<CommandResult> ExtractIntoVolumeAsync(string image, string volume, string mountPath, string tarFile, CancellationToken cancellationToken);

    Task<CommandResult> RestartAsync(string container, CancellationToken cancellationToken);

    Task<CommandResult> LogsAsync(string container, int tail, CancellationToken cancellationToken);

    Task<CommandResult> RemoveContainerAsync(string name, CancellationToken cancellationToken);

    Task<CommandResult> RemoveVolumeAsync(string name, CancellationToken cancellationToken);
}

public sealed class DockerCli(IProcessRunner runner) : IDocker
{
    private const string Docker = "docker";

    public async Task<bool> IsInstalledAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunAsync("Is Docker installed", TimeSpan.FromSeconds(30), null, cancellationToken, "--version").ConfigureAwait(false);
            return result.Ok;
        }
        catch (CommandNotFoundException)
        {
            return false;
        }
    }

    public async Task<EngineInfo?> EngineAsync(CancellationToken cancellationToken)
    {
        CommandResult result;

        try
        {
            result = await RunAsync("Is the Docker engine running", TimeSpan.FromSeconds(45), null, cancellationToken,
                "info", "--format", "{{.ServerVersion}}|{{.OSType}}|{{.NCPU}}|{{.MemTotal}}").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CommandNotFoundException or TimeoutException)
        {
            return null;
        }

        if (!result.Ok)
        {
            return null;
        }

        // With the engine down the client still prints the template with empty fields.
        var line = result.Lines.LastOrDefault(text => text.Count(c => c == '|') == 3);
        var parts = line?.Split('|');

        if (parts is null || parts[0].Length == 0)
        {
            return null;
        }

        _ = int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cpus);
        _ = long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var memory);

        return new EngineInfo(parts[0], parts[1], cpus, memory);
    }

    public async Task<ContainerInfo?> ContainerAsync(string name, CancellationToken cancellationToken)
    {
        var result = await RunAsync("Look at container " + name, TimeSpan.FromSeconds(45), null, cancellationToken,
            "inspect", "--type", "container", "--format",
            "{{.Config.Image}}|{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}", name).ConfigureAwait(false);

        if (!result.Ok)
        {
            return null;
        }

        var parts = result.Lines.LastOrDefault(text => text.Count(c => c == '|') == 2)?.Split('|');

        return parts is null ? null : new ContainerInfo(parts[0], parts[1], parts[2]);
    }

    public async Task<long?> MemoryInUseAsync(CancellationToken cancellationToken)
    {
        CommandResult result;

        try
        {
            result = await RunAsync("How much memory do the containers use", TimeSpan.FromSeconds(60), null, cancellationToken,
                "stats", "--no-stream", "--format", "{{.MemUsage}}").ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }

        return result.Ok ? MemoryUsage.Sum(result.Lines) : null;
    }

    public async Task<bool> ImageExistsAsync(string image, CancellationToken cancellationToken) =>
        (await RunAsync("Is the image here", TimeSpan.FromSeconds(45), null, cancellationToken,
            "image", "inspect", "--format", "{{.Id}}", image).ConfigureAwait(false)).Ok;

    public Task<CommandResult> PullAsync(string image, Action<string>? onLine, CancellationToken cancellationToken) =>
        RunAsync("Download " + image, TimeSpan.FromHours(2), onLine, cancellationToken, "pull", image);

    public async Task<IReadOnlyList<string>> VolumesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync("List volumes", TimeSpan.FromSeconds(45), null, cancellationToken,
            "volume", "ls", "--format", "{{.Name}}").ConfigureAwait(false);

        return result.Ok ? [.. result.Lines.Select(line => line.Trim()).Where(line => line.Length > 0)] : [];
    }

    public Task<CommandResult> ComposeUpAsync(string composeFile, string project, Action<string>? onLine, CancellationToken cancellationToken) =>
        RunAsync("Start " + project, TimeSpan.FromHours(2), onLine, cancellationToken,
            "compose", "-p", project, "-f", composeFile, "up", "-d");

    public Task<CommandResult> ComposeDownAsync(string composeFile, string project, bool removeVolumes, CancellationToken cancellationToken)
    {
        string[] arguments = removeVolumes
            ? ["compose", "-p", project, "-f", composeFile, "down", "-v"]
            : ["compose", "-p", project, "-f", composeFile, "down"];

        return RunAsync("Remove " + project, TimeSpan.FromMinutes(10), null, cancellationToken, arguments);
    }

    public Task<CommandResult> ExecAsync(string container, IReadOnlyList<string> command, ExecOptions options, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "exec" };

        if (options.Input is not null)
        {
            arguments.Add("-i");
        }

        foreach (var pair in options.Environment)
        {
            arguments.Add("-e");
            arguments.Add(pair.Key + "=" + pair.Value);
        }

        arguments.Add(container);
        arguments.AddRange(command);

        var spec = new CommandSpec(Docker, arguments)
        {
            Purpose = options.Purpose,
            Timeout = options.Timeout,
            LogOutput = options.LogOutput,
            Input = options.Input
        };

        return runner.RunAsync(spec, options.OnLine, cancellationToken);
    }

    public Task<CommandResult> CopyOutAsync(string container, string containerPath, string localPath, CancellationToken cancellationToken) =>
        RunAsync("Copy out of " + container, TimeSpan.FromHours(6), null, cancellationToken,
            "cp", container + ":" + containerPath, localPath);

    public Task<CommandResult> CopyInAsync(string localPath, string container, string containerPath, CancellationToken cancellationToken) =>
        RunAsync("Copy into " + container, TimeSpan.FromHours(6), null, cancellationToken,
            "cp", localPath, container + ":" + containerPath);

    public Task<CommandResult> ExtractIntoVolumeAsync(string image, string volume, string mountPath, string tarFile, CancellationToken cancellationToken)
    {
        var spec = new CommandSpec(Docker,
        [
            "run", "--rm", "-i", "-v", volume + ":" + mountPath, "--entrypoint", "tar", image, "-xf", "-", "-C", "/"
        ])
        {
            Purpose = "Put the saved configuration into " + volume,
            Timeout = TimeSpan.FromMinutes(10),
            InputFile = tarFile
        };

        return runner.RunAsync(spec, null, cancellationToken);
    }

    public Task<CommandResult> RestartAsync(string container, CancellationToken cancellationToken) =>
        RunAsync("Restart " + container, TimeSpan.FromMinutes(10), null, cancellationToken, "restart", container);

    /// <summary>
    /// The container's own log. Not written to the diagnostic log as it is: it holds
    /// thousands of lines of every part of GitLab; the caller passes on what matters.
    /// </summary>
    public Task<CommandResult> LogsAsync(string container, int tail, CancellationToken cancellationToken) =>
        runner.RunAsync(
            new CommandSpec(Docker, ["logs", "--tail", tail.ToString(CultureInfo.InvariantCulture), container])
            {
                Purpose = "Read the log of " + container,
                Timeout = TimeSpan.FromSeconds(45),
                LogOutput = false
            },
            null,
            cancellationToken);

    public Task<CommandResult> RemoveContainerAsync(string name, CancellationToken cancellationToken) =>
        RunAsync("Remove container " + name, TimeSpan.FromMinutes(5), null, cancellationToken, "rm", "-f", name);

    public Task<CommandResult> RemoveVolumeAsync(string name, CancellationToken cancellationToken) =>
        RunAsync("Remove volume " + name, TimeSpan.FromMinutes(5), null, cancellationToken, "volume", "rm", name);

    private Task<CommandResult> RunAsync(string purpose, TimeSpan timeout, Action<string>? onLine, CancellationToken cancellationToken, params string[] arguments) =>
        runner.RunAsync(new CommandSpec(Docker, arguments) { Purpose = purpose, Timeout = timeout }, onLine, cancellationToken);
}
