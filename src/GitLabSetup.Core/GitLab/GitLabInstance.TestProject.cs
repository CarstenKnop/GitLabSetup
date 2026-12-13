using System.Globalization;
using System.Text.Json;
using GitLabSetup.Core.TestProject;

namespace GitLabSetup.Core.GitLab;

/// <param name="Name">The job's name in the pipeline file.</param>
/// <param name="Status">GitLab's word: created, pending, running, success, failed, canceled, skipped, manual.</param>
/// <param name="LogTail">The last lines of the job's log, for a job that failed.</param>
public sealed record PipelineJob(string Name, string Status, IReadOnlyList<string> LogTail)
{
    public bool Passed => Status == "success";

    public bool Failed => Status == "failed";
}

/// <param name="Id">The pipeline's number in this GitLab.</param>
/// <param name="Number">Its number within the project; the version it publishes ends in it.</param>
/// <param name="ConfigError">What GitLab says is wrong with the pipeline file, or empty.</param>
public sealed record ProjectPipeline(int Id, int Number, string Status, string ConfigError, IReadOnlyList<PipelineJob> Jobs)
{
    public bool IsFinished => Status is "success" or "failed" or "canceled" or "skipped";

    public bool Passed => Status == "success";

    /// <summary>Nothing has started yet: every job waits for a runner to take it.</summary>
    public bool IsWaitingForRunner => Status is "pending" or "created" && Jobs.All(job => job.Status is "pending" or "created");
}

/// <param name="Exists">A project is at the test project's address.</param>
/// <param name="Ours">It carries this application's mark. False means: somebody else's, hands off.</param>
public sealed record TestProjectState(bool Exists, bool Ours, string FullPath, string Url, ProjectPipeline? Pipeline)
{
    public static TestProjectState None { get; } = new(false, false, string.Empty, string.Empty, null);
}

/// <param name="Created">The project was not there before.</param>
/// <param name="Committed">Files were put in or brought up to date, which starts a pipeline by itself.</param>
public sealed record TestProjectCreation(bool Created, bool Committed, string FullPath, string Url);

/// <summary>What a pipeline of the test project left behind in GitLab. Each entry is "name version".</summary>
public sealed record TestProjectResults(
    IReadOnlyList<string> Libraries,
    IReadOnlyList<string> Downloads,
    IReadOnlyList<string> Images,
    IReadOnlyList<string> Releases,
    string PagesUrl);

public enum TestProjectRemoval
{
    Removed,

    /// <summary>There was none.</summary>
    Nothing,

    /// <summary>A project is at that address that this application did not create.</summary>
    Foreign,

    Failed
}

public sealed partial class GitLabInstance
{
    public async Task<TestProjectState> TestProjectAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Look at the test project", RailsScripts.TestProjectState, true, cancellationToken).ConfigureAwait(false);
        var path = Value(values, "project");

        if (path.Length == 0 || path == "none")
        {
            return TestProjectState.None;
        }

        ProjectPipeline? pipeline = null;

        var id = Number(values, "pipeline");

        if (id > 0)
        {
            var jobs = Value(values, "jobs")
                .Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(name => new PipelineJob(name, Value(values, "job:" + name), LogTail(values, name)))
                .ToList();

            pipeline = new ProjectPipeline(id, Number(values, "number"), Value(values, "status"), Value(values, "config"), jobs);
        }

