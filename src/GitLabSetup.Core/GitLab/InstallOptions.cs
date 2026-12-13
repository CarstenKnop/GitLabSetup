using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GitLabSetup.Core.GitLab;

/// <summary>A released version of GitLab, as the image tags name it: 19.6.1-ee.0.</summary>
public sealed partial record GitLabVersion(int Major, int Minor, int Patch) : IComparable<GitLabVersion>
{
    public const string Repository = "gitlab/gitlab-ee";

    /// <summary>The tag of the Enterprise Edition image for this version.</summary>
    public string Tag => Number + "-ee.0";

    public string Number => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    public string Image => Repository + ":" + Tag;

    public int CompareTo(GitLabVersion? other) =>
        other is null ? 1 : (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));

    public override string ToString() => Number;

    public static bool operator <(GitLabVersion left, GitLabVersion right) => left.CompareTo(right) < 0;

    public static bool operator <=(GitLabVersion left, GitLabVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >(GitLabVersion left, GitLabVersion right) => left.CompareTo(right) > 0;

    public static bool operator >=(GitLabVersion left, GitLabVersion right) => left.CompareTo(right) >= 0;

    /// <summary>Reads "19.6.1-ee.0". Anything else - latest, nightly, release candidates - is not a version to pin.</summary>
    public static GitLabVersion? FromTag(string? tag)
    {
        var match = TagPattern().Match(tag ?? string.Empty);

        return match.Success
            ? new GitLabVersion(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>Reads the tag out of "gitlab/gitlab-ee:19.6.1-ee.0".</summary>
    public static GitLabVersion? FromImage(string? image)
    {
        var text = image ?? string.Empty;
        var colon = text.LastIndexOf(':');

        return colon > 0 && text[..colon] == Repository ? FromTag(text[(colon + 1)..]) : null;
    }

    [GeneratedRegex(@"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})-ee\.0$")]
    private static partial Regex TagPattern();
}

/// <summary>
/// Everything that decides what the GitLab container looks like. Entered once by the
/// person, saved with the settings, and written into every backup so a restore on another
/// computer can rebuild exactly the same thing.
/// </summary>
public sealed partial record InstallOptions
{
    /// <summary>Not 80, which another web server on the computer may want.</summary>
    public const int DefaultWebPort = 8081;

    public const int DefaultSshPort = 2222;

    /// <summary>Not 8090: inside the container that one belongs to the Pages service itself.</summary>
    public const int DefaultPagesPort = 8091;
    public const int DefaultRegistryPort = 5050;

    /// <summary>Image tag, e.g. 19.6.1-ee.0. Always an exact version, never "latest".</summary>
    public string ImageTag { get; init; } = string.Empty;

    /// <summary>The name people and Git use to reach GitLab: the computer's name, or "localhost".</summary>
    public string Hostname { get; init; } = string.Empty;

    public int WebPort { get; init; } = DefaultWebPort;

    /// <summary>Port for Git over SSH. Not 22 by default: Windows may use that itself.</summary>
    public int SshPort { get; init; } = DefaultSshPort;

    public bool Pages { get; init; } = true;

    public int PagesPort { get; init; } = DefaultPagesPort;

    public bool Registry { get; init; } = true;

    public int RegistryPort { get; init; } = DefaultRegistryPort;

    /// <summary>What a new set-up proposes: GitLab's own minimum, and enough for a household.</summary>
    public const int DefaultWebProcesses = 2;

    public const int MostWebProcesses = 64;

    /// <summary>
    /// How many processes serve GitLab's website, each about 1 GB of memory. 0 leaves it
    /// to GitLab, which starts one for every processor as far as the memory reaches - ten
    /// and more on a large computer, for a GitLab one person uses. GitLab asks for two at
    /// the least.
    /// </summary>
    public int WebProcesses { get; init; }

    /// <summary>
    /// True for the throw-away copy used to test a restore: it answers on this computer
    /// only, so nobody on the network mistakes it for the real one.
    /// </summary>
    public bool LocalOnly { get; init; }

    /// <summary>
    /// True for the throw-away copy as well: it runs with little memory - two web
    /// processes, few background threads, no monitoring - because it stands beside the
    /// real one in the same Docker and serves nobody.
    /// </summary>
    public bool Frugal { get; init; }

    [JsonIgnore]
    public string Image => GitLabVersion.Repository + ":" + ImageTag;

    [JsonIgnore]
    public GitLabVersion? Version => GitLabVersion.FromTag(ImageTag);

    [JsonIgnore]
    public string ExternalUrl => Url(WebPort);

    [JsonIgnore]
    public string PagesUrl => Url(PagesPort);

    [JsonIgnore]
    public string RegistryUrl => Url(RegistryPort);

    private const string SshUse = "Git over SSH";

    /// <summary>
    /// Ports the services of the Linux package may listen on inside the container: the
    /// table "package defaults" of GitLab's documentation, the Pages service's own 8090,
    /// and the further ports of the agent server. Rather one too many than one too few.
    /// </summary>
    public static readonly IReadOnlySet<int> UsedInside = new HashSet<int>
    {
        22, 143, 2305, 3305, 5000, 5001, 5431, 5432, 6379, 6432, 8008, 8060, 8065, 8075, 8080, 8082,
        8083, 8088, 8090, 8092, 8150, 8151, 8153, 8154, 8155, 8181, 8300, 8301, 8443, 8500, 8600, 9090,
        9093, 9100, 9121, 9168, 9187, 9188, 9200, 9229, 9235, 9236, 9999, 26379
    };

    /// <summary>The ports this installation listens on, each with what it is for.</summary>
    public IReadOnlyList<(int Port, string Use)> Ports()
    {
        var ports = new List<(int, string)> { (WebPort, "the GitLab website"), (SshPort, SshUse) };

        if (Pages)
        {
            ports.Add((PagesPort, "GitLab Pages"));
        }

        if (Registry)
        {
            ports.Add((RegistryPort, "the container registry"));
        }

        return ports;
    }

    /// <summary>What is wrong with these options, in sentences for the person. Empty when all is well.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();

        if (Version is null)
        {
            problems.Add("The version has to be an exact Enterprise Edition tag such as 19.6.1-ee.0.");
        }

        if (!IsHostname(Hostname))
        {
            problems.Add("The name may contain letters, digits, dots and hyphens only, for example the name of this computer.");
        }

        foreach (var (port, use) in Ports())
        {
            if (port is < 1 or > 65535)
            {
                problems.Add("The port for " + use + " has to be a number between 1 and 65535.");
            }
        }

        // The website, Pages and the registry are served inside the container on the same
        // number as outside. A number one of GitLab's own services listens on there
        // cannot be used: both would want it, and GitLab would not start.
        foreach (var (port, use) in Ports().Where(entry => entry.Use != SshUse))
        {
            if (UsedInside.Contains(port))
            {
                problems.Add("Port " + port.ToString(CultureInfo.InvariantCulture) + " for " + use
                    + " is one that GitLab uses for itself inside its container. Choose another number.");
            }
        }

        if (WebProcesses != 0 && WebProcesses is < 2 or > MostWebProcesses)
        {
            problems.Add("The number of web processes has to be between 2 and " + MostWebProcesses.ToString(CultureInfo.InvariantCulture)
                + ", or 0 to let GitLab decide. GitLab does not work properly with one.");
        }

        var twice = Ports().GroupBy(entry => entry.Port).FirstOrDefault(group => group.Count() > 1);

        if (twice is not null)
        {
            problems.Add("Port " + twice.Key.ToString(CultureInfo.InvariantCulture) + " is used twice: for "
                + string.Join(" and for ", twice.Select(entry => entry.Use)) + ". Each needs its own.");
        }

        return problems;
    }

    /// <summary>One line that changes whenever anything the person approved changes.</summary>
    public string Fingerprint() => string.Create(CultureInfo.InvariantCulture,
        $"{ImageTag}|{Hostname}|{WebPort}|{SshPort}|{Pages}:{PagesPort}|{Registry}:{RegistryPort}")
        // Left out where GitLab decides, so that what was approved before this choice
        // existed is still approved.
        + (WebProcesses == 0 ? string.Empty : "|web:" + WebProcesses.ToString(CultureInfo.InvariantCulture));

    public static bool IsHostname(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 253 && HostnamePattern().IsMatch(name);

    private string Url(int port) =>
        port == 80 ? "http://" + Hostname : "http://" + Hostname + ":" + port.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*$")]
    private static partial Regex HostnamePattern();
}

/// <summary>
/// The names Docker knows one GitLab by. There are two: the real one, and the throw-away
/// copy a restore is tested in. They share nothing, so the test can never touch real data.
/// </summary>
public sealed record Deployment(string Project, string Container, string ConfigVolume, string LogsVolume, string DataVolume, string ComposeFolder)
{
    public const string ComposeFileName = "docker-compose.yml";

    public string ComposeFile => Path.Combine(ComposeFolder, ComposeFileName);

    public IReadOnlyList<string> Volumes => [ConfigVolume, LogsVolume, DataVolume];

    public static Deployment Live(string homeFolder) =>
        new("gitlab", "gitlab", "gitlab_config", "gitlab_logs", "gitlab_data", Path.Combine(homeFolder, "compose"));

    public static Deployment RestoreTest(string homeFolder) =>
        new("gitlab-restore-test", "gitlab-restore-test", "gitlab_restore_test_config", "gitlab_restore_test_logs",
            "gitlab_restore_test_data", Path.Combine(homeFolder, "restore-test"));
}

/// <summary>Writes the Docker Compose file that describes the GitLab container.</summary>
public static class ComposeFile
{
    /// <summary>
    /// The text of the file. The same options always give the same text, which is how a
    /// later run tells "nothing to do" from "something was changed by hand".
    /// </summary>
    public static string Render(InstallOptions options, Deployment deployment)
    {
        var problems = options.Problems();

        if (problems.Count > 0)
        {
            throw new ArgumentException(problems[0], nameof(options));
        }

        var bind = options.LocalOnly ? "127.0.0.1:" : string.Empty;
        var text = new StringBuilder();

        void Line(string line) => text.Append(line).Append('\n');

        string Port(int host, int inside) =>
            "      - '" + bind + host.ToString(CultureInfo.InvariantCulture) + ":" + inside.ToString(CultureInfo.InvariantCulture) + "'";

        Line("# Written by GitLab Setup. Change it through the application, not by hand:");
        Line("# the application compares this file with what it would write itself.");
        Line("name: " + deployment.Project);
        Line("services:");
        Line("  gitlab:");
        Line("    image: " + options.Image);
        Line("    container_name: " + deployment.Container);
        Line("    restart: always");
        Line("    hostname: '" + options.Hostname + "'");
        Line("    shm_size: '256m'");
        Line("    environment:");
        Line("      GITLAB_OMNIBUS_CONFIG: |");
        Line("        external_url '" + options.ExternalUrl + "'");
        Line("        gitlab_rails['gitlab_shell_ssh_port'] = " + options.SshPort.ToString(CultureInfo.InvariantCulture));

        if (options.Pages)
        {
            Line("        pages_external_url '" + options.PagesUrl + "'");
            Line("        gitlab_pages['namespace_in_path'] = true");
        }

        if (options.Registry)
        {
            Line("        registry_external_url '" + options.RegistryUrl + "'");

            // The registry keeps its index in files, which GitLab's backup includes as it
            // is. Its newer index in a database would need credentials of its own to be
            // part of a backup.
            Line("        registry['database']['enabled'] = false");
        }

        if (options.Frugal)
        {
            // GitLab's advice for little memory, except for the web server: GitLab's
            // single mode (0 processes), which its documentation calls an experiment,
            // could not load in GitLab 19.6 and was restarted again and again. Two is the
            // least GitLab asks for. Without these lines a copy sizes itself to the
            // computer's processors and takes as much as the real one.
            Line("        puma['worker_processes'] = " + InstallOptions.DefaultWebProcesses.ToString(CultureInfo.InvariantCulture));
            Line("        sidekiq['concurrency'] = 5");
            Line("        prometheus_monitoring['enable'] = false");
            Line("        gitlab_kas['enable'] = false");
        }
        else if (options.WebProcesses > 0)
        {
            Line("        puma['worker_processes'] = " + options.WebProcesses.ToString(CultureInfo.InvariantCulture));
        }

        Line("    ports:");

        // GitLab's web server listens inside the container on the port named in the
        // address, so the same number is used on both sides.
        Line(Port(options.WebPort, options.WebPort));
        Line(Port(options.SshPort, 22));

        if (options.Pages)
        {
            Line(Port(options.PagesPort, options.PagesPort));
        }

        if (options.Registry)
        {
            Line(Port(options.RegistryPort, options.RegistryPort));
        }

        Line("    volumes:");
        Line("      - " + deployment.ConfigVolume + ":/etc/gitlab");
        Line("      - " + deployment.LogsVolume + ":/var/log/gitlab");
        Line("      - " + deployment.DataVolume + ":/var/opt/gitlab");
        Line("volumes:");

        foreach (var volume in deployment.Volumes)
        {
            Line("  " + volume + ":");
            Line("    name: " + volume);
        }

        return text.ToString();
    }
}
