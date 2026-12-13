using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.TestProject;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>What one run of "Try it with a test project" knows about its project and its pipeline.</summary>
public sealed class TestProjectRun
{
    public string FullPath { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>The newest pipeline before this run touched the project; a newer one belongs to this run.</summary>
    public int PipelineBefore { get; set; }

    /// <summary>Files were put in, which starts a pipeline by itself.</summary>
    public bool Committed { get; set; }

    /// <summary>A pipeline of this run that failed. Trying again starts a new one.</summary>
    public int FailedPipeline { get; set; }

    /// <summary>The number, within the project, of the pipeline that passed.</summary>
    public int PassedNumber { get; set; }

    /// <summary>Where the published site answers, once it was seen there.</summary>
    public string? SiteUrl { get; set; }
}

/// <summary>
/// Puts the test project into GitLab: the project itself, one CI/CD variable, and its
/// files. A project that is already there is compared and brought up to date; one that
/// somebody else created under the same name is left alone.
/// </summary>
public sealed class TestProjectCreateStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.ProjectCreate;

    public string Title => "Create the test project";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (await TestProjectSteps.NotReadyAsync(tools, session, report, cancellationToken).ConfigureAwait(false) is { } notReady)
        {
            return notReady;
        }

        var gitlab = tools.GitLab(tools.Live);

        report.Working("Asking GitLab for the test project. This takes up to a minute …");

        var before = await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false);

        if (before is { Exists: true, Ours: false })
        {
            return StepResult.Failed(TestProjectSteps.Foreign(before.Url));
        }

        report.Working(before.Exists
            ? "Comparing the test project with what it should contain …"
            : "Creating the test project and putting its files in …");

        var made = await gitlab.CreateTestProjectAsync(TestProjectContent.Files, cancellationToken).ConfigureAwait(false);

        session.TestProject = new TestProjectRun
        {
            FullPath = made.FullPath,
            Url = made.Url,
            PipelineBefore = before.Pipeline?.Id ?? 0,
            Committed = made.Committed
        };

        tools.Settings.Remember(settings => settings.TestProject = true);

        if (made.Created)
        {
            session.Changes.Add(new ChangeRecord(
                "Created the project " + made.FullPath + " in GitLab, with the CI/CD variable " + TestProjectContent.Variable + ".",
                "Choose \"Remove the test project\" on the overview, or delete the project in GitLab."));
            report.Success("The project " + made.FullPath + " was created with " + StepTools.Number(TestProjectContent.Files.Count) + " files.");

            return StepResult.Done("The test project is at " + made.Url + ".");
        }

        if (made.Committed)
        {
            session.Changes.Add(new ChangeRecord("Brought the files of the project " + made.FullPath + " up to date.", "Nothing to undo."));

            return StepResult.Done("The test project at " + made.Url + " was brought up to date.");
        }

        return StepResult.Done("The test project is in place at " + made.Url + ". Nothing was changed.");
    }
}

/// <summary>
/// Runs the project's pipeline and waits for it. Every job uses one part of GitLab, so a
/// job that fails names the part that does not work.
/// </summary>
public sealed class TestProjectPipelineStep(Toolbox tools) : ISetupStep
{
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(45);

    /// <summary>How long every job may wait for a runner before the step says that none is listening.</summary>
    public static readonly TimeSpan RunnerLimit = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    public string Id => StepIds.ProjectPipeline;

    public string Title => "Run the pipeline";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (session.TestProject is not { } run)
        {
            return StepResult.Failed("The test project has not been created in this run. Go back to the overview and start again.");
        }

        var gitlab = tools.GitLab(tools.Live);
        var started = tools.Timeline.UtcNow;

        report.Working("Looking for the pipeline …");

        var pipeline = await FindAsync(gitlab, run, report, cancellationToken).ConfigureAwait(false);
        var said = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            foreach (var job in pipeline.Jobs.Where(job => job.Passed && said.Add(job.Name)))
            {
                report.Success("The job \"" + job.Name + "\" passed: " + TestProjectSteps.Proves(job.Name) + ".");
            }

            if (pipeline.IsFinished)
            {
                break;
            }

            var waited = tools.Timeline.UtcNow - started;