        return new TestProjectState(true, Value(values, "ours") == "true", path, Value(values, "url"), pipeline);
    }

    /// <summary>
    /// Creates the project when it is missing, gives it its CI/CD variable, and puts in
    /// every file that is missing or differs. The files travel on the command's input.
    /// </summary>
    public async Task<TestProjectCreation> CreateTestProjectAsync(IReadOnlyList<ProjectFile> files, CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Serialize(new
        {
            name = TestProjectContent.ProjectName,
            path = TestProjectContent.ProjectPath,
            mark = TestProjectContent.Mark,
            description = TestProjectContent.Description,
            message = "Files of the test project, from GitLab Setup",
            files = files.Select(file => new { path = file.Path, content = file.Content })
        });

        var values = await RailsAsync("Create the test project", RailsScripts.CreateTestProject, true, cancellationToken, input).ConfigureAwait(false);
        var error = Value(values, "error");

        if (error == "foreign")
        {
            throw new GitLabCommandException(
                "A project named " + TestProjectContent.ProjectPath + " exists that this application did not create. It was left alone.", string.Empty);
        }

        if (error.Length > 0 || Value(values, "project").Length == 0)
        {
            throw new GitLabCommandException("GitLab could not create the test project" + (error.Length > 0 ? ": " + error : "."), error);
        }

        return new TestProjectCreation(Value(values, "created") == "true", Value(values, "commit") == "made", Value(values, "project"), Value(values, "url"));
    }

    /// <summary>Starts a pipeline on the project's main branch. Returns its number in this GitLab.</summary>
    public async Task<int> StartTestPipelineAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Start a pipeline of the test project", RailsScripts.StartTestPipeline, true, cancellationToken).ConfigureAwait(false);
        var id = Number(values, "pipeline");

        return id > 0
            ? id
            : throw new GitLabCommandException("GitLab did not start a pipeline for the test project: " + Value(values, "error"), Value(values, "error"));
    }

    public async Task<TestProjectResults> TestProjectResultsAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Look at what the pipeline published", RailsScripts.TestProjectResults, true, cancellationToken).ConfigureAwait(false);

        return new TestProjectResults(List(values, "nuget"), List(values, "generic"), List(values, "images"), List(values, "releases"), Value(values, "pagesurl"));
    }

    public async Task<TestProjectRemoval> RemoveTestProjectAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Remove the test project", RailsScripts.RemoveTestProject, true, cancellationToken).ConfigureAwait(false);

        return Value(values, "removed") switch
        {
            "true" => TestProjectRemoval.Removed,
            "none" => TestProjectRemoval.Nothing,
            "foreign" => TestProjectRemoval.Foreign,
            _ => TestProjectRemoval.Failed
        };
    }

    private static string[] List(Dictionary<string, string> values, string key) =>
        Value(values, key).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static List<string> LogTail(Dictionary<string, string> values, string job)
    {
        var lines = new List<string>();

        for (var index = 0; values.TryGetValue("log:" + job + ":" + index.ToString(CultureInfo.InvariantCulture), out var line); index++)
        {
            lines.Add(line);
        }

        return lines;
    }
}

public static partial class RailsScripts
{
    private const string FindTestProject =
        "a = User.find_by(id: 1) || User.admins.order(:id).first; " +
        "p = Project.find_by_full_path(a.namespace.full_path + '/" + TestProjectContent.ProjectPath + "'); ";

    private const string Ours = "p.description.to_s.start_with?('" + TestProjectContent.Mark + "')";

    /// <summary>The project, its newest pipeline, every job of it, and the end of the log of each job that failed.</summary>
    public const string TestProjectState =
        FindTestProject +
        "if p.nil? then puts '@@project=none'; exit; end; " +
        "puts '@@project=' + p.full_path; " +
        "puts '@@url=' + p.web_url; " +
        "puts '@@ours=' + " + Ours + ".to_s; " +
        "pl = p.all_pipelines.order(:id).last; " +
        "if pl then " +
        "puts '@@pipeline=' + pl.id.to_s; " +
        "puts '@@number=' + pl.iid.to_s; " +
        "puts '@@status=' + pl.status.to_s; " +
        "puts '@@config=' + pl.messages.map(&:content).join(' / ')[0, 400]; " +
        "js = pl.builds.latest.order(:id).to_a; " +
        "puts '@@jobs=' + js.map(&:name).join('|'); " +
        "js.each { |b| puts '@@job:' + b.name + '=' + b.status.to_s; " +
        """if b.failed? then b.trace.raw.to_s.gsub(/\e\[[0-9;]*[A-Za-z]/, '').gsub(/section_(start|end):\d+:\S+/, '').lines.map(&:strip).reject(&:empty?).last(25).each_with_index { |l, i| puts '@@log:' + b.name + ':' + i.to_s + '=' + l[0, 300] } end }; """ +
        "end";

