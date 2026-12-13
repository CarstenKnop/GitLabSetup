using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Wizard;
using Microsoft.Win32;

namespace GitLabSetup.App.Services;

/// <summary>
/// Opens addresses in the default browser - but only the kind this application has any
/// business opening: the GitLab it set up, on this computer. Anything else, wherever it
/// came from, is refused.
/// </summary>
public sealed class ShellBrowserLauncher(ISettingsStore settings, IAppLog log) : IBrowserLauncher
{
    private const string Source = "Browser";

    public bool Open(Uri address)
    {
        if (!IsAllowed(address))
        {
            log.Warning(Source, "Refused to open an address outside the allowed sites: " + address.Host);
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });

            // The host only: paths and queries are nobody's business.
            log.Info(Source, "Opened " + address.GetLeftPart(UriPartial.Authority) + " in the default browser.");
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            log.Warning(Source, "The browser could not be started: " + ex.Message);
            return false;
        }
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }

    private bool IsAllowed(Uri address)
    {
        if (!address.IsAbsoluteUri || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        // The throw-away copy of a restore test, and a GitLab reached by this computer's own name.
        if (address.IsLoopback || string.Equals(address.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return settings.Load().Options is { } options &&
               string.Equals(address.Host, options.Hostname, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Docker Desktop as a Windows program: where it is installed, whether Windows starts it
/// at sign-in, and how to start it now.
/// </summary>
public sealed class WindowsDockerDesktop(IAppLog log) : IDockerDesktop
{
    private const string Source = "Docker Desktop";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Docker Desktop";

    private static string Program => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe");

    public bool IsInstalled => File.Exists(Program);

    public bool StartsAtSignIn
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);

                return key?.GetValue(RunValue) is string command && command.Length > 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    public void EnableStartAtSignIn()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);

            // The same entry Docker Desktop writes itself when the box in its settings is ticked.
            key.SetValue(RunValue, "\"" + Program + "\" -Autostart");
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            log.Warning(Source, "Start at sign-in could not be switched on: " + ex.Message);
        }
    }

    public bool Start()
    {
        if (!IsInstalled)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(Program) { UseShellExecute = true });
            log.Info(Source, "Started Docker Desktop.");
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            log.Warning(Source, "Docker Desktop could not be started: " + ex.Message);
            return false;
        }
    }
}

/// <summary>Works out which build this is and where the installation lives on this computer.</summary>
public static class Installation
{
    public const string DefaultFolderName = "GitLab";

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static AppIdentity Identity()
    {
        var program = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GitLabSetup.exe");

        return new AppIdentity(
            Version,
            Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString("N")[..12],
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            Path.GetFileName(program));
    }

    /// <summary>
    /// The folder the installation lives in: the one saved with the settings, else a folder
    /// on the disk Windows is on. Always a local disk - never where this application happens
    /// to have been started from, which may be a network drive.
    /// </summary>
    public static Locations Locations(WizardSettings settings)
    {
        var home = settings.HomeFolder.Length > 0
            ? settings.HomeFolder
            : Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", DefaultFolderName);

        return new Locations(home, AppPaths.DataFolder, Identity());
    }
}

/// <summary>Asks Windows to draw the title bar dark, matching the rest of the window.</summary>
public static class WindowChrome
{
    private const int UseImmersiveDarkMode = 20;

    public static void UseDarkTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var enabled = 1;

        // Purely cosmetic: a failure here is ignored.
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
