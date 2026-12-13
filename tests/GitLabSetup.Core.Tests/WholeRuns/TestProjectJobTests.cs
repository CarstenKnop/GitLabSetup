using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.TestProject;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.WholeRuns;

/// <summary>"Try it with a test project" and "Remove the test project".</summary>
public class TestProjectJobTests
{
    private readonly TestWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeProject? Project => _world.GitLab.TestProject;

    private async Task<JobRun> TryAsync()
    {
        var run = _world.Start(JobKind.TestProject);
        await run.RunAsync(Ct);

        return run;
    }

    private async Task<JobRun> RemoveAsync()
    {
        var run = _world.Start(JobKind.RemoveTestProject);
        await run.RunAsync(Ct);

        return run;
    }

    [Fact]
    public async Task A_run_creates_the_project_runs_its_pipeline_and_finds_everything_it_published()
    {
        await _world.SetUpAsync(Ct);

        var run = await TryAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);

        var project = Project!;

        Assert.StartsWith(TestProjectContent.Mark, project.Description, StringComparison.Ordinal);
        Assert.True(project.HasVariable);
        Assert.Equal(1, project.Commits);
        Assert.Equal(
            TestProjectContent.Files.ToDictionary(file => file.Path, file => file.Content),
            project.Files);

        var pipeline = Assert.Single(project.Pipelines);

        Assert.Equal("success", pipeline.Status);
        Assert.Equal(new[] { "Demo.Greeter 1.0.1" }, project.Libraries);
        Assert.Equal(new[] { "v1.0.1" }, project.Releases);

        // Every job was reported with what it shows.
        foreach (var (name, _) in pipeline.Jobs)
        {
            Assert.Contains("The job \"" + name + "\" passed: " + TestProjectSteps.Proves(name), run.Shown, StringComparison.Ordinal);
        }

        // The site was opened at the address GitLab gave it, from this computer.
        Assert.Contains(new Uri(project.SiteUrl + "/"), _world.Web.Asked);
        Assert.Contains(project.SiteUrl, run.Shown, StringComparison.Ordinal);

