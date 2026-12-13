using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitLabSetup.App.Services;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.App.ViewModels;

/// <summary>Builds the view model that belongs to each step.</summary>
public sealed class StepViewModelFactory(Toolbox tools, IBrowserLauncher browser)
{
    public StepViewModel Create(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session) => step.Id switch
    {
        StepIds.Docker => new DockerStepViewModel(step, number, count, runner, session),
        StepIds.Share => new ShareStepViewModel(step, number, count, runner, session),
        StepIds.Options => new OptionsStepViewModel(step, number, count, runner, session, tools.Locations),
        StepIds.SignIn => new SignInStepViewModel(step, number, count, runner, session, browser),
        StepIds.Pick => new PickStepViewModel(step, number, count, runner, session),
        StepIds.RestorePlan => new RestorePlanStepViewModel(step, number, count, runner, session),
        StepIds.Verify => new VerifyStepViewModel(step, number, count, runner, session, browser),
        StepIds.Finish => new FinishStepViewModel(step, number, count, runner, session, browser),
        StepIds.ProjectCheck => new ProjectCheckStepViewModel(step, number, count, runner, session, browser),
        _ => new StepViewModel(step, number, count, runner, session)
    };
}

/// <summary>
/// Starts a job: a fresh session filled with what the settings remember, the job's steps,
/// and an engine to run them. In a showcase the steps are stand-ins that do nothing.
/// </summary>
public sealed class JobFactory(
    Toolbox tools,
    StepViewModelFactory steps,
    StartupOptions options,
    SecretRegistry secrets,
    IAppLog log,
    Dispatcher dispatcher)
{
    public JobViewModel Create(JobKind kind)
    {
        var session = Jobs.NewSession(kind, tools.Settings.Load());
        IEnumerable<ISetupStep> list = Jobs.For(kind, tools);

        if (options.IsShowcase)
        {
            list = list.Select(step => (ISetupStep)new ShowcaseStep(step));
        }

        var engine = new WizardEngine(list, session, log, tools.Timeline, secrets);

        return new JobViewModel(kind, new WizardRunner(engine, log), session, steps, dispatcher);
    }
}

/// <summary>
/// One job on screen: its steps, which one is shown, and how far it is. It listens to the
/// engine - which reports from a worker thread - and brings every report onto the UI
/// thread before anything is touched.
/// </summary>
public sealed partial class JobViewModel : ObservableObject, IDisposable
{
    private readonly WizardRunner _runner;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, StepViewModel> _byId;

    public JobViewModel(JobKind kind, WizardRunner runner, SetupSession session, StepViewModelFactory factory, Dispatcher dispatcher)
    {
        Kind = kind;
        Session = session;
        _runner = runner;
        _dispatcher = dispatcher;

        var engine = runner.Engine;
        var count = engine.Steps.Count;

        Steps = [.. engine.Steps.Select((step, index) => factory.Create(step, index + 1, count, runner, session))];
        _byId = Steps.ToDictionary(step => step.Id);

        _selectedStep = Steps[0];
        _progressText = string.Empty;
        _headline = string.Empty;

        engine.StatusChanged += status => OnUi(() => Apply(status));
        engine.Activity += activity => OnUi(() => Add(activity));
        engine.RunningChanged += running => OnUi(() => SetRunning(running));

        Summarise();
    }

    public JobKind Kind { get; }

    public SetupSession Session { get; }

    public string Title => Kind switch
    {
        JobKind.Setup => "Set up GitLab on this computer",
        JobKind.Backup => "Back up now",
        JobKind.RestoreTest => "Test a restore",
        JobKind.TestProject => "Try it with a test project",
        JobKind.RemoveTestProject => "Remove the test project",
        _ => "Restore onto this computer"
    };

    public string RailTitle => Steps.Count == 1
        ? "ONE STEP"
        : "THE " + Steps.Count.ToString(CultureInfo.InvariantCulture) + " STEPS";

    public IReadOnlyList<StepViewModel> Steps { get; }

    [ObservableProperty]
    private StepViewModel _selectedStep;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isComplete;

    [ObservableProperty]
    private string _progressText;

    [ObservableProperty]
    private string _headline;

    [ObservableProperty]
    private double _progress;

    /// <summary>Raised on the UI thread whenever a run starts or ends.</summary>
    public event Action? RunningChanged;

    /// <summary>Called once the job is on screen: it starts by itself and stops where it needs you.</summary>
    public void Start() => _runner.Continue();

    /// <summary>
    /// Shows a prepared state without running anything: used by the showcase, which presents
    /// the window with example data.
    /// </summary>
    public void Present(IEnumerable<StepStatus> statuses, IEnumerable<StepActivity> activities, bool running, string selectedStepId)
    {
        foreach (var activity in activities)
        {
            Add(activity);
        }

        foreach (var status in statuses)
        {
            Apply(status);
        }

        SetRunning(running);

        if (_byId.TryGetValue(selectedStepId, out var selected))
        {
            SelectedStep = selected;
        }
    }

