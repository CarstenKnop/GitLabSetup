using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitLabSetup.App.Services;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.App.ViewModels;

/// <summary>Docker Desktop: the one thing it may ask is whether to install it.</summary>
public sealed partial class DockerStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
    : StepViewModel(step, number, count, runner, session)
{
    [ObservableProperty]
    private bool _showInstall;

    public override void Refresh() => ShowInstall = NeedsInput && Session.DockerMissing;

    protected override void OnWizardRunningChanged() => InstallCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Install()
    {
        Session.DockerInstallApproved = true;
        Runner.RerunFrom(Id);
    }
}

/// <summary>The folder on the NAS: typed here, checked by the step.</summary>
public sealed partial class ShareStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
    : StepViewModel(step, number, count, runner, session)
{
    private string _loaded = "\0";

    [ObservableProperty]
    private string _path = string.Empty;

    public string Hint => Session.Job is JobKind.Restore or JobKind.RestoreTest
        ? "The folder that contains \"backups\" and \"app\", for example \\\\nas\\backup\\gitlab."
        : "A folder on the NAS that is used for nothing else, for example \\\\nas\\backup\\gitlab. Create it on the NAS first.";

    protected override bool HasOwnInput => true;

    public override void Refresh()
    {
        // What the step settled on replaces what was typed - but typing is never interrupted.
        var current = Session.ShareRoot ?? Session.ShareInput;

        if (current != _loaded)
        {
            _loaded = current;
            Path = current;
        }
    }

    protected override void OnWizardRunningChanged() => UseCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Use()
    {
        Session.ShareInput = Path;
        Session.ShareRoot = null;
        _loaded = "\0";
        Runner.RerunFrom(Id);
    }
}

