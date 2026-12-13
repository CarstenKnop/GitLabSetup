using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.App.Services;

/// <summary>
/// Puts the real pieces together: the ones that start programs, read the disk and talk to
/// the network. The window and the two windowless modes all get their tools from here, so
/// "Back up now" and the nightly task cannot drift apart.
/// </summary>
public static class Composition
{
    /// <summary>
    /// For the three places this application fetches from: Docker Hub's list of versions,
    /// GitLab's runner downloads, and the GitLab on this computer. Certificates are checked
    /// the ordinary way; no cookie jar, so nothing is carried from one request to the next.
    /// </summary>
    public static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };

        var http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(100) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GitLabSetup", Installation.Version));

        return http;
    }

    public static Toolbox CreateToolbox(IAppLog log, SecretRegistry secrets, ISettingsStore settings, HttpClient http)
    {
        var files = new RealFileSystem();
        var commands = new ProcessRunner(log);
        var locations = Installation.Locations(settings.Load());

        return new Toolbox(
            new DockerCli(commands),
            new WindowsDockerDesktop(log),
            files,
            new SystemMachine(files),
            commands,
            new DockerHubCatalog(http, log),
            new RunnerDownloads(http, log),
            new WindowsRunnerService(commands, new ElevatedRunner(log), locations),
            new WindowsScheduledTasks(commands, Path.Combine(AppPaths.DataFolder, "scratch")),
            new WebProbe(http),
            settings,
            SystemTimeline.Instance,
            log,
            secrets,
            locations);
    }
}

/// <summary>
/// What the application does when it is started without a window: by the nightly task, or
/// as the administrator copy that sets up the runner service. Both write to the same log
/// file as the window and answer with an exit code.
/// </summary>
public static class HeadlessRuns
{
    private const string Source = "Backup";

    private static readonly TimeSpan EngineLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GitLabLimit = TimeSpan.FromMinutes(20);

    /// <summary>
    /// The nightly backup. The task may fire moments after sign-in, when Docker and GitLab
    /// are still starting, so it waits for both before it gives up on the night.
    /// </summary>
    /// <returns>0 when the backup is on the share; 1 when it failed; 2 when there is nothing set up to back up.</returns>
    public static async Task<int> BackupAsync(Toolbox tools, CancellationToken cancellationToken)
    {
        var log = tools.Log;
        var machine = tools.Machine.Read(tools.Locations.HomeFolder).Name;
        var request = tools.Settings.Load().ToBackupRequest(machine);

        if (request is null)
        {
            log.Error(Source, "Nothing to back up: GitLab has not been set up with this application for this Windows account.");
            return 2;
        }

        log.Info(Source, "The scheduled backup is starting.");

        await WaitForEngineAsync(tools, cancellationToken).ConfigureAwait(false);
        await WaitForGitLabAsync(tools, cancellationToken).ConfigureAwait(false);

        var progress = new Throttle(log);
        var outcome = await tools.BackupJob.RunAsync(request, progress.Report, cancellationToken).ConfigureAwait(false);

        return outcome.Ok ? 0 : 1;
    }

    /// <summary>Installs and starts the runner service. Runs with administrator rights, after Windows asked the person.</summary>
    public static Task<int> RunnerServiceAsync(string runnerFolder, IAppLog log, CancellationToken cancellationToken) =>
        WindowsRunnerService.SetUpAsync(new ProcessRunner(log), runnerFolder, log, cancellationToken);

    private static async Task WaitForEngineAsync(Toolbox tools, CancellationToken cancellationToken)
    {
        if (await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            return;
        }

        tools.Log.Info(Source, "Docker is not running yet. Starting Docker Desktop and waiting for it.");
        tools.Desktop.Start();

        var started = tools.Timeline.UtcNow;

        while (tools.Timeline.UtcNow - started < EngineLimit)
        {
            await tools.Timeline.DelayAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);

            if (await tools.Docker.EngineAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                return;
            }
        }

        // The backup itself reports that Docker is not running, in words for the overview page.
    }

    private static async Task WaitForGitLabAsync(Toolbox tools, CancellationToken cancellationToken)
    {
        try
        {
            var gitlab = tools.GitLab(tools.Live);

            if (await gitlab.StateAsync(cancellationToken).ConfigureAwait(false) is { IsHealthy: false })
            {
                tools.Log.Info(Source, "GitLab is still starting. Waiting for it.");
                await gitlab.WaitUntilHealthyAsync(tools.Timeline, _ => { }, GitLabLimit, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is GitLabCommandException or TimeoutException or CommandNotFoundException)
        {
            // Not ready in time, or not there at all. The backup says so itself.
            tools.Log.Warning(Source, "Waiting for GitLab ended early: " + ex.Message);
        }
    }

    /// <summary>
    /// The backup reports its progress several times a second while a large file is copied.
    /// The log file gets a line when the work changes, and otherwise one every half minute.
    /// </summary>
    private sealed class Throttle(IAppLog log)
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        private string _stage = string.Empty;
        private DateTimeOffset _last = DateTimeOffset.MinValue;

        public void Report(string message)
        {
            var colon = message.IndexOf(':', StringComparison.Ordinal);
            var stage = colon > 0 ? message[..colon] : message;
            var now = DateTimeOffset.UtcNow;

            if (stage == _stage && now - _last < Interval)
            {
                return;
            }

            _stage = stage;
            _last = now;
            log.Info(Source, message);
        }
    }
}