    public void Dispose()
    {
        _runner.Dispose();

        foreach (var step in Steps.OfType<IDisposable>())
        {
            step.Dispose();
        }
    }

    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _runner.Stop();

    private void Apply(StepStatus status)
    {
        if (!_byId.TryGetValue(status.StepId, out var step))
        {
            return;
        }

        step.Apply(status);

        // Follow the action: whatever is being worked on, or wants attention, is on screen.
        if (status.State is StepState.Running or StepState.WaitingForYou or StepState.NeedsInput or StepState.Failed)
        {
            SelectedStep = step;
        }

        Summarise();
    }

    private void Add(StepActivity activity)
    {
        if (_byId.TryGetValue(activity.StepId, out var step))
        {
            step.Add(activity);
        }
    }

    private void SetRunning(bool running)
    {
        IsRunning = running;

        foreach (var step in Steps)
        {
            step.SetWizardRunning(running);
        }

        if (!running)
        {
            // A run can change what other steps show - the choices, the plan, the result.
            foreach (var step in Steps)
            {
                step.Refresh();
            }

            if (_runner.Engine.IsComplete)
            {
                SelectedStep = Steps[^1];
            }

            Summarise();
        }

        RunningChanged?.Invoke();
    }

    private void Summarise()
    {
        var done = Steps.Count(step => step.State is StepState.Done or StepState.Skipped);

        Progress = Steps.Count == 0 ? 0 : (double)done / Steps.Count;
        ProgressText = string.Create(CultureInfo.InvariantCulture, $"{done} of {Steps.Count} steps complete");
        IsComplete = done == Steps.Count;

        var current = Steps.FirstOrDefault(step => step.State is not (StepState.Done or StepState.Skipped));

        Headline = current switch
        {
            null => "Finished. " + Steps[^1].StatusText,
            { State: StepState.Failed } => "Step " + current.NumberText + " needs attention: " + current.Title,
            { State: StepState.NeedsInput or StepState.WaitingForYou } => "Your turn in step " + current.NumberText + ": " + current.Title,
            { State: StepState.Running } => "Working on step " + current.NumberText + ": " + current.Title,
            _ => "Next: step " + current.NumberText + " - " + current.Title
        };
    }

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
        }
    }
}

/// <summary>
/// The window's view model: the overview page, the job that is open - if one is - and the
/// diagnostic log.
/// </summary>
public sealed partial class MainViewModel(
    OverviewViewModel overview,
    JobFactory jobs,
    UiAppLog uiLog,
    IAppLog log) : ObservableObject, IDisposable
{
    public OverviewViewModel Overview { get; } = overview;

    public ObservableCollection<LogEntry> LogEntries { get; } = uiLog.Entries;

    public string LogFolder => AppPaths.LogFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview))]
    [NotifyPropertyChangedFor(nameof(IsJob))]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartJobCommand))]
    private JobViewModel? _job;

    [ObservableProperty]
    private bool _isLogOpen;

    public bool IsOverview => Job is null;

    public bool IsJob => Job is not null;

    public string Subtitle => Job?.Title
        ?? "GitLab on this computer, in Docker - with a backup on your NAS every night, and a tested way back.";

    /// <summary>Called once the window is on screen.</summary>
    public void Start()
    {
        log.Info("App", "Window ready; looking at this computer.");
        Overview.Refresh();
    }

    /// <summary>Opens a job. With <paramref name="run"/> false it is only shown - for the showcase.</summary>
    public JobViewModel Open(JobKind kind, bool run = true)
    {
        Close();

        var job = jobs.Create(kind);

        job.RunningChanged += OnJobRunningChanged;
        Job = job;

        if (run)
        {
            log.Info("App", "Starting: " + job.Title + ".");
            job.Start();
        }

        return job;
    }

    public void Dispose() => Close();

    private bool CanStartJob() => Job is null;

    [RelayCommand(CanExecute = nameof(CanStartJob))]
    private void StartJob(JobKind kind) => Open(kind);

    private bool CanGoBack() => Job is { IsRunning: false };

    /// <summary>Back to the first page. A job that is stopped half-way can simply be started again: every step looks before it acts.</summary>
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Close();
        Overview.Refresh();
    }

    [RelayCommand]
    private void OpenLogFolder() => ShellBrowserLauncher.OpenFolder(AppPaths.LogFolder);

    [RelayCommand]
    private void ToggleLog() => IsLogOpen = !IsLogOpen;

    private void OnJobRunningChanged() => BackCommand.NotifyCanExecuteChanged();

    private void Close()
    {
        if (Job is not { } job)
        {
            return;
        }

        job.RunningChanged -= OnJobRunningChanged;
        job.Dispose();
        Job = null;
    }
}