            if (pipeline.IsWaitingForRunner && waited > RunnerLimit)
            {
                return StepResult.Failed(
                    "No runner has taken the pipeline's jobs for " + StepTools.Number((int)RunnerLimit.TotalMinutes) + " minutes. "
                    + "Is the service \"gitlab-runner\" running? \"Check the set-up\" on the overview looks at it and starts it. "
                    + "The pipeline keeps waiting in GitLab; press Try again to wait with it.");
            }

            if (waited > Limit)
            {
                return StepResult.Failed(
                    "The pipeline has not finished within " + StepTools.Number((int)Limit.TotalMinutes) + " minutes. It is still running: "
                    + run.Url + "/-/pipelines. Press Try again to keep waiting.");
            }

            report.Working("Pipeline " + StepTools.Number(pipeline.Number) + " is running: " + Progress(pipeline) + ". "
                + StepTools.Elapsed(waited) + " so far; the first run downloads its tools and takes 5 to 10 minutes …");

            await tools.Timeline.DelayAsync(Pause, cancellationToken).ConfigureAwait(false);

            pipeline = (await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false)).Pipeline ?? pipeline;
        }

        if (pipeline.Passed)
        {
            run.PassedNumber = pipeline.Number;

            return StepResult.Done("Pipeline " + StepTools.Number(pipeline.Number) + " passed with all " + StepTools.Number(pipeline.Jobs.Count) + " jobs.");
        }

        run.FailedPipeline = pipeline.Id;

        if (pipeline.ConfigError.Length > 0)
        {
            return StepResult.Failed("GitLab does not accept the pipeline file of the test project: " + pipeline.ConfigError);
        }

        var failed = pipeline.Jobs.Where(job => job.Failed).ToList();

        foreach (var job in failed)
        {
            foreach (var line in job.LogTail)
            {
                report.Detail(job.Name + ": " + line);
            }
        }

        if (failed.Count == 0)
        {
            return StepResult.Failed("Pipeline " + StepTools.Number(pipeline.Number) + " ended as \"" + pipeline.Status + "\". Look at it in GitLab: " + run.Url + "/-/pipelines.");
        }

        return StepResult.Failed(
            "Pipeline " + StepTools.Number(pipeline.Number) + " failed. "
            + string.Join(" ", failed.Select(job => "The job \"" + job.Name + "\" failed, so this does not work yet: " + TestProjectSteps.Proves(job.Name) + "."))
            + " The end of the job's log is in the diagnostic log below; the whole log is at " + run.Url + "/-/pipelines. Try again starts a new pipeline.");
    }

    /// <summary>
    /// The pipeline this run follows: the one its own commit started, one that is still
    /// running from an earlier attempt, or a new one.
    /// </summary>
    private async Task<ProjectPipeline> FindAsync(GitLabInstance gitlab, TestProjectRun run, IStepReporter report, CancellationToken cancellationToken)
    {
        var newest = (await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false)).Pipeline;

        // A commit starts a pipeline by itself, a moment later.
        for (var attempt = 0; attempt < 4 && run.Committed && run.FailedPipeline == 0 && !IsOfThisRun(newest, run); attempt++)
        {
            await tools.Timeline.DelayAsync(Pause, cancellationToken).ConfigureAwait(false);

            newest = (await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false)).Pipeline;
        }

        if (IsOfThisRun(newest, run))
        {
            return newest!;
        }

        // One that is under way is as good as a new one.
        if (newest is { IsFinished: false })
        {
            return newest;
        }

        report.Working("Starting a pipeline …");

        var id = await gitlab.StartTestPipelineAsync(cancellationToken).ConfigureAwait(false);
        var pipeline = (await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false)).Pipeline;

        return pipeline is not null && pipeline.Id >= id
            ? pipeline
            : throw new GitLabCommandException("GitLab started a pipeline for the test project but does not show it.", string.Empty);
    }

    private static bool IsOfThisRun(ProjectPipeline? pipeline, TestProjectRun run) =>
        pipeline is not null && pipeline.Id > run.PipelineBefore && pipeline.Id != run.FailedPipeline;

    private static string Progress(ProjectPipeline pipeline)
    {
        var passed = pipeline.Jobs.Count(job => job.Passed);
        var running = pipeline.Jobs.Where(job => job.Status == "running").Select(job => job.Name).ToList();

        return StepTools.Number(passed) + " of " + StepTools.Number(pipeline.Jobs.Count) + " jobs passed"
            + (running.Count > 0 ? ", \"" + string.Join("\", \"", running) + "\" is at work" : pipeline.IsWaitingForRunner ? ", waiting for the runner" : string.Empty);
    }
}