/// <summary>
/// The choices for the installation, the list of what will happen, and the one button
/// that starts it.
/// </summary>
public sealed partial class OptionsStepViewModel(
    ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, Locations locations)
    : StepViewModel(step, number, count, runner, session)
{
    private string _loaded = string.Empty;

    public ObservableCollection<string> Problems { get; } = [];

    public ObservableCollection<string> Plan { get; } = [];

    [ObservableProperty]
    private string _hostname = string.Empty;

    [ObservableProperty]
    private string _version = string.Empty;

    [ObservableProperty]
    private string _versionHint = string.Empty;

    [ObservableProperty]
    private bool _versionFixed;

    [ObservableProperty]
    private string _webPort = string.Empty;

    [ObservableProperty]
    private string _sshPort = string.Empty;

    [ObservableProperty]
    private bool _pages = true;

    [ObservableProperty]
    private string _pagesPort = string.Empty;

    [ObservableProperty]
    private bool _registry = true;

    [ObservableProperty]
    private string _registryPort = string.Empty;

    [ObservableProperty]
    private string _webProcesses = string.Empty;

    [ObservableProperty]
    private bool _runnerWanted = true;

    [ObservableProperty]
    private string _backupTime = string.Empty;

    [ObservableProperty]
    private string _keepDays = string.Empty;

    [ObservableProperty]
    private bool _disableSignup = true;

    [ObservableProperty]
    private bool _servicePing;

    [ObservableProperty]
    private bool _hasProblems;

    [ObservableProperty]
    private bool _showForm;

    [ObservableProperty]
    private string _actionLabel = "Start the setup";

    protected override bool HasOwnInput => true;

    public override void Refresh()
    {
        // The form appears once the step has looked: then the suggestions are real ones.
        ShowForm = Session.Options is not null;
        ActionLabel = State == StepState.Done ? "Apply these choices" : "Start the setup";
        VersionFixed = Session.InstalledVersion is not null;

        VersionHint = Session.InstalledVersion is { } installed
            ? "GitLab " + installed + " is installed on this computer. This application does not change the version of a GitLab that is in use."
            : Session.Versions.Count > 0
                ? "An exact version, never \"latest\". The newest is " + Session.Versions[0].Tag + "; also available: "
                  + string.Join(", ", Session.Versions.Skip(1).Take(4).Select(version => version.Tag)) + "."
                : "An exact version of the Enterprise Edition image, for example 19.6.1-ee.0.";

        if (Session.Options is { } options)
        {
            var current = Session.PlanFingerprint();

            if (current != _loaded)
            {
                _loaded = current;

                Hostname = options.Hostname;
                Version = options.ImageTag;
                WebPort = Digits(options.WebPort);
                SshPort = Digits(options.SshPort);
                Pages = options.Pages;
                PagesPort = Digits(options.PagesPort);
                Registry = options.Registry;
                RegistryPort = Digits(options.RegistryPort);
                WebProcesses = Digits(options.WebProcesses);
                RunnerWanted = Session.RunnerWanted;
                BackupTime = Digits(Session.BackupHour, "00") + ":" + Digits(Session.BackupMinute, "00");
                KeepDays = Digits(Session.KeepDays);
                DisableSignup = Session.DisableSignup;
                ServicePing = Session.ServicePing;
            }
        }

        Replace(Problems, NeedsInput ? Session.OptionProblems : []);
        HasProblems = Problems.Count > 0;

        Describe();
    }

    protected override void OnWizardRunningChanged() => StartCommand.NotifyCanExecuteChanged();

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(Hostname) or nameof(Version) or nameof(WebPort) or nameof(SshPort) or nameof(Pages)
            or nameof(PagesPort) or nameof(Registry) or nameof(RegistryPort) or nameof(WebProcesses) or nameof(RunnerWanted) or nameof(BackupTime)
            or nameof(KeepDays) or nameof(DisableSignup))
        {
            Describe();
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Start()
    {
        var problems = new List<string>();
        var options = Read(problems);

        if (!TryTime(BackupTime, out var hour, out var minute))
        {
            problems.Add("The time of the nightly backup has to look like 02:00.");
        }

        if (!int.TryParse(KeepDays.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var keep))
        {
            problems.Add("The number of days to keep backups has to be a whole number.");
        }

        if (problems.Count > 0)
        {
            Replace(Problems, problems);
            HasProblems = true;
            return;
        }

        Session.Options = options;
        Session.RunnerWanted = RunnerWanted;
        Session.BackupHour = hour;
        Session.BackupMinute = minute;
        Session.KeepDays = keep;
        Session.DisableSignup = DisableSignup;
        Session.ServicePing = ServicePing;

        // Pressing the button is the approval - of exactly these choices and no others.
        Session.Approve(Session.PlanFingerprint());
        _loaded = string.Empty;

        Runner.RerunFrom(Id);
    }

    /// <summary>The options as typed. Whatever cannot be read as a number is reported and left as it was.</summary>
    private InstallOptions Read(List<string> problems)
    {
        var options = Session.Options ?? new InstallOptions();

        int Port(string text, int fallback, string use)
        {
            if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                return port;
            }

            problems.Add("The port for " + use + " has to be a number.");
            return fallback;
        }

        if (!int.TryParse(WebProcesses.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var processes))
        {
            problems.Add("The number of web processes has to be a whole number.");
            processes = options.WebProcesses;
        }

        return options with
        {
            Hostname = Hostname.Trim().ToLowerInvariant(),
            ImageTag = Version.Trim(),
            WebPort = Port(WebPort, options.WebPort, "the GitLab website"),
            SshPort = Port(SshPort, options.SshPort, "Git over SSH"),
            Pages = Pages,
            PagesPort = Pages ? Port(PagesPort, options.PagesPort, "GitLab Pages") : options.PagesPort,
            Registry = Registry,
            RegistryPort = Registry ? Port(RegistryPort, options.RegistryPort, "the container registry") : options.RegistryPort,
            WebProcesses = processes
        };
    }

    /// <summary>What pressing the button will do, in the words of the choices as they stand right now.</summary>
    private void Describe()
    {
        if (Session.Options is null)
        {
            Plan.Clear();
            return;
        }

        var options = Read([]);
        var share = Session.ShareRoot ?? "the backup folder";
        var live = Deployment.Live(locations.HomeFolder);
        var lines = new List<string>();

        if (Session.InstalledVersion is null)
        {
            lines.Add("Download GitLab " + (options.Version?.ToString() ?? options.ImageTag) + " Enterprise Edition (about 2 GB) and run it in Docker as the container \""
                + live.Container + "\". No licence is needed: without one it offers the free features.");
        }
        else
        {
            lines.Add("Keep GitLab " + Session.InstalledVersion + " as it is, and restart it only if one of the choices above differs from how it runs now.");
        }

        lines.Add("GitLab answers at " + options.ExternalUrl + ". Git over SSH uses port " + Digits(options.SshPort) + ".");

        if (options.Pages)
        {
            lines.Add("GitLab Pages publishes websites at " + options.PagesUrl + ".");
        }

        if (options.Registry)
        {
            lines.Add("The container registry answers at " + options.RegistryUrl + ".");
        }

        lines.Add(options.WebProcesses == 0
            ? "GitLab decides how many web processes it starts: one for every processor as far as the memory reaches, about 1 GB each."
            : "GitLab's website runs in " + Digits(options.WebProcesses) + " processes, about 1 GB of memory each.");
        lines.Add("GitLab's data stays on this computer, in Docker's own storage. The description of the installation goes to " + live.ComposeFolder + ".");
        lines.Add("Docker Desktop is set to start when you sign in to Windows.");
        lines.Add(DisableSignup
            ? "You sign in once and set your own password. Then public sign-up is switched off."
            : "You sign in once and set your own password. Public sign-up stays as GitLab has it.");

        if (RunnerWanted)
        {
            lines.Add("A CI runner is installed as a Windows service in " + locations.RunnerFolder + ". Windows asks for administrator rights once.");
        }

        lines.Add("Every day at " + BackupTime.Trim() + " a backup goes to " + share + ". Backups older than " + KeepDays.Trim()
            + " days are removed - never the newest three. The first backup is made right away.");
        lines.Add("A copy of this application goes to " + locations.InstalledAppFolder + " for the nightly task, and to the backup folder for the day you need a restore.");

        Replace(Plan, lines);
    }

    private static bool TryTime(string text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;

        var parts = text.Trim().Split(':', '.');

        return parts.Length == 2
               && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute)
               && hour is >= 0 and <= 23
               && minute is >= 0 and <= 59;
    }

    private static string Digits(int value, string format = "0") => value.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>The first password, shown once, and the way to GitLab's sign-in page.</summary>
