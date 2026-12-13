using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Runner;

/// <summary>Where the official runner program comes from.</summary>
public interface IRunnerDownloads
{
    /// <summary>The runner version that belongs to a GitLab version: same major and minor number, newest patch.</summary>
    Task<string> VersionForAsync(GitLabVersion gitlab, CancellationToken cancellationToken);

    /// <summary>The published SHA-256 fingerprint of the Windows program for that version.</summary>
    Task<string> ChecksumAsync(string version, CancellationToken cancellationToken);

    Task DownloadAsync(string version, string toPath, Action<long, long?>? onBytes, CancellationToken cancellationToken);
}

public sealed class RunnerDownloadException(string message) : Exception(message);

/// <summary>
/// Fetches <c>gitlab-runner-windows-amd64.exe</c> from GitLab's own download location and
/// the list of fingerprints published beside it.
/// </summary>
public sealed partial class RunnerDownloads(HttpClient http, IAppLog log) : IRunnerDownloads
{
    private const string Source = "Runner";

    public const string FileName = "gitlab-runner-windows-amd64.exe";

    /// <summary>The address GitLab's installation instructions for Windows give.</summary>
    public const string DownloadHost = "s3.dualstack.us-east-1.amazonaws.com";

    private const string Bucket = "/gitlab-runner-downloads";

    public static readonly Uri Releases = new("https://gitlab.com/api/v4/projects/gitlab-org%2Fgitlab-runner/releases?per_page=100");

    public static Uri Binary(string version) => new("https://" + DownloadHost + Bucket + "/v" + Checked(version) + "/binaries/" + FileName);

    public static Uri Checksums(string version) => new("https://" + DownloadHost + Bucket + "/v" + Checked(version) + "/release.sha256");

