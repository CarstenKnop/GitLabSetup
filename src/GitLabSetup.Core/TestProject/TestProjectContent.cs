using System.Reflection;

namespace GitLabSetup.Core.TestProject;

/// <param name="Path">Where the file lives in the project, with forward slashes.</param>
/// <param name="Content">The text of the file, with Unix line ends.</param>
public sealed record ProjectFile(string Path, string Content);

/// <summary>
/// The test project: a small Windows application, a library it uses, tests, a website and
/// a pipeline that sends each of them through one part of GitLab. Its files lie in the
/// folder "Content" beside this file and travel inside the application.
/// </summary>
public static class TestProjectContent
{
    /// <summary>The last part of the project's address. Fixed, so the application finds its project again.</summary>
    public const string ProjectPath = "gitlab-setup-test";

    public const string ProjectName = "GitLab Setup test project";

    /// <summary>How the project's description begins. A project without it is somebody else's and is left alone.</summary>
    public const string Mark = "Test project of GitLab Setup.";

    public const string Description =
        Mark + " It shows that pipelines, the package registry, the container registry, Pages and releases work. Safe to remove.";

    /// <summary>The CI/CD variable the pipeline reads. GitLab makes its value up; the application never sees it.</summary>
    public const string Variable = "DEMO_SECRET";

    public const string Library = "Demo.Greeter";

    public const string Download = "demo-app";

    public const string Image = "site";

    /// <summary>What the published site says when the pipeline could read the variable.</summary>
    public const string VariableProof = Variable + " could be read";

    private const string Prefix = "TestProjectContent/";

    private static readonly Lazy<IReadOnlyList<ProjectFile>> Loaded = new(Load);

    public static IReadOnlyList<ProjectFile> Files => Loaded.Value;

    /// <summary>The version a pipeline publishes: 1.0 and the number of the pipeline within the project.</summary>
    public static string Version(int pipelineNumber) =>
        "1.0." + pipelineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>How the published site names its version, for the check from outside.</summary>
    public static string SiteProof(string version) => "name=\"gitlab-setup-test\" content=\"" + version + "\"";

    private static IReadOnlyList<ProjectFile> Load()
    {
        var assembly = typeof(TestProjectContent).Assembly;
        var files = new List<ProjectFile>();

        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);

            files.Add(new ProjectFile(
                name[Prefix.Length..].Replace('\\', '/'),
                reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal)));
        }

        return [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)];
    }
}