public sealed partial class SignInStepViewModel(
    ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _feedback = string.Empty;

    protected override bool HasOwnInput => ShowPassword;

    public override void Refresh()
    {
        Password = NeedsInput ? Session.InitialPassword ?? string.Empty : string.Empty;
        ShowPassword = Password.Length > 0;
        Url = Session.Options?.ExternalUrl ?? string.Empty;
        Feedback = string.Empty;

        OnPropertyChanged(nameof(ShowContinue));
    }

    protected override void OnWizardRunningChanged() => ChangedCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void Open()
    {
        if (Url.Length > 0 && !browser.Open(new Uri(Url + "/users/sign_in")))
        {
            Feedback = "The browser could not be opened. Type " + Url + " into it yourself.";
        }
    }

    [RelayCommand]
    private void Copy() =>
        Feedback = ClipboardHelper.TryCopy(Password) ? "Password copied." : "Could not copy - select the text instead.";

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Changed() => Runner.RerunFrom(Id);
}

/// <summary>One backup on the share, as a line to choose from.</summary>
/// <param name="Name">The folder's name; what the session is told.</param>
/// <param name="Title">When it was made.</param>
/// <param name="Detail">Version, size, what it holds.</param>
public sealed record BackupChoice(string Name, string Title, string Detail)
{
    public static BackupChoice From(BackupSet set)
    {
        var manifest = set.Manifest;
        var made = set.CreatedUtc?.ToLocalTime().ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) ?? set.Name;