/// <summary>
/// Looks at what the pipeline left behind - in the package registry, the container
/// registry, the releases - and opens the published site from this computer.
/// </summary>
public sealed class TestProjectCheckStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.ProjectCheck;

    public string Title => "Check the results";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (session.TestProject is not { PassedNumber: > 0 } run)
        {
            return StepResult.Failed("No pipeline of the test project has passed in this run. Go back to the overview and start again.");
        }

        var options = session.RequireOptions();
        var version = TestProjectContent.Version(run.PassedNumber);
        var gitlab = tools.GitLab(tools.Live);

        report.Working("Asking GitLab what the pipeline published. This takes up to a minute …");

        var results = await gitlab.TestProjectResultsAsync(cancellationToken).ConfigureAwait(false);
        var missing = new List<string>();

        Expect(results.Libraries.Contains(TestProjectContent.Library + " " + version),
            "The package registry holds the library " + TestProjectContent.Library + " " + version + ".",
            "the library " + TestProjectContent.Library + " " + version + " is not in the package registry");

        Expect(results.Downloads.Contains(TestProjectContent.Download + " " + version),
            "The package registry holds the application as a download.",
            "the application is not in the package registry");

        Expect(results.Releases.Contains("v" + version),
            "The release v" + version + " is on the Releases page.",
            "the release v" + version + " is missing");

        if (options.Registry)
        {
            Expect(results.Images.Contains(TestProjectContent.Image + " " + version),
                "The container registry holds the image " + TestProjectContent.Image + ":" + version + ".",
                "the image " + TestProjectContent.Image + ":" + version + " is not in the container registry");
        }

        if (options.Pages)
        {
            var address = results.PagesUrl.Length > 0 ? results.PagesUrl : options.PagesUrl + "/" + run.FullPath;
            var site = await SiteAsync(address, version, report, cancellationToken).ConfigureAwait(false);

            if (site is null)
            {
                missing.Add("the Pages site does not answer at " + address + " with version " + version);
            }
            else if (!site.Contains(TestProjectContent.VariableProof, StringComparison.Ordinal))
            {
                missing.Add("the Pages site says that the pipeline could not read the CI/CD variable");
            }
            else
            {
                run.SiteUrl = address;
                report.Success("The Pages site answers at " + address + " and says that the CI/CD variable could be read.");
            }
        }

        if (missing.Count > 0)
        {
            return StepResult.Failed("The pipeline passed, but " + string.Join("; ", missing) + ". Look at the project in GitLab: " + run.Url + ".");
        }

        tools.Settings.Remember(settings => settings.TestProjectPassedUtc = tools.Timeline.UtcNow);

        session.Remind("The project: " + run.Url);
        session.Remind("Its releases, each with the application as a zip file: " + run.Url + "/-/releases");
        session.Remind("Its packages: " + run.Url + "/-/packages");

        if (run.SiteUrl is not null)
        {
            session.Remind("Its site: " + run.SiteUrl);
        }

        session.Remind("The project is part of every backup from now on. \"Remove the test project\" on the overview takes it away again.");

        return StepResult.Done(
            "It all works: the runner, CI/CD variables, the package registry"
            + (options.Registry ? ", the container registry" : string.Empty)
            + (options.Pages ? ", Pages" : string.Empty)
            + " and releases. Version " + version + " of the test project is published.");

        void Expect(bool found, string good, string bad)
        {
            if (found)
            {
                report.Success(good);
            }
            else
            {
                missing.Add(bad);
            }
        }
    }

    /// <summary>The text of the site once it shows this pipeline's version. Pages needs a moment after the pipeline.</summary>
    private async Task<string?> SiteAsync(string address, string version, IStepReporter report, CancellationToken cancellationToken)
    {
        var uri = new Uri(address.TrimEnd('/') + "/");

        for (var attempt = 0; attempt < 6; attempt++)
        {
            report.Working("Opening the published site at " + address + " …");

            var text = await tools.Web.TextAsync(uri, cancellationToken).ConfigureAwait(false);

            if (text is not null && text.Contains(TestProjectContent.SiteProof(version), StringComparison.Ordinal))
            {
                return text;
            }

            await tools.Timeline.DelayAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }
}