        Assert.Contains("Version 1.0.1", run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
        Assert.Contains("the container registry, Pages and releases", run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);

        Assert.True(_world.Settings.Current.TestProject);
        Assert.Equal(_world.Timeline.UtcNow, _world.Settings.Current.TestProjectPassedUtc);

        var change = Assert.Single(run.Session.Changes);

        Assert.Contains("root/" + TestProjectContent.ProjectPath, change.What, StringComparison.Ordinal);
        Assert.Contains("Remove the test project", change.Undo, StringComparison.Ordinal);
        Assert.Contains(run.Session.Reminders, reminder => reminder.EndsWith("/-/releases", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_files_travel_on_the_input_and_reach_neither_a_command_line_nor_the_log()
    {
        await _world.SetUpAsync(Ct);

        var run = await TryAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);

        // A word that is in the project's files and nowhere in this application's own scripts.
        const string OnlyInTheFiles = "EnableWindowsTargeting";

        Assert.Contains(TestProjectContent.Files, file => file.Content.Contains(OnlyInTheFiles, StringComparison.Ordinal));
        Assert.DoesNotContain(_world.Docker.Commands, command => command.Contains(OnlyInTheFiles, StringComparison.Ordinal));
        Assert.DoesNotContain(OnlyInTheFiles, _world.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_run_puts_nothing_in_again_and_runs_the_pipeline_once_more()
    {
        await _world.SetUpAsync(Ct);
        await TryAsync();

        var changes = _world.Docker.Changes.Count;

        var again = await TryAsync();

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(changes, _world.Docker.Changes.Count);
        Assert.Equal(1, Project!.Commits);
        Assert.Equal(2, Project.Pipelines.Count);
        Assert.Equal(new[] { "v1.0.1", "v1.0.2" }, Project.Releases);
        Assert.Contains("Nothing was changed", again.Message(StepIds.ProjectCreate), StringComparison.Ordinal);
        Assert.Contains("Version 1.0.2", again.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
        Assert.Empty(again.Session.Changes);
    }

    [Fact]
    public async Task A_file_somebody_edited_is_put_right_and_the_pipeline_of_that_commit_is_followed()
    {
        await _world.SetUpAsync(Ct);
        await TryAsync();

        Project!.Files[".gitlab-ci.yml"] = "tests:\n  script: exit 1\n";

        var again = await TryAsync();

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Equal(2, Project.Commits);
        Assert.Equal(2, Project.Pipelines.Count);
        Assert.Equal(TestProjectContent.Files.Single(file => file.Path == ".gitlab-ci.yml").Content, Project.Files[".gitlab-ci.yml"]);
        Assert.Contains("brought up to date", again.Message(StepIds.ProjectCreate), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_of_the_same_name_that_somebody_else_made_is_left_alone()
    {
        await _world.SetUpAsync(Ct);

        var theirs = new FakeProject { Description = "My own experiments." };
        theirs.Files["README.md"] = "Hands off.";
        _world.GitLab.TestProject = theirs;

        var changes = _world.Docker.Changes.Count;

        var run = await TryAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.ProjectCreate));
        Assert.Contains("did not create", run.Message(StepIds.ProjectCreate), StringComparison.Ordinal);

        var removal = await RemoveAsync();

        Assert.Equal(StepState.Failed, removal.State(StepIds.ProjectRemove));
        Assert.Contains("did not create", removal.Message(StepIds.ProjectRemove), StringComparison.Ordinal);

        Assert.Same(theirs, Project);
        Assert.Equal("Hands off.", Assert.Single(theirs.Files).Value);
        Assert.False(theirs.HasVariable);
        Assert.Empty(theirs.Pipelines);
        Assert.Equal(changes, _world.Docker.Changes.Count);
        Assert.False(_world.Settings.Current.TestProject);
    }

    [Fact]
    public async Task A_job_that_fails_names_the_part_that_does_not_work_and_trying_again_starts_a_new_pipeline()
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.FailingJob = "library";

        var run = await TryAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.ProjectPipeline));
        Assert.Contains("The job \"library\" failed", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);
        Assert.Contains("the package registry accepts a NuGet package", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);

        // The end of the job's log is in the diagnostic log, for whoever has to find out why.
        Assert.Contains("library: error: Response status code does not indicate success: 404 (Not Found).", _world.Log.Text, StringComparison.Ordinal);
        Assert.Null(_world.Settings.Current.TestProjectPassedUtc);
        Assert.True(_world.Settings.Current.TestProject);

        _world.Docker.FailingJob = null;

        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(new[] { "failed", "success" }, Project!.Pipelines.Select(pipeline => pipeline.Status));
        Assert.Equal(1, Project.Commits);
        Assert.Contains("Version 1.0.2", run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_runner_the_step_says_so_instead_of_waiting_for_ever()
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.RunnerTakesJobs = false;

        var before = _world.Timeline.UtcNow;
        var run = await TryAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.ProjectPipeline));
        Assert.Contains("No runner has taken", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);
        Assert.Contains("gitlab-runner", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);
        Assert.InRange(_world.Timeline.UtcNow - before, TestProjectPipelineStep.RunnerLimit, TestProjectPipelineStep.RunnerLimit + TimeSpan.FromMinutes(1));

        // The runner comes back: the pipeline that was waiting is the one that is followed.
        _world.Docker.RunnerTakesJobs = true;

        await run.RunAsync(Ct);

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Single(Project!.Pipelines);
    }

    [Fact]
    public async Task A_pipeline_file_that_gitlab_refuses_is_reported_in_gitlabs_words()
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.PipelineConfigError = "jobs:release config contains unknown keys: assets";

        var run = await TryAsync();

        Assert.Equal(StepState.Failed, run.State(StepIds.ProjectPipeline));
        Assert.Contains("does not accept the pipeline file", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);
        Assert.Contains("unknown keys: assets", run.Message(StepIds.ProjectPipeline), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("library", "Demo.Greeter 1.0.1 is not in the package registry")]
    [InlineData("download", "the application is not in the package registry")]
    [InlineData("image", "site:1.0.1 is not in the container registry")]
    [InlineData("release", "the release v1.0.1 is missing")]
    [InlineData("site", "the Pages site does not answer")]
    [InlineData("variable", "could not read the CI/CD variable")]
    public async Task A_green_pipeline_that_left_something_out_is_not_called_working(string forgotten, string said)
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.PipelineForgets = forgotten;

        var run = await TryAsync();

        Assert.Equal(StepState.Done, run.State(StepIds.ProjectPipeline));
        Assert.Equal(StepState.Failed, run.State(StepIds.ProjectCheck));
        Assert.Contains(said, run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
        Assert.Null(_world.Settings.Current.TestProjectPassedUtc);
    }

    [Fact]
    public async Task What_was_switched_off_in_the_set_up_is_not_asked_for()
    {
        await _world.SetUpAsync(Ct);
        _world.Settings.Remember(settings => settings.Options = settings.Options! with { Registry = false, Pages = false });
        _world.Docker.PipelineForgets = "image";

        var asked = _world.Web.Asked.Count;
        var run = await TryAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Equal(asked, _world.Web.Asked.Count);
        Assert.DoesNotContain("container registry", run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
        Assert.DoesNotContain("Pages", run.Message(StepIds.ProjectCheck), StringComparison.Ordinal);
        Assert.DoesNotContain(run.Session.Reminders, reminder => reminder.StartsWith("Its site", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Removing_takes_the_project_and_what_it_published_out_of_gitlab()
    {
        await _world.SetUpAsync(Ct);

        var projects = _world.GitLab.Projects;
        var variables = _world.GitLab.Variables;

        await TryAsync();

        Assert.Equal(projects + 1, _world.GitLab.Projects);
        Assert.NotEmpty(_world.Docker.Sites);

        var removal = await RemoveAsync();

        Assert.True(removal.Engine.IsComplete, removal.Summary);
        Assert.Null(Project);
        Assert.Empty(_world.Docker.Sites);
        Assert.Equal((projects, variables), (_world.GitLab.Projects, _world.GitLab.Variables));
        Assert.False(_world.Settings.Current.TestProject);
        Assert.Null(_world.Settings.Current.TestProjectPassedUtc);
        Assert.Contains("is gone", removal.Message(StepIds.ProjectRemove), StringComparison.Ordinal);
        Assert.Single(removal.Session.Changes);

        // Removing what is not there changes nothing and is no failure.
        var changes = _world.Docker.Changes.Count;
        var again = await RemoveAsync();

        Assert.True(again.Engine.IsComplete, again.Summary);
        Assert.Contains("Nothing was changed", again.Message(StepIds.ProjectRemove), StringComparison.Ordinal);
        Assert.Equal(changes, _world.Docker.Changes.Count);
        Assert.Empty(again.Session.Changes);
    }

    [Fact]
    public async Task A_removed_project_can_be_created_again()
    {
        await _world.SetUpAsync(Ct);
        await TryAsync();
        await RemoveAsync();

        var run = await TryAsync();

        Assert.True(run.Engine.IsComplete, run.Summary);
        Assert.Single(Project!.Pipelines);
        Assert.True(_world.Settings.Current.TestProject);
    }

    [Theory]
    [InlineData(JobKind.TestProject, StepIds.ProjectCreate)]
    [InlineData(JobKind.RemoveTestProject, StepIds.ProjectRemove)]
    public async Task Without_a_gitlab_set_up_here_the_job_says_so_and_runs_no_command(JobKind job, string step)
    {
        var run = _world.Start(job);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(step));
        Assert.Contains("has not been set up", run.Message(step), StringComparison.Ordinal);
        Assert.Empty(_world.Docker.Commands);
    }

    [Theory]
    [InlineData(JobKind.TestProject, StepIds.ProjectCreate)]
    [InlineData(JobKind.RemoveTestProject, StepIds.ProjectRemove)]
    public async Task With_gitlab_stopped_the_job_says_so_and_changes_nothing(JobKind job, string step)
    {
        await _world.SetUpAsync(Ct);
        _world.Docker.Containers[_world.Tools.Live.Container].State = "exited";

        var changes = _world.Docker.Changes.Count;
        var run = _world.Start(job);
        await run.RunAsync(Ct);

        Assert.Equal(StepState.Failed, run.State(step));
        Assert.Contains("GitLab is not running", run.Message(step), StringComparison.Ordinal);
        Assert.Equal(changes, _world.Docker.Changes.Count);
    }

    [Fact]
    public async Task No_secret_reaches_the_log_or_the_settings_while_the_project_is_tried_and_removed()
    {
        await _world.SetUpAsync(Ct);
        await TryAsync();
        await RemoveAsync();

        var live = _world.Tools.Live.Container;

        string[] secrets =
        [
            _world.Docker.Config(live).InitialPassword!,
            _world.Docker.Config(live).Secret!,
            _world.GitLab.Runners.Values.Single().Token
        ];

        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, _world.Log.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, System.Text.Json.JsonSerializer.Serialize(_world.Settings.Current), StringComparison.Ordinal);
        }
    }
}