        if (manifest is null)
        {
            return new BackupChoice(set.Name, made, string.Empty);
        }

        var contents = manifest.Projects >= 0
            ? ", " + manifest.Projects.ToString(CultureInfo.InvariantCulture) + " project(s), " + manifest.Users.ToString(CultureInfo.InvariantCulture) + " user(s)"
            : string.Empty;

        return new BackupChoice(set.Name, made,
            "GitLab " + manifest.Options.Version + ", " + Size.Text(manifest.TotalBytes) + contents
            + (manifest.Machine.Length > 0 ? ", made on " + manifest.Machine : string.Empty));
    }

    public static IEnumerable<BackupChoice> From(IEnumerable<BackupSet> sets) =>
        sets.Where(set => set.IsComplete).Select(From);
}

/// <summary>Which backup to test, and the button that starts the test.</summary>
public sealed partial class PickStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<BackupChoice> Backups { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private BackupChoice? _selected;

    [ObservableProperty]
    private bool _hasBackups;

    protected override bool HasOwnInput => HasBackups;

    public override void Refresh()
    {
        Replace(Backups, BackupChoice.From(Session.Backups));
        HasBackups = Backups.Count > 0;

        var wanted = Session.SelectedBackup ?? Session.Backup?.Name;

        Selected = Backups.FirstOrDefault(choice => choice.Name == wanted) ?? Selected ?? Backups.FirstOrDefault();

        OnPropertyChanged(nameof(ShowContinue));
    }

    protected override void OnWizardRunningChanged() => StartCommand.NotifyCanExecuteChanged();

    private bool CanStart() => CanAct() && Selected is not null;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (Selected is not { } choice)
        {
            return;
        }

        Session.SelectedBackup = choice.Name;
        Session.Approve(PickStep.ApprovalFor(choice.Name));
        Runner.RerunFrom(Id);
    }
}