    /// <summary>
    /// Expects on its input, as JSON: name, path, mark, description, message, and the
    /// files with path and content. The value of the CI/CD variable is made up inside
    /// GitLab and never leaves it.
    /// </summary>
    public const string CreateTestProject =
        "d = JSON.parse(STDIN.read); " +
        "a = User.find_by(id: 1) || User.admins.order(:id).first; " +
        "p = Project.find_by_full_path(a.namespace.full_path + '/' + d['path']); " +
        "if p.nil? then " +
        "p = Projects::CreateService.new(a, { name: d['name'], path: d['path'], namespace_id: a.namespace_id, description: d['description'], visibility_level: 0 }).execute; " +
        "unless p.persisted? then puts '@@error=' + p.errors.full_messages.join('; '); exit; end; " +
        "puts '@@created=true'; " +
        "end; " +
        "unless p.description.to_s.start_with?(d['mark']) then puts '@@error=foreign'; exit; end; " +
        "p.variables.create!(key: '" + TestProjectContent.Variable + "', value: SecureRandom.hex(16), masked: true) unless p.variables.exists?(key: '" + TestProjectContent.Variable + "'); " +
        "acts = d['files'].filter_map { |f| " +
        "b = p.repository.empty? ? nil : p.repository.blob_at('main', f['path']); " +
        "if b.nil? then ({ action: 'create', file_path: f['path'], content: f['content'] }) " +
        "elsif b.data.to_s.dup.force_encoding('UTF-8') != f['content'] then ({ action: 'update', file_path: f['path'], content: f['content'] }) end }; " +
        "if acts.empty? then puts '@@commit=none' else " +
        "o = { branch_name: 'main', commit_message: d['message'], actions: acts }; " +
        "o[:start_branch] = 'main' unless p.repository.empty?; " +
        "r = Files::MultiService.new(p, a, o).execute; " +
        "puts '@@commit=' + (r[:status] == :success ? 'made' : 'failed'); " +
        "puts '@@error=' + r[:message].to_s unless r[:status] == :success; " +
        "end; " +
        "puts '@@project=' + p.full_path; " +
        "puts '@@url=' + p.web_url";

    public const string StartTestPipeline =
        FindTestProject +
        "if p.nil? || !" + Ours + " then puts '@@error=there is no test project'; exit; end; " +
        "r = Ci::CreatePipelineService.new(p, a, ref: 'main').execute(:web); " +
        "pl = r.payload; " +
        "if pl.respond_to?(:persisted?) && pl.persisted? then puts '@@pipeline=' + pl.id.to_s else puts '@@error=' + r.message.to_s end";

    public const string TestProjectResults =
        FindTestProject +
        "if p.nil? then puts '@@project=none'; exit; end; " +
        "puts '@@project=' + p.full_path; " +
        "puts '@@nuget=' + p.packages.where(package_type: :nuget).pluck(:name, :version).map { |n, v| n + ' ' + v }.join('|'); " +
        "puts '@@generic=' + p.packages.where(package_type: :generic).pluck(:name, :version).map { |n, v| n + ' ' + v }.join('|'); " +
        "puts '@@images=' + (p.container_repositories.flat_map { |r| r.tags.map { |t| r.name + ' ' + t.name } }.join('|') rescue ''); " +
        "puts '@@releases=' + p.releases.order(:id).map(&:tag).join('|'); " +
        "puts '@@pagesurl=' + (Gitlab::Pages::UrlBuilder.new(p).pages_url rescue '').to_s";

    public const string RemoveTestProject =
        FindTestProject +
        "if p.nil? then puts '@@removed=none'; exit; end; " +
        "unless " + Ours + " then puts '@@removed=foreign'; exit; end; " +
        "ok = Projects::DestroyService.new(p, a).execute; " +
        "puts '@@removed=' + (ok ? 'true' : 'false')";
}
