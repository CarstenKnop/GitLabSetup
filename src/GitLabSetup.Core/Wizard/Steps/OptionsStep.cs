using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Settles what the installation is to look like, and is the one place where the person
/// says "go". Nothing on this computer is changed before this step is done.
/// </summary>
public sealed class OptionsStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Options;

    public string Title => "Address and options";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        report.Working("Looking at what is installed and what is available …");

        var saved = tools.Settings.Load();
        var live = await tools.Docker.ContainerAsync(tools.Live.Container, cancellationToken).ConfigureAwait(false);

        session.InstalledVersion = GitLabVersion.FromImage(live?.Image);

        if (session.InstalledVersion is null && session.Versions.Count == 0)
        {
            session.Versions = await tools.Versions.AvailableAsync(cancellationToken).ConfigureAwait(false);
        }

        var options = session.Options ?? Defaults(session);

        if (session.InstalledVersion is { } installed)
        {
            // This application does not upgrade GitLab. What runs is what is described.
            options = options with { ImageTag = installed.Tag };
        }
        else if (options.ImageTag.Length == 0 && session.Versions.Count > 0)
        {
            options = options with { ImageTag = session.Versions[0].Tag };
        }

        session.Options = options;

        var problems = new List<string>();

        if (options.ImageTag.Length == 0)
        {
            problems.Add("The list of GitLab versions could not be fetched. Type the version yourself, for example 19.6.1-ee.0, "
                + "or check the internet connection and press Check again.");
        }
        else
        {
            problems.AddRange(options.Problems());
        }

        if (session.BackupHour is < 0 or > 23 || session.BackupMinute is < 0 or > 59)
        {
            problems.Add("The time of the nightly backup has to be between 00:00 and 23:59.");
        }

        if (session.KeepDays is < 1 or > 3650)
        {
            problems.Add("The number of days to keep backups has to be between 1 and 3650.");
        }

        if (problems.Count == 0)
        {
            problems.AddRange(BusyPorts(options, saved, live is { IsRunning: true }));
        }

        session.OptionProblems = problems;

        if (problems.Count > 0)
        {
            return StepResult.NeedsInput(problems[0]
                + (problems.Count > 1 ? " (" + StepTools.Number(problems.Count - 1) + " more below.)" : string.Empty));
        }

        var fingerprint = session.PlanFingerprint();

        if (!session.IsApprovedFor(fingerprint) && saved.ApprovedPlan != fingerprint)
        {
            return StepResult.NeedsInput(
                "Check the choices below and read what will happen. Nothing is changed until you press \"Start the setup\".");
        }

        session.Approve(fingerprint);

        tools.Settings.Remember(settings =>
        {
            settings.Options = options;
            settings.Runner = session.RunnerWanted;
            settings.BackupHour = session.BackupHour;
            settings.BackupMinute = session.BackupMinute;
            settings.KeepDays = session.KeepDays;
            settings.DisableSignup = session.DisableSignup;
            settings.ServicePing = session.ServicePing;
            settings.ApprovedPlan = fingerprint;
        });

        return StepResult.Done("GitLab " + options.Version + " will answer at " + options.ExternalUrl + ".");
    }

    private InstallOptions Defaults(SetupSession session)
    {
        var name = (session.Machine?.Name ?? tools.Machine.Read(tools.Locations.HomeFolder).Name).ToLowerInvariant();

        return new InstallOptions
        {
            Hostname = InstallOptions.IsHostname(name) ? name : "localhost",
            WebPort = FirstFree(InstallOptions.DefaultWebPort, 8929, 8930, 8931),
            SshPort = FirstFree(InstallOptions.DefaultSshPort, 2223, 2224),
            PagesPort = FirstFree(InstallOptions.DefaultPagesPort, 8093, 8094),
            RegistryPort = FirstFree(InstallOptions.DefaultRegistryPort, 5051, 5052),
            WebProcesses = InstallOptions.DefaultWebProcesses
        };
    }

    private int FirstFree(params int[] candidates) =>
        candidates.FirstOrDefault(port => !tools.Machine.PortInUse(port), candidates[0]);

    /// <summary>
    /// Ports some other program already listens on. The ports of a GitLab that is already
    /// running here are its own and are not counted against it.
    /// </summary>
    private List<string> BusyPorts(InstallOptions options, WizardSettings saved, bool running)
    {
        var own = running && saved.Options is not null
            ? saved.Options.Ports().Select(entry => entry.Port).ToHashSet()
            : [];

        return [.. options.Ports()
            .Where(entry => !own.Contains(entry.Port) && tools.Machine.PortInUse(entry.Port))
            .Select(entry => "Port " + StepTools.Number(entry.Port) + " for " + entry.Use
                + " is already used by another program on this computer. Choose another number.")];
    }
}
