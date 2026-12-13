using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using GitLabSetup.App.Services;
using GitLabSetup.App.ViewModels;
using GitLabSetup.App.Views;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.App;

public partial class App : Application
{
    private readonly SecretRegistry _secrets = new();

    private Serilog.Core.Logger? _serilog;
    private ServiceProvider? _services;
    private IAppLog _log = NullAppLog.Instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var options = StartupOptions.Parse(e.Args);

        try
        {
            // The log exists before anything else, so that start-up itself is recorded.
            _serilog = SerilogAppLog.CreateLogger();

            if (options.IsHeadless)
            {
                Shutdown(RunWithoutWindow(options));
                return;
            }

            var uiLog = new UiAppLog(Dispatcher);

            // Every sink sits behind the filter: the secrets in use are removed by value,
            // anything else that looks like one by shape. Nothing secret reaches the file
            // or the window.
            _log = new RedactingAppLog(new CompositeAppLog(new SerilogAppLog(_serilog), uiLog), _secrets);
            _log.Info("App", "GitLab Setup " + Installation.Version + " starting. Log files are in " + AppPaths.LogFolder);

            BindingErrorListener.Attach(_log);

            if (options.IsShowcase)
            {
                _log.Info("App", "Showcase \"" + options.Showcase + "\": example data only - nothing is started, read or saved.");
            }

            _services = BuildServices(uiLog, options);

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("App", "Start-up failed: " + ex);
            _serilog?.Dispose();
            _serilog = null;

            if (!options.IsHeadless)
            {
                MessageBox.Show(
                    "GitLab Setup could not start.\n\n" + ex.Message + "\n\nDetails are in the log folder:\n" + AppPaths.LogFolder,
                    "GitLab Setup",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Stops a job that is still running; whatever it was doing is picked up by the next run.
            _services?.GetService<MainViewModel>()?.Dispose();
            _log.Info("App", "GitLab Setup closed.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning("App", "Shutting down was not clean: " + ex.Message);
        }
        finally
        {
            _secrets.Clear();
            _services?.Dispose();
            _serilog?.Dispose();
        }

        base.OnExit(e);
    }

    /// <summary>
    /// The two modes without a window: the nightly backup, and the administrator copy that
    /// sets up the runner service. Nobody is watching, so the log file is the only output
    /// and the exit code the only answer.
    /// </summary>
    private int RunWithoutWindow(StartupOptions options)
    {
        _log = new RedactingAppLog(new SerilogAppLog(_serilog!), _secrets);

        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromHours(6));

            if (options.RunnerFolder is { } folder)
            {
                _log.Info("App", "GitLab Setup " + Installation.Version + " started as administrator to set up the runner service.");

                return Task.Run(() => HeadlessRuns.RunnerServiceAsync(folder, _log, stop.Token)).GetAwaiter().GetResult();
            }

            _log.Info("App", "GitLab Setup " + Installation.Version + " started by the nightly task.");

            using var http = Composition.CreateHttp();
            var tools = Composition.CreateToolbox(_log, _secrets, new JsonSettingsStore(AppPaths.SettingsFile, _log), http);

            return Task.Run(() => HeadlessRuns.BackupAsync(tools, stop.Token)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("App", "The run ended with an error: " + ex);
            return 1;
        }
    }

    private ServiceProvider BuildServices(UiAppLog uiLog, StartupOptions options)
    {
        var services = new ServiceCollection();

        services.AddSingleton(options);
        services.AddSingleton(_log);
        services.AddSingleton(_secrets);
        services.AddSingleton(uiLog);
        services.AddSingleton(Dispatcher);
        services.AddSingleton<ITimeline>(SystemTimeline.Instance);
        services.AddSingleton(_ => Composition.CreateHttp());

        // Settings from earlier runs. A showcase neither reads nor writes anything on this computer.
        if (options.IsShowcase)
        {
            services.AddSingleton<ISettingsStore, ShowcaseSettingsStore>();
            services.AddSingleton<IOverviewSource, ShowcaseOverviewSource>();
        }
        else
        {
            services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(AppPaths.SettingsFile, _log));
            services.AddSingleton<IOverviewSource, LiveOverviewSource>();
        }

        // Everything a step may use: Docker, files, Windows services and tasks, the network.
        services.AddSingleton(provider => Composition.CreateToolbox(
            _log, _secrets, provider.GetRequiredService<ISettingsStore>(), provider.GetRequiredService<HttpClient>()));

        services.AddSingleton<OverviewProbe>();
        services.AddSingleton<IBrowserLauncher, ShellBrowserLauncher>();
        services.AddSingleton<ShowcaseDirector>();

        services.AddSingleton<StepViewModelFactory>();
        services.AddSingleton<JobFactory>();
        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the window alive: the state of a job is worth more than a clean crash.
        _log.Error("App", "Unhandled error on the UI thread: " + e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _log.Error("App", "Fatal error: " + e.ExceptionObject);
        _serilog?.Dispose();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _log.Warning("App", "A background task failed unobserved: " + e.Exception.GetBaseException().Message);
        e.SetObserved();
    }
}