/// <summary>Takes the test project out of GitLab again, with everything its pipelines published.</summary>
public sealed class TestProjectRemoveStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.ProjectRemove;

    public string Title => "Remove the test project";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (await TestProjectSteps.NotReadyAsync(tools, session, report, cancellationToken).ConfigureAwait(false) is { } notReady)
        {
            return notReady;
        }

        var gitlab = tools.GitLab(tools.Live);

        report.Working("Removing the test project with its packages, images, releases and site. This takes up to two minutes …");

        var removal = await gitlab.RemoveTestProjectAsync(cancellationToken).ConfigureAwait(false);

        switch (removal)
        {
            case TestProjectRemoval.Foreign:
                return StepResult.Failed(TestProjectSteps.Foreign(session.RequireOptions().ExternalUrl));

            case TestProjectRemoval.Failed:
                return StepResult.Failed("GitLab could not remove the test project. Delete it in GitLab under Settings > General > Advanced, or try again.");
        }

        report.Working("Checking that it is gone …");

        if ((await gitlab.TestProjectAsync(cancellationToken).ConfigureAwait(false)).Exists)
        {
            return StepResult.Failed("GitLab says it removed the test project, but it is still there. Wait a minute and try again.");
        }

        tools.Settings.Remember(settings =>
        {
            settings.TestProject = false;
            settings.TestProjectPassedUtc = null;
        });

        if (removal == TestProjectRemoval.Nothing)
        {
            return StepResult.Done("There is no test project in GitLab. Nothing was changed.");
        }

        session.Changes.Add(new ChangeRecord("Removed the test project from GitLab.", "\"Try it with a test project\" on the overview creates it again."));

        return StepResult.Done("The test project is gone, with its packages, images, releases and site. Backups made while it was there still contain it.");
    }
}

internal static class TestProjectSteps
{
    /// <summary>A failure when GitLab is not set up or not running; null when the step can go on.</summary>
    public static async Task<StepResult?> NotReadyAsync(Toolbox tools, SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var options = tools.Settings.Load().Options;

        if (options is null)
        {
            return StepResult.Failed(
                "GitLab has not been set up with this application on this computer yet. "
                + "Go back to the overview and choose \"Set up GitLab on this computer\".");
        }

        session.Options = options;

        report.Working("Looking at GitLab …");

        var gitlab = tools.GitLab(tools.Live);

        if (await gitlab.StateAsync(cancellationToken).ConfigureAwait(false) is not { IsHealthy: true }
            || !await gitlab.AnswersAsync(cancellationToken).ConfigureAwait(false))
        {
            return StepResult.Failed(
                "GitLab is not running. Start Docker Desktop and wait a few minutes, or choose \"Check the set-up\" on the overview, then try again.");
        }

        return null;
    }

    public static string Foreign(string where) =>
        "A project named " + TestProjectContent.ProjectPath + " exists at " + where + " that this application did not create. "
        + "It is left alone. Rename or remove it in GitLab if you want the test project in its place.";

    /// <summary>What a job of the pipeline shows when it passes.</summary>
    public static string Proves(string job) => job switch
    {
        "tests" => "the runner takes jobs, reaches GitLab and runs them in Docker",
        "variable" => "a job can read a CI/CD variable that GitLab keeps encrypted",
        "library" => "the package registry accepts a NuGet package",
        "app" => "a build can use a package from the registry, and the registry accepts a download",
        "container" => "the container registry accepts an image",
        "pages" => "a site can be published with GitLab Pages",
        "release" => "a version can be put on the Releases page",
        _ => "this part of the pipeline works"
    };
}