    public async Task<string> VersionForAsync(GitLabVersion gitlab, CancellationToken cancellationToken)
    {
        var fallback = string.Create(CultureInfo.InvariantCulture, $"{gitlab.Major}.{gitlab.Minor}.0");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            var body = await http.GetStringAsync(Releases, timeout.Token).ConfigureAwait(false);

            return Newest(body, gitlab.Major, gitlab.Minor) ?? fallback;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            log.Warning(Source, "The list of runner releases could not be fetched (" + ex.Message + "); using " + fallback + ".");
            return fallback;
        }
    }

    public async Task<string> ChecksumAsync(string version, CancellationToken cancellationToken)
    {
        string body;

        try
        {
            body = await http.GetStringAsync(Checksums(version), cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new RunnerDownloadException("The list of fingerprints for runner " + version + " could not be fetched: " + ex.Message);
        }

        return ChecksumIn(body)
            ?? throw new RunnerDownloadException("The published list of fingerprints for runner " + version + " does not mention " + FileName + ".");
    }

    public async Task DownloadAsync(string version, string toPath, Action<long, long?>? onBytes, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(Binary(version), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new RunnerDownloadException(
                    "The download of runner " + version + " was answered with "
                    + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ".");
            }

            var folder = Path.GetDirectoryName(toPath);

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var length = response.Content.Headers.ContentLength;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(toPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);

            var buffer = new byte[1024 * 1024];
            long total = 0;
            int read;

            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
                onBytes?.Invoke(total, length);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new RunnerDownloadException("The download of runner " + version + " failed: " + ex.Message);
        }
    }

    internal static string? Newest(string releasesJson, int major, int minor)
    {
        using var document = JsonDocument.Parse(releasesJson);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var best = -1;

        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (!release.TryGetProperty("tag_name", out var tag))
            {
                continue;
            }

            var match = ReleaseTag().Match(tag.GetString() ?? string.Empty);

            if (match.Success
                && int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) == major
                && int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) == minor)
            {
                best = Math.Max(best, int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
            }
        }

        return best < 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{best}");
    }

    internal static string? ChecksumIn(string list)
    {
        foreach (var line in list.Split('\n'))
        {
            var match = ChecksumLine().Match(line.Trim());

            if (match.Success)
            {
                return match.Groups[1].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    private static string Checked(string version) =>
        VersionPattern().IsMatch(version) ? version : throw new ArgumentException("Not a runner version: " + version, nameof(version));

    [GeneratedRegex(@"^v(\d+)\.(\d+)\.(\d+)$")]
    private static partial Regex ReleaseTag();

    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(?:\S*/)?gitlab-runner-windows-amd64\.exe$")]
    private static partial Regex ChecksumLine();

    [GeneratedRegex(@"^\d{1,3}\.\d{1,3}\.\d{1,3}$")]
    private static partial Regex VersionPattern();
}

/// <summary>Writes and reads the runner's own configuration file.</summary>
public static partial class RunnerConfig
{
    public const int Concurrent = 4;
    public const string JobImage = "alpine:latest";

    /// <summary>The name the runner is listed under in GitLab. Also how a later run finds it again.</summary>
    public static string Description(string machine)
    {
        var clean = new string([.. machine.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '-')]);

        return "GitLab Setup runner on " + (clean.Length == 0 ? "this-computer" : clean[..Math.Min(clean.Length, 30)]);
    }

    /// <summary>
    /// The configuration file. The token is written here and nowhere else.
    /// <para>
    /// Jobs run in Linux containers. Inside a container the computer's own name does not
    /// lead back to the computer, so the name is mapped to Docker's gateway to the host;
    /// with "localhost" Git is told to clone through Docker's own name for the host.
    /// </para>
    /// </summary>
    public static string Render(string description, string token, InstallOptions options)
    {
        if (token.Any(c => c is '"' or '\\' or '\r' or '\n'))
        {
            throw new ArgumentException("The token contains characters that cannot be written to the configuration.", nameof(token));
        }

        var local = string.Equals(options.Hostname, "localhost", StringComparison.OrdinalIgnoreCase);
        var text = new StringBuilder();

        void Line(string line) => text.Append(line).Append("\r\n");

        Line("# Written by GitLab Setup.");
        Line("concurrent = " + Concurrent.ToString(CultureInfo.InvariantCulture));
        Line("check_interval = 0");
        Line(string.Empty);
        Line("[[runners]]");
        Line("  name = \"" + description + "\"");
        Line("  url = \"" + options.ExternalUrl + "\"");

        if (local)
        {
            Line("  clone_url = \"http://host.docker.internal" + (options.WebPort == 80 ? string.Empty : ":" + options.WebPort.ToString(CultureInfo.InvariantCulture)) + "\"");
        }

        Line("  token = \"" + token + "\"");
        Line("  executor = \"docker\"");
        Line("  [runners.docker]");
        Line("    image = \"" + JobImage + "\"");
        Line("    privileged = false");
        Line("    volumes = [\"/cache\"]");

        if (!local)
        {
            Line("    extra_hosts = [\"" + options.Hostname + ":host-gateway\"]");
        }

        return text.ToString();
    }

    public static string? TokenIn(string toml) => First(TokenLine(), toml);

    public static string? UrlIn(string toml) => First(UrlLine(), toml);

    private static string? First(Regex pattern, string toml)
    {
        var match = pattern.Match(toml);

        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^\s*token\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex TokenLine();

    [GeneratedRegex(@"^\s*url\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex UrlLine();
}

public enum ServiceState
{
    NotInstalled,
    Stopped,
    Running,

    /// <summary>Starting or stopping right now.</summary>
    Changing
}

/// <summary>The runner as a Windows service.</summary>
public interface IRunnerService
{
    Task<ServiceState> StateAsync(CancellationToken cancellationToken);

    /// <summary>Version of the runner program in the runner folder, or null when it is not there.</summary>
    Task<string?> InstalledVersionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Installs the service if needed and starts or restarts it. Needs administrator
    /// rights: Windows asks the person first.
    /// </summary>
    /// <exception cref="ElevationDeclinedException">The person answered No.</exception>
    Task<bool> InstallAndStartAsync(CancellationToken cancellationToken);
}

public sealed partial class WindowsRunnerService(IProcessRunner runner, IElevatedRunner elevated, Locations locations) : IRunnerService
{
    public const string ServiceName = "gitlab-runner";

    /// <summary>The switch that tells a second, elevated copy of this application to set the service up.</summary>
    public const string ElevatedSwitch = "--runner-service";

    public Task<ServiceState> StateAsync(CancellationToken cancellationToken) => StateAsync(runner, cancellationToken);

    public async Task<string?> InstalledVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await runner.RunAsync(
                new CommandSpec(locations.RunnerExecutable, ["--version"]) { Purpose = "Which runner is installed", Timeout = TimeSpan.FromSeconds(30) },
                null, cancellationToken).ConfigureAwait(false);

            foreach (var line in result.Lines)
            {
                var match = VersionLine().Match(line);

                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }

            return null;
        }
        catch (CommandNotFoundException)
        {
            return null;
        }
    }

    public async Task<bool> InstallAndStartAsync(CancellationToken cancellationToken)
    {
        // The copy on the local disk, not the one this was started from: that may sit on
        // a network drive, which the administrator side of Windows cannot see.
        var exit = await elevated.RunAsync(locations.InstalledExecutable, [ElevatedSwitch, locations.RunnerFolder], cancellationToken).ConfigureAwait(false);

        return exit == 0;
    }

    internal static async Task<ServiceState> StateAsync(IProcessRunner runner, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            new CommandSpec("sc.exe", ["query", ServiceName]) { Purpose = "Is the runner service there", Timeout = TimeSpan.FromSeconds(30) },
            null, cancellationToken).ConfigureAwait(false);

        if (!result.Ok)
        {
            return ServiceState.NotInstalled;
        }

        // The labels are translated on a non-English Windows; the state words are not.
        foreach (var line in result.Lines)
        {
            var match = StateLine().Match(line);

            if (match.Success)
            {
                return match.Groups[1].Value switch
                {
                    "RUNNING" => ServiceState.Running,
                    "STOPPED" => ServiceState.Stopped,
                    _ => ServiceState.Changing
                };
            }
        }

        return ServiceState.Changing;
    }

    /// <summary>
    /// What the elevated copy of the application does: install the service when it is
    /// missing, then start it - or restart it, so a changed configuration takes effect.
    /// </summary>
    public static async Task<int> SetUpAsync(IProcessRunner runner, string runnerFolder, IAppLog log, CancellationToken cancellationToken)
    {
        const string Source = "Runner";

        var program = Path.Combine(runnerFolder, "gitlab-runner.exe");
        var config = Path.Combine(runnerFolder, "config.toml");

        if (!File.Exists(program) || !File.Exists(config))
        {
            log.Error(Source, "The runner program or its configuration is not in " + runnerFolder + ".");
            return 2;
        }

        async Task<CommandResult> Run(params string[] arguments) =>
            await runner.RunAsync(new CommandSpec(program, arguments) { Purpose = "Runner service", Timeout = TimeSpan.FromMinutes(2) }, null, cancellationToken).ConfigureAwait(false);

        var state = await StateAsync(runner, cancellationToken).ConfigureAwait(false);

        if (state == ServiceState.NotInstalled)
        {
            var install = await Run("install", "--working-directory", runnerFolder, "--config", config).ConfigureAwait(false);

            if (!install.Ok)
            {
                log.Error(Source, "The service could not be installed: " + install.Tail());
                return 3;
            }

            log.Success(Source, "The runner service was installed.");
        }

        var start = await Run(state == ServiceState.Running ? "restart" : "start").ConfigureAwait(false);

        if (!start.Ok)
        {
            log.Error(Source, "The service could not be started: " + start.Tail());
            return 4;
        }

        log.Success(Source, "The runner service is running.");
        return 0;
    }

    [GeneratedRegex(@":\s*\d+\s+(RUNNING|STOPPED|START_PENDING|STOP_PENDING|CONTINUE_PENDING|PAUSE_PENDING|PAUSED)\b")]
    private static partial Regex StateLine();

    [GeneratedRegex(@"^Version:\s*(\d+\.\d+\.\d+)")]
    private static partial Regex VersionLine();
}
