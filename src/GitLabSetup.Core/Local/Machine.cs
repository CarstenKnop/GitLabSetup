using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace GitLabSetup.Core.Local;

/// <param name="Name">The computer's name.</param>
/// <param name="System">The operating system as it describes itself.</param>
/// <param name="IsWindows">GitLab Setup is written for Windows.</param>
/// <param name="Is64Bit">Docker Desktop needs a 64-bit Windows.</param>
/// <param name="Build">The Windows build number.</param>
/// <param name="Cores">Logical processors.</param>
/// <param name="MemoryBytes">Installed memory.</param>
/// <param name="FreeDiskBytes">Free room on the disk the installation goes to; null when it cannot be told.</param>
/// <param name="Disk">That disk, e.g. C:\.</param>
public sealed record MachineReport(string Name, string System, bool IsWindows, bool Is64Bit, int Build, int Cores, long MemoryBytes, long? FreeDiskBytes, string Disk);

/// <summary>What the steps need to know about this computer.</summary>
public interface IMachine
{
    /// <summary>The Windows account the application runs as, in the form COMPUTER\name.</summary>
    string UserId { get; }

    MachineReport Read(string homeFolder);

    /// <summary>True when some program on this computer is already listening on the port.</summary>
    bool PortInUse(int port);
}

public sealed class SystemMachine(IFileSystem files) : IMachine
{
    public string UserId => Environment.UserDomainName + "\\" + Environment.UserName;

    public MachineReport Read(string homeFolder)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(homeFolder)) ?? string.Empty;

        return new MachineReport(
            Environment.MachineName,
            RuntimeInformation.OSDescription,
            OperatingSystem.IsWindows(),
            Environment.Is64BitOperatingSystem,
            Environment.OSVersion.Version.Build,
            Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            files.FreeSpace(root.Length > 0 ? root : homeFolder),
            root);
    }

    public bool PortInUse(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }
}

public enum FindingLevel
{
    Good,
    Warning,

    /// <summary>GitLab cannot run here until this is put right.</summary>
    Blocker
}

public sealed record Finding(FindingLevel Level, string Text);

/// <summary>Measures a computer against what GitLab and Docker Desktop need.</summary>
public static class MachineCheck
{
    public const int MinimumBuild = 19045;
    public const int MinimumCores = 4;
    public const int ComfortableCores = 8;
    public const long MinimumMemory = 7L * 1024 * 1024 * 1024;
    public const long ComfortableMemory = 15L * 1024 * 1024 * 1024;
    public const long MinimumDisk = 25L * 1024 * 1024 * 1024;
    public const long ComfortableDisk = 60L * 1024 * 1024 * 1024;

    public static IReadOnlyList<Finding> Evaluate(MachineReport machine)
    {
        var findings = new List<Finding>();

        void Add(FindingLevel level, string text) => findings.Add(new Finding(level, text));

        if (!machine.IsWindows || !machine.Is64Bit)
        {
            Add(FindingLevel.Blocker, "This application needs a 64-bit Windows 10 or 11. This computer reports: " + machine.System + ".");
        }
        else if (machine.Build < MinimumBuild)
        {
            Add(FindingLevel.Blocker,
                "Windows build " + Number(machine.Build) + " is too old for Docker Desktop. Update Windows to version 22H2 or newer.");
        }
        else
        {
            Add(FindingLevel.Good, "Windows build " + Number(machine.Build) + ", 64-bit.");
        }

        if (machine.Cores < MinimumCores)
        {
            Add(FindingLevel.Blocker,
                Number(machine.Cores) + " processor cores. GitLab needs at least " + Number(MinimumCores) + ".");
        }
        else if (machine.Cores < ComfortableCores)
        {
            Add(FindingLevel.Warning,
                Number(machine.Cores) + " processor cores. That is enough for a few people; GitLab's own baseline is " + Number(ComfortableCores) + ".");
        }
        else
        {
            Add(FindingLevel.Good, Number(machine.Cores) + " processor cores.");
        }

        var memory = Gigabytes(machine.MemoryBytes) + " GB of memory";

        if (machine.MemoryBytes < MinimumMemory)
        {
            Add(FindingLevel.Blocker, memory + ". GitLab's own baseline is 16 GB; beside Windows, 8 GB is the least that works.");
        }
        else if (machine.MemoryBytes < ComfortableMemory)
        {
            Add(FindingLevel.Warning, memory + ". That is enough to run GitLab, but it will feel slow beside other work. 16 GB or more is comfortable.");
        }
        else
        {
            Add(FindingLevel.Good, memory + ".");
        }

        if (machine.FreeDiskBytes is not { } free)
        {
            Add(FindingLevel.Warning, "The free room on " + machine.Disk + " could not be read. GitLab needs about 25 GB to start with.");
        }
        else if (free < MinimumDisk)
        {
            Add(FindingLevel.Blocker, Gigabytes(free) + " GB free on " + machine.Disk + ". GitLab needs about 25 GB to start with.");
        }
        else if (free < ComfortableDisk)
        {
            Add(FindingLevel.Warning, Gigabytes(free) + " GB free on " + machine.Disk + ". Enough to start; keep an eye on it as projects grow.");
        }
        else
        {
            Add(FindingLevel.Good, Gigabytes(free) + " GB free on " + machine.Disk + ".");
        }

        return findings;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Gigabytes(long bytes) =>
        Math.Round(bytes / 1024d / 1024d / 1024d).ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>Whether a web address answers at all. Used at the very end, to see GitLab from the outside.</summary>
public interface IWebProbe
{
    /// <returns>The HTTP status, or null when nothing answered.</returns>
    Task<int?> StatusAsync(Uri address, CancellationToken cancellationToken);

    /// <returns>The text of the page, or null when nothing answered or the answer was not a success.</returns>
    Task<string?> TextAsync(Uri address, CancellationToken cancellationToken);
}

public sealed class WebProbe(HttpClient http) : IWebProbe
{
    public async Task<int?> StatusAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<string?> TextAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumPage)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>A page larger than this is not what this application asked for.</summary>
    private const long MaximumPage = 1024 * 1024;
}
