using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.TestProject;
using GitLabSetup.Core.Wizard;
using GitLabSetup.Core.Wizard.Steps;

namespace GitLabSetup.Core.Tests.Parts;

/// <summary>The files of the test project as they travel inside the application.</summary>
public class TestProjectPartsTests
{
    private static string File(string path) => TestProjectContent.Files.Single(file => file.Path == path).Content;

    [Fact]
    public void The_application_carries_every_file_of_the_project_and_nothing_else()
    {
        Assert.Equal(
            new[]
            {
                ".gitignore",
                ".gitlab-ci.yml",
                "Dockerfile",
                "README.md",
                "site/index.html",
                "src/DemoApp/App.xaml",
                "src/DemoApp/App.xaml.cs",
                "src/DemoApp/DemoApp.csproj",
                "src/DemoApp/MainWindow.xaml",
                "src/DemoApp/MainWindow.xaml.cs",
                "src/Greeter/Greeter.csproj",
                "src/Greeter/Greeting.cs",
                "tests/Greeter.Tests/Greeter.Tests.csproj",
                "tests/Greeter.Tests/GreetingTests.cs"
            },
            TestProjectContent.Files.Select(file => file.Path));
    }

    [Fact]
    public void Every_file_has_unix_line_ends_whatever_the_disk_it_was_built_from_had()
    {
        Assert.All(TestProjectContent.Files, file =>
        {
            Assert.NotEmpty(file.Content);
            Assert.DoesNotContain("\r", file.Content, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Every_job_of_the_pipeline_has_words_for_what_it_shows()
    {
        // A job is a line that starts in the first column and is no keyword of the file itself.
        string[] keywords = ["workflow", "stages", "variables", "default"];

        var jobs = File(".gitlab-ci.yml")
            .Split('\n')
            .Where(line => line.Length > 1 && char.IsLetter(line[0]) && line.EndsWith(':'))
            .Select(line => line[..^1])
            .Except(keywords)
            .ToList();

        Assert.Equal(new[] { "tests", "variable", "library", "app", "container", "pages", "release" }, jobs);
        Assert.All(jobs, job => Assert.NotEqual(TestProjectSteps.Proves("no such job"), TestProjectSteps.Proves(job)));
    }

    [Fact]
    public void The_pipeline_and_the_check_agree_on_the_names_of_what_is_published()
    {
        var pipeline = File(".gitlab-ci.yml");

        Assert.Contains("VERSION: \"1.0.$CI_PIPELINE_IID\"", pipeline, StringComparison.Ordinal);
        Assert.Equal("1.0.7", TestProjectContent.Version(7));
        Assert.Contains("$" + TestProjectContent.Variable, pipeline, StringComparison.Ordinal);
        Assert.Contains("/generic/" + TestProjectContent.Download + "/", pipeline, StringComparison.Ordinal);
        Assert.Contains("$CI_REGISTRY_IMAGE/" + TestProjectContent.Image + ":$VERSION", pipeline, StringComparison.Ordinal);
        Assert.Contains("\"tag_name\": \"v$VERSION\"", pipeline, StringComparison.Ordinal);
        Assert.Contains("<PackageId>" + TestProjectContent.Library + "</PackageId>", File("src/Greeter/Greeter.csproj"), StringComparison.Ordinal);

        // What the check reads from the published page is what the page is made to say.
        var page = File("site/index.html").Replace("@VERSION@", "1.0.7", StringComparison.Ordinal).Replace("@SECRET@", "could be read", StringComparison.Ordinal);

        Assert.Contains(TestProjectContent.SiteProof("1.0.7"), page, StringComparison.Ordinal);
        Assert.Contains(TestProjectContent.VariableProof, page, StringComparison.Ordinal);
        Assert.Contains("SECRET_STATE=\"could be read\"", pipeline, StringComparison.Ordinal);
    }

    [Fact]
    public void The_project_holds_no_address_and_no_name_of_any_one_computer()
    {
        Assert.All(TestProjectContent.Files, file =>
        {
            Assert.DoesNotContain("http://", file.Content.Replace("http://schemas.", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("workshop", file.Content, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void The_scripts_only_ever_touch_the_project_that_carries_the_mark()
    {
        Assert.StartsWith(TestProjectContent.Mark, TestProjectContent.Description, StringComparison.Ordinal);

        foreach (var script in new[] { RailsScripts.RemoveTestProject, RailsScripts.StartTestPipeline })
        {
            Assert.Contains("start_with?('" + TestProjectContent.Mark + "')", script, StringComparison.Ordinal);
            Assert.Contains("'/" + TestProjectContent.ProjectPath + "'", script, StringComparison.Ordinal);
        }

        // The mark is checked before anything is written.
        var create = RailsScripts.CreateTestProject;

        Assert.True(create.IndexOf("@@error=foreign", StringComparison.Ordinal) < create.IndexOf("variables.create!", StringComparison.Ordinal));
        Assert.True(create.IndexOf("@@error=foreign", StringComparison.Ordinal) < create.IndexOf("Files::MultiService", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_overview_knows_whether_the_test_project_is_there_and_has_passed()
    {
        var world = new TestWorld();
        var ct = TestContext.Current.CancellationToken;

        await world.SetUpAsync(ct);

        var before = await new OverviewProbe(world.Tools).ReadAsync(ct);

        Assert.False(before.TestProject);
        Assert.Null(before.TestProjectPassedUtc);

        var run = world.Start(JobKind.TestProject);
        await run.RunAsync(ct);

        var after = await new OverviewProbe(world.Tools).ReadAsync(ct);

        Assert.True(after.TestProject);
        Assert.Equal(world.Timeline.UtcNow, after.TestProjectPassedUtc);
    }
}