/// <summary>
/// Which backup to bring back, under which name, what that will do - and, when a GitLab is
/// already here, the separate confirmation that it may be replaced.
/// </summary>
public sealed partial class RestorePlanStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
    : StepViewModel(step, number, count, runner, session)
{
    private string _loadedHostname = "\0";

    public ObservableCollection<BackupChoice> Backups { get; } = [];

    public ObservableCollection<string> Plan { get; } = [];

    public ObservableCollection<string> Problems { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private BackupChoice? _selected;

    [ObservableProperty]
    private string _hostname = string.Empty;

    [ObservableProperty]
    private bool _hasBackups;

    [ObservableProperty]
    private bool _hasProblems;

    /// <summary>A GitLab is on this computer and would be replaced.</summary>
    [ObservableProperty]
    private bool _showReplace;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _replaceConfirmed;

    protected override bool HasOwnInput => HasBackups;

    public override void Refresh()
    {
        Replace(Backups, BackupChoice.From(Session.Backups));
        HasBackups = Backups.Count > 0;

        var wanted = Session.SelectedBackup ?? Session.Backup?.Name;

        Selected = Backups.FirstOrDefault(choice => choice.Name == wanted) ?? Selected ?? Backups.FirstOrDefault();

        if (Session.RestoreHostname != _loadedHostname)
        {
            _loadedHostname = Session.RestoreHostname;
            Hostname = Session.RestoreHostname;
        }

        ShowReplace = Session.ExistingInstallation && !Session.AlreadyRestored;
        ReplaceConfirmed = ShowReplace && Session.ReplaceApproved;

        Replace(Problems, NeedsInput ? Session.OptionProblems : []);
        HasProblems = Problems.Count > 0;

        Describe();
        OnPropertyChanged(nameof(ShowContinue));
    }

    protected override void OnWizardRunningChanged() => StartCommand.NotifyCanExecuteChanged();

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(Selected) or nameof(Hostname) or nameof(ShowReplace))
        {
            Describe();
        }
    }

    private bool CanStart() => CanAct() && Selected is not null && (!ShowReplace || ReplaceConfirmed);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (Chosen() is not { Manifest: { } manifest } set)
        {
            return;
        }

        var options = RestorePlanStep.OptionsFor(manifest, Hostname);

        Session.SelectedBackup = set.Name;
        Session.RestoreHostname = Hostname.Trim();
        Session.ReplaceApproved = ShowReplace && ReplaceConfirmed;
        Session.Approve(RestorePlanStep.ApprovalFor(set.Name, options, Session.ExistingInstallation));
        _loadedHostname = "\0";

        Runner.RerunFrom(Id);
    }

    private BackupSet? Chosen() =>
        Selected is { } choice ? Session.Backups.FirstOrDefault(set => set.Name == choice.Name && set.IsComplete) : null;

    private void Describe()
    {
        if (Chosen() is not { Manifest: { } manifest })
        {
            Plan.Clear();
            return;
        }

        var options = RestorePlanStep.OptionsFor(manifest, Hostname.Length > 0 ? Hostname : manifest.Options.Hostname);
        var lines = new List<string>();

        if (ShowReplace)
        {
            lines.Add("Remove the GitLab that is on this computer now, with everything in it. This cannot be taken back.");
        }

        lines.Add("Download GitLab " + manifest.Options.Version + " - the version the backup was made with - and install it with the configuration and the secrets file from the backup.");

        lines.Add(manifest.Projects >= 0
            ? "Restore the data: " + manifest.Projects.ToString(CultureInfo.InvariantCulture) + " project(s) and "
              + manifest.Users.ToString(CultureInfo.InvariantCulture) + " user(s), as they were when the backup was made."
            : "Restore the data as it was when the backup was made.");

        lines.Add("GitLab answers at " + options.ExternalUrl + " again. Everyone signs in with the passwords they had.");
        lines.Add("Check that everything GitLab stores encrypted can be read, and that nothing is missing.");

        if (manifest.Runner)
        {
            lines.Add("Bring the CI runner back as a Windows service. Windows asks for administrator rights once.");
        }

        lines.Add("Schedule the nightly backup to " + (Session.ShareRoot ?? "the backup folder") + " again.");

        Replace(Plan, lines);
    }
}

/// <summary>After a restore was checked: a way to look at the test copy when the check found something.</summary>
public sealed partial class VerifyStepViewModel(
    ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<string> Figures { get; } = [];

    [ObservableProperty]
    private bool _hasFigures;

    [ObservableProperty]
    private bool _showTestCopy;

    public override void Refresh()
    {
        var lines = new List<string>();

        if (Session.Restore is { } report && State is StepState.Done or StepState.Failed)
        {
            lines.Add(Line("Projects", report.Expected.Projects, report.Found.Projects));
            lines.Add(Line("Users", report.Expected.Users, report.Found.Users));
            lines.Add(Line("CI variables", report.Expected.Variables, report.Found.Variables));
            lines.Add(report.UnreadableSecrets == 0
                ? "Encrypted values: all can be read."
                : "Encrypted values: " + report.UnreadableSecrets.ToString(CultureInfo.InvariantCulture) + " cannot be read.");
        }

        Replace(Figures, lines);
        HasFigures = Figures.Count > 0;
        ShowTestCopy = State == StepState.Failed && Session.Job == JobKind.RestoreTest && Session.TestUrl is not null;
    }

    [RelayCommand]
    private void OpenTestCopy()
    {
        if (Session.TestUrl is { } url)
        {
            browser.Open(new Uri(url));
        }
    }

    private static string Line(string what, int expected, int found) =>
        expected < 0
            ? what + ": " + found.ToString(CultureInfo.InvariantCulture) + " restored (the backup recorded no number)."
            : what + ": " + found.ToString(CultureInfo.InvariantCulture) + " restored, " + expected.ToString(CultureInfo.InvariantCulture) + " in the backup.";
}

/// <summary>What the test project published, with the ways to go and look at it.</summary>
public sealed partial class ProjectCheckStepViewModel(
    ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<string> Places { get; } = [];

    [ObservableProperty]
    private bool _showResult;

    [ObservableProperty]
    private bool _hasSite;

    public override void Refresh()
    {
        ShowResult = State == StepState.Done && Session.TestProject is { Url.Length: > 0 };
        HasSite = ShowResult && Session.TestProject?.SiteUrl is not null;

        Replace(Places, ShowResult ? Session.Reminders : []);
    }

    [RelayCommand]
    private void OpenProject() => Open(Session.TestProject?.Url);

    [RelayCommand]
    private void OpenReleases() => Open(Session.TestProject is { Url.Length: > 0 } run ? run.Url + "/-/releases" : null);

    [RelayCommand]
    private void OpenSite() => Open(Session.TestProject?.SiteUrl);

    private void Open(string? address)
    {
        if (!string.IsNullOrEmpty(address))
        {
            browser.Open(new Uri(address));
        }
    }
}

/// <summary>The result, what is left to do, what was changed and how to take it back.</summary>
public sealed partial class FinishStepViewModel(
    ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<ChangeRecord> Changes { get; } = [];

    public ObservableCollection<string> Reminders { get; } = [];

    public ObservableCollection<UndoItem> Undo { get; } = [];

    public ObservableCollection<string> Facts { get; } = [];

    [ObservableProperty]
    private bool _showResult;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private bool _hasReminders;

    [ObservableProperty]
    private bool _hasUndo;

    [ObservableProperty]
    private string _copyFeedback = string.Empty;

    public override void Refresh()
    {
        var options = Session.Options;

        ShowResult = State == StepState.Done && options is not null;
        Url = options?.ExternalUrl ?? string.Empty;
        CopyFeedback = string.Empty;

        var facts = new List<string>();

        if (ShowResult && options is not null)
        {
            facts.Add("Sign in as \"root\" with the password you set. Create an account of your own for daily work under Admin area, Users.");
            facts.Add("Git over SSH: ssh://git@" + options.Hostname + ":" + options.SshPort.ToString(CultureInfo.InvariantCulture) + "/group/project.git");

            if (options.Pages)
            {
                facts.Add("GitLab Pages: " + options.PagesUrl);
            }

            if (options.Registry)
            {
                facts.Add("Container registry: " + options.RegistryUrl.Replace("http://", string.Empty, StringComparison.Ordinal));
            }

            if (Session.ShareRoot is { } share)
            {
                facts.Add("Every day at " + Session.BackupHour.ToString("00", CultureInfo.InvariantCulture) + ":"
                    + Session.BackupMinute.ToString("00", CultureInfo.InvariantCulture) + " a backup goes to " + share + ".");
            }
        }

        Replace(Facts, facts);
        Replace(Changes, Session.Changes);
        Replace(Reminders, ShowResult ? Session.Reminders : []);
        Replace(Undo, ShowResult ? Session.Undo : []);

        HasChanges = Changes.Count > 0;
        HasReminders = Reminders.Count > 0;
        HasUndo = Undo.Count > 0;
    }

    [RelayCommand]
    private void Open()
    {
        if (Url.Length > 0)
        {
            browser.Open(new Uri(Url));
        }
    }

    [RelayCommand]
    private void Copy() =>
        CopyFeedback = ClipboardHelper.TryCopy(Url) ? "Address copied." : "Could not copy - select the text instead.";
}
