using System.Net;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Tests.Fakes;

namespace GitLabSetup.Core.Tests.Parts;

/// <summary>Found in the first real restore test.</summary>
public class RestoreTestPartsTests
{
    [Fact]
    public void The_digest_keeps_what_happened_counts_the_expected_refusals_and_names_the_rest()
    {
        var digest = RestoreDigest.Of(
        [
            "2026-12-11 00:13:12 UTC -- Unpacking backup ... done",
            "ERROR:  must be owner of extension pg_trgm",
            "ERROR:  must be owner of extension btree_gist",
            "ERROR:  must be owner of extension amcheck",
            "WARNING:  no privileges could be revoked for \"public\"",
            "WARNING:  no privileges were granted for \"public\"",
            "ALTER TABLE",
            "SET",
            "ERROR:  could not open file \"base/1/2\": No such file or directory",
            "{\"command.name\":\"restore\",\"msg\":\"completed restore\"}",
            "  2026-12-11 00:13:55 UTC -- Restore task is done."
        ]);

        Assert.Equal(5, digest.ExpectedErrors);
        Assert.Equal(new[] { "ERROR:  could not open file \"base/1/2\": No such file or directory" }, digest.OtherErrors);
        Assert.Equal(
            new[]
            {
                "2026-12-11 00:13:12 UTC -- Unpacking backup ... done",
                "{\"command.name\":\"restore\",\"msg\":\"completed restore\"}",
                "2026-12-11 00:13:55 UTC -- Restore task is done."
            },
            digest.Progress);
    }

    [Fact]
    public void A_check_line_is_a_problem_only_where_its_answer_is_the_bad_one()
    {
        var problems = GitLabInstance.CheckProblems(
        [
            "All migrations up? ... yes",
            "Database contains orphaned GroupMembers? ... no",
            "Tables are truncated? ... skipped",
            "Uploads directory exists? ... \u001b[31mno\u001b[0m",
            "Sidekiq: ... Running? ... no",
            "Number of Sidekiq processes (cluster/worker) ... 1/1",
            "Checking GitLab App ... Finished"
        ]);

        Assert.Equal(new[] { "Uploads directory exists? ... no", "Sidekiq: ... Running? ... no" }, problems);
        Assert.Equal(
            new[] { "Database contains orphaned GroupMembers? ... yes" },
            GitLabInstance.CheckProblems(["Database contains orphaned GroupMembers? ... yes"]));
    }

    /// <summary>A line of the real log: GitLab 19.6.3 in its single mode, 12 December 2026.</summary>
    internal const string CannotLoad =
        "2026-12-12_04:23:42.03659 {\"timestamp\":\"2026-12-12T04:23:42.036Z\",\"pid\":3733,\"message\":\"! Unable to load application: "
        + "ArgumentError: Can't reinstall subscriptions. GitlabSchema is using #\\u003cGitlab::Graphql::Subscriptions::ActionCableWithLoadBalancing:0x00007f0b7d6e19c0\\u003e, can't also add it\"}";

    [Fact]
    public void A_web_server_that_cannot_load_is_recognised_by_what_it_says_and_how_often()
    {
        string[] once = ["Configuring GitLab...", CannotLoad, "Puma starting in single mode..."];

        Assert.Null(WebServerFailure.Find(once));
        Assert.Null(WebServerFailure.Find(["Puma starting in cluster mode...", "* Listening on unix:///var/opt/gitlab/gitlab-rails/sockets/gitlab.socket"]));

        var failure = WebServerFailure.Find([.. once, "...", CannotLoad, "...", CannotLoad, "WARNING: Puma is running in Single mode"]);

        Assert.NotNull(failure);
        Assert.Equal(3, failure.Times);
        Assert.Equal(
            "ArgumentError: Can't reinstall subscriptions. GitlabSchema is using #<Gitlab::Graphql::Subscriptions::ActionCableWithLoadBalancing:0x00007f0b7d6e19c0>, can't also add it",
            failure.Reason);
        Assert.EndsWith("WARNING: Puma is running in Single mode", failure.Tail, StringComparison.Ordinal);
    }

    [Fact]
    public void Memory_in_use_is_read_from_what_docker_prints_for_each_container()
    {
        const long Mega = 1024 * 1024;

        Assert.Equal(
            (long)(10.6 * 1024 * Mega) + (long)(2.344 * 1024 * Mega) + 512 * Mega,
            MemoryUsage.Sum(["10.6GiB / 15.49GiB", "2.344GiB / 15.49GiB", "512MiB / 15.49GiB", "-- / --", ""]));
        Assert.Equal(1536 * 1024, MemoryUsage.Sum(["1.5MiB / 2GiB"]));
        Assert.Null(MemoryUsage.Sum([]));
        Assert.Null(MemoryUsage.Sum(["Error response from daemon"]));
    }

    [Fact]
    public void Only_a_copy_that_is_asked_to_be_frugal_gets_the_settings_for_little_memory()
    {
        var options = new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "workshop" };
        var live = Deployment.Live(@"C:\GitLab");

        var usual = ComposeFile.Render(options, live);
        var frugal = ComposeFile.Render(options with { Frugal = true }, live);

        Assert.DoesNotContain("puma[", usual, StringComparison.Ordinal);
        Assert.DoesNotContain("prometheus_monitoring", usual, StringComparison.Ordinal);
        Assert.Contains(
            "        puma['worker_processes'] = 2\n        sidekiq['concurrency'] = 5\n        prometheus_monitoring['enable'] = false\n        gitlab_kas['enable'] = false\n    ports:\n",
            frugal,
            StringComparison.Ordinal);
    }
}

/// <summary>Found in a real run: an idle runner's last contact can be an hour old, and it is still online.</summary>
public class RunnerOnlineScriptTests
{
    [Fact]
    public void Whether_the_runner_is_in_touch_is_gitlabs_own_answer_not_a_time_limit_of_this_application()
    {
        var script = RailsScripts.RunnerOnline("GitLab Setup runner on workshop");

        Assert.Contains("r.online?", script, StringComparison.Ordinal);
        Assert.DoesNotContain("minutes.ago", script, StringComparison.Ordinal);
        Assert.DoesNotContain("contacted_at", script, StringComparison.Ordinal);
    }
}

/// <summary>Versions, the choices, and the Compose file written from them.</summary>
public class GitLabPartsTests
{
    private static readonly InstallOptions Usual = new() { ImageTag = "19.6.1-ee.0", Hostname = "workshop" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- versions --------------------------------------------------------------

    [Theory]
    [InlineData("19.6.1-ee.0", "19.6.1")]
    [InlineData("17.11.4-ee.0", "17.11.4")]
    public void An_exact_release_tag_is_a_version(string tag, string number)
    {
        var version = GitLabVersion.FromTag(tag);

        Assert.NotNull(version);
        Assert.Equal(number, version.Number);
        Assert.Equal(tag, version.Tag);
        Assert.Equal("gitlab/gitlab-ee:" + tag, version.Image);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("nightly")]
    [InlineData("19.6.1")]
    [InlineData("19.6.1-ce.0")]
    [InlineData("19.6.1-ee.1")]
    [InlineData("19.7.0-rc42.ee.0")]
    [InlineData("v19.6.1-ee.0")]
    [InlineData("19.6.1-ee.0 && whoami")]
    public void Anything_else_is_not_a_version_to_pin(string? tag)
    {
        Assert.Null(GitLabVersion.FromTag(tag));
    }

    [Theory]
    [InlineData("gitlab/gitlab-ee:19.6.1-ee.0", true)]
    [InlineData("gitlab/gitlab-ce:19.6.1-ee.0", false)]
    [InlineData("registry.example.com/gitlab/gitlab-ee:19.6.1-ee.0", false)]
    [InlineData("gitlab/gitlab-ee", false)]
    [InlineData("gitlab/gitlab-ee:latest", false)]
    [InlineData(null, false)]
    public void Only_the_official_image_tells_a_version(string? image, bool known)
    {
        Assert.Equal(known, GitLabVersion.FromImage(image) is not null);
    }

    [Fact]
    public void Versions_are_ordered_by_number_not_by_text()
    {
        Assert.True(new GitLabVersion(19, 10, 0) > new GitLabVersion(19, 9, 9));
        Assert.True(new GitLabVersion(19, 6, 1) >= new GitLabVersion(19, 6, 1));
        Assert.True(new GitLabVersion(18, 11, 9) < new GitLabVersion(19, 0, 0));
        Assert.Equal("19.6.1", new GitLabVersion(19, 6, 1).ToString());
    }

    [Fact]
    public void The_list_from_docker_hub_keeps_release_versions_only_newest_first()
    {
        const string body = """
            {"count":7,"results":[
              {"name":"19.6.0-ee.0"},{"name":"latest"},{"name":"19.6.1-ee.0"},{"name":"19.10.0-ee.0"},
              {"name":"19.6.1-ee.0"},{"name":"19.7.0-rc42.ee.0"},{"other":1}]}
            """;

        Assert.Equal(
            new[] { new GitLabVersion(19, 10, 0), new GitLabVersion(19, 6, 1), new GitLabVersion(19, 6, 0) },
            DockerHubCatalog.Parse(body));
        Assert.Empty(DockerHubCatalog.Parse("{}"));
        Assert.Empty(DockerHubCatalog.Parse("{\"results\":\"none\"}"));
    }

    [Fact]
    public async Task The_list_is_asked_for_at_docker_hub_and_nowhere_else()
    {
        var handler = new StubHttpHandler().Enqueue(HttpStatusCode.OK, "{\"results\":[{\"name\":\"19.6.1-ee.0\"}]}");
        using var http = new HttpClient(handler);
        var log = new RecordingLog();

        var versions = await new DockerHubCatalog(http, log).AvailableAsync(Ct);

        Assert.Equal(new[] { new GitLabVersion(19, 6, 1) }, versions);

        var request = Assert.Single(handler.Requests);

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("hub.docker.com", request.Uri.Host);
        Assert.Equal("/v2/repositories/gitlab/gitlab-ee/tags", request.Uri.AbsolutePath);
        Assert.Null(request.Header("Authorization"));
    }

    [Fact]
    public async Task A_list_that_cannot_be_fetched_is_an_empty_list_and_a_line_in_the_log()
    {
        var handler = new StubHttpHandler()
            .Enqueue(HttpStatusCode.ServiceUnavailable)
            .EnqueueFailure(new HttpRequestException("No such host is known."))
            .Enqueue(HttpStatusCode.OK, "<html>a sign-in page</html>", "text/html");
        using var http = new HttpClient(handler);
        var log = new RecordingLog();
        var catalog = new DockerHubCatalog(http, log);

        Assert.Empty(await catalog.AvailableAsync(Ct));
        Assert.Empty(await catalog.AvailableAsync(Ct));
        Assert.Empty(await catalog.AvailableAsync(Ct));

        var warnings = log.Messages(LogLevel.Warning).ToList();

        Assert.Equal(3, warnings.Count);
        Assert.Equal("Docker Hub answered 503 to the question for versions.", warnings[0]);
        Assert.Equal("The list of versions could not be fetched: No such host is known.", warnings[1]);
    }

    // ----- the choices -----------------------------------------------------------

    [Fact]
    public void The_addresses_follow_from_the_name_and_the_ports()
    {
        Assert.Equal("http://workshop:8081", Usual.ExternalUrl);
        Assert.Equal("http://workshop:8091", Usual.PagesUrl);
        Assert.Equal("http://workshop:5050", Usual.RegistryUrl);
        Assert.Equal("http://workshop:8929", (Usual with { WebPort = 8929 }).ExternalUrl);

        // Port 80 is the one a browser assumes, so it is not written.
        Assert.Equal("http://workshop", (Usual with { WebPort = 80 }).ExternalUrl);
        Assert.Equal("gitlab/gitlab-ee:19.6.1-ee.0", Usual.Image);
        Assert.Equal(new GitLabVersion(19, 6, 1), Usual.Version);
        Assert.Equal(new[] { 8081, 2222, 8091, 5050 }, Usual.Ports().Select(entry => entry.Port));
        Assert.Equal(new[] { 8081, 2222 }, (Usual with { Pages = false, Registry = false }).Ports().Select(entry => entry.Port));
        Assert.Empty(Usual.Problems());
    }

    [Fact]
    public void Each_thing_wrong_with_the_choices_gets_a_sentence()
    {
        Assert.Equal(
            new[] { "The version has to be an exact Enterprise Edition tag such as 19.6.1-ee.0." },
            (Usual with { ImageTag = "latest" }).Problems());
        Assert.Equal(
            new[] { "The name may contain letters, digits, dots and hyphens only, for example the name of this computer." },
            (Usual with { Hostname = "my computer" }).Problems());
        Assert.Equal(
            new[] { "The port for the GitLab website has to be a number between 1 and 65535." },
            (Usual with { WebPort = 0 }).Problems());
        Assert.Equal(
            new[] { "The port for the container registry has to be a number between 1 and 65535." },
            (Usual with { RegistryPort = 70000 }).Problems());
        Assert.Equal(
            new[] { "Port 2222 is used twice: for Git over SSH and for GitLab Pages. Each needs its own." },
            (Usual with { PagesPort = 2222 }).Problems());

        Assert.Equal(
            new[] { "Port 8090 for GitLab Pages is one that GitLab uses for itself inside its container. Choose another number." },
            (Usual with { PagesPort = 8090 }).Problems());
        Assert.Equal(
            new[] { "Port 8080 for the GitLab website is one that GitLab uses for itself inside its container. Choose another number." },
            (Usual with { WebPort = 8080 }).Problems());
        Assert.Single((Usual with { RegistryPort = 5000 }).Problems());

        // Git over SSH is the one port that is not the same number inside: any free one will do.
        Assert.Empty((Usual with { SshPort = 22 }).Problems());
        Assert.Empty((Usual with { SshPort = 8080 }).Problems());

        // A port of something that is switched off is not looked at.
        Assert.Empty((Usual with { Pages = false, PagesPort = 2222 }).Problems());
        Assert.Empty((Usual with { Registry = false, RegistryPort = 0 }).Problems());
    }

    [Theory]
    [InlineData("workshop", true)]
    [InlineData("WORKSHOP-2", true)]
    [InlineData("gitlab.example.com", true)]
    [InlineData("a", true)]
    [InlineData("localhost", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("-workshop", false)]
    [InlineData("workshop-", false)]
    [InlineData("work..shop", false)]
    [InlineData("my computer", false)]
    [InlineData("work_shop", false)]
    [InlineData("workshop'\n  privileged: true", false)]
    [InlineData("http://workshop:8081", false)]
    public void A_name_is_letters_digits_dots_and_hyphens(string? name, bool valid)
    {
        Assert.Equal(valid, InstallOptions.IsHostname(name));
    }

    [Fact]
    public void The_fingerprint_changes_with_everything_the_person_approved()
    {
        var fingerprint = Usual.Fingerprint();

        Assert.Equal("19.6.1-ee.0|workshop|8081|2222|True:8091|True:5050", fingerprint);
        Assert.Equal(fingerprint, (Usual with { }).Fingerprint());

        InstallOptions[] others =
        [
            Usual with { ImageTag = "19.6.0-ee.0" }, Usual with { Hostname = "other" }, Usual with { WebPort = 8929 },
            Usual with { SshPort = 2223 }, Usual with { Pages = false }, Usual with { PagesPort = 8093 },
            Usual with { Registry = false }, Usual with { RegistryPort = 5051 }
        ];

        Assert.All(others, other => Assert.NotEqual(fingerprint, other.Fingerprint()));

        // The number of web processes is part of it only where the person chose one, so
        // that a plan approved before the choice existed is still approved.
        Assert.Equal(fingerprint, (Usual with { WebProcesses = 0 }).Fingerprint());
        Assert.Equal(fingerprint + "|web:4", (Usual with { WebProcesses = 4 }).Fingerprint());
    }

    [Fact]
    public void The_number_of_web_processes_is_two_or_more_or_left_to_gitlab()
    {
        const string Problem = "The number of web processes has to be between 2 and 64, or 0 to let GitLab decide. GitLab does not work properly with one.";

        Assert.All(new[] { 0, 2, 4, 64 }, number => Assert.Empty((Usual with { WebProcesses = number }).Problems()));
        Assert.All(new[] { -1, 1, 65 }, number => Assert.Equal(new[] { Problem }, (Usual with { WebProcesses = number }).Problems()));

        // Settings and backups written before the choice existed read as "GitLab decides".
        var old = System.Text.Json.JsonSerializer.Deserialize<InstallOptions>("{\"ImageTag\":\"19.6.1-ee.0\",\"Hostname\":\"workshop\"}")!;

        Assert.Equal(0, old.WebProcesses);
    }

    [Fact]
    public void The_description_names_the_web_processes_only_where_a_number_was_chosen()
    {
        var live = Deployment.Live(@"C:\GitLab");

        Assert.DoesNotContain("puma[", ComposeFile.Render(Usual, live), StringComparison.Ordinal);
        Assert.Contains("        puma['worker_processes'] = 3\n    ports:\n", ComposeFile.Render(Usual with { WebProcesses = 3 }, live), StringComparison.Ordinal);

        // The throw-away copy runs with two processes whatever the real GitLab was given.
        var copy = ComposeFile.Render(Usual with { WebProcesses = 3, Frugal = true }, live);

        Assert.Contains("puma['worker_processes'] = 2\n", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("puma['worker_processes'] = 3", copy, StringComparison.Ordinal);
    }

    // ----- the compose file ------------------------------------------------------

    [Fact]
    public void The_compose_file_for_the_usual_choices()
    {
        const string expected = """
            # Written by GitLab Setup. Change it through the application, not by hand:
            # the application compares this file with what it would write itself.
            name: gitlab
            services:
              gitlab:
                image: gitlab/gitlab-ee:19.6.1-ee.0
                container_name: gitlab
                restart: always
                hostname: 'workshop'
                shm_size: '256m'
                environment:
                  GITLAB_OMNIBUS_CONFIG: |
                    external_url 'http://workshop:8081'
                    gitlab_rails['gitlab_shell_ssh_port'] = 2222
                    pages_external_url 'http://workshop:8091'
                    gitlab_pages['namespace_in_path'] = true
                    registry_external_url 'http://workshop:5050'
                    registry['database']['enabled'] = false
                ports:
                  - '8081:8081'
                  - '2222:22'
                  - '8091:8091'
                  - '5050:5050'
                volumes:
                  - gitlab_config:/etc/gitlab
                  - gitlab_logs:/var/log/gitlab
                  - gitlab_data:/var/opt/gitlab
            volumes:
              gitlab_config:
                name: gitlab_config
              gitlab_logs:
                name: gitlab_logs
              gitlab_data:
                name: gitlab_data

            """;

        var text = ComposeFile.Render(Usual, Deployment.Live(TestWorld.Home));

        Assert.Equal(expected.ReplaceLineEndings("\n"), text);
        Assert.Equal(text, ComposeFile.Render(Usual with { }, Deployment.Live(TestWorld.Home)));

        // No secret and no password is ever part of it.
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_pages_and_registry_their_lines_and_ports_are_gone()
    {
        var text = ComposeFile.Render(Usual with { Pages = false, Registry = false, WebPort = 8929 }, Deployment.Live(TestWorld.Home));

        Assert.Contains("external_url 'http://workshop:8929'", text, StringComparison.Ordinal);
        Assert.Contains("      - '8929:8929'\n      - '2222:22'\n    volumes:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pages", text, StringComparison.Ordinal);
        Assert.DoesNotContain("registry", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_copy_shares_no_name_with_the_real_one_and_listens_on_this_computer_only()
    {
        var live = Deployment.Live(TestWorld.Home);
        var test = Deployment.RestoreTest(TestWorld.Home);

        Assert.NotEqual(live.Project, test.Project);
        Assert.NotEqual(live.Container, test.Container);
        Assert.NotEqual(live.ComposeFolder, test.ComposeFolder);
        Assert.Empty(live.Volumes.Intersect(test.Volumes));
        Assert.Equal(@"C:\GitLab\compose\docker-compose.yml", live.ComposeFile);

        var text = ComposeFile.Render(
            new InstallOptions { ImageTag = "19.6.1-ee.0", Hostname = "localhost", WebPort = 18080, SshPort = 18022, Pages = false, Registry = false, LocalOnly = true },
            test);

        Assert.Contains("name: gitlab-restore-test\n", text, StringComparison.Ordinal);
        Assert.Contains("container_name: gitlab-restore-test\n", text, StringComparison.Ordinal);
        Assert.Contains("      - '127.0.0.1:18080:18080'\n      - '127.0.0.1:18022:22'\n", text, StringComparison.Ordinal);
        Assert.Contains("      - gitlab_restore_test_data:/var/opt/gitlab\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("gitlab_data", text, StringComparison.Ordinal);
        Assert.DoesNotContain("gitlab_config:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Choices_that_are_wrong_never_become_a_file()
    {
        var injected = Usual with { Hostname = "x'\n    privileged: true\n    #" };

        var error = Assert.Throws<ArgumentException>(() => ComposeFile.Render(injected, Deployment.Live(TestWorld.Home)));

        Assert.StartsWith("The name may contain letters, digits, dots and hyphens only", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => ComposeFile.Render(Usual with { ImageTag = "latest" }, Deployment.Live(TestWorld.Home)));
    }

    // ----- talking to the GitLab inside ------------------------------------------

    [Fact]
    public void Answers_are_picked_out_of_whatever_else_was_printed()
    {
        var values = GitLabInstance.Marked(
        [
            "warning: something GitLab prints on every start",
            "  @@projects=3  ",
            "@@token=abc=def",
            "@@empty=",
            "@@=nothing",
            "@@no-value",
            "projects=99"
        ]);

        Assert.Equal(3, values.Count);
        Assert.Equal("3", values["projects"]);
        Assert.Equal("abc=def", values["token"]);
        Assert.Equal(string.Empty, values["empty"]);
    }

    [Fact]
    public void The_check_of_encrypted_values_is_read_from_its_sum_and_silence_is_not_a_pass()
    {
        const string prefix = "I, [2026-12-10T02:00:00.000000 #1234]  INFO -- : ";

        Assert.Equal(0, GitLabInstance.UnreadableIn(
        [
            prefix + "Checking encrypted values in the database",
            prefix + "\u001b[32m- Ci::Variable failures: 0\u001b[0m",
            prefix + "\u001b[32m- User failures: 0\u001b[0m",
            prefix + "Total: 0 row(s) affected",
            prefix + "Done!"
        ]));
        Assert.Equal(5, GitLabInstance.UnreadableIn(
        [
            prefix + "\u001b[31m- Ci::Variable failures: 3\u001b[0m",
            prefix + "\u001b[31m- User failures: 2\u001b[0m",
            prefix + "Total: 5 row(s) affected"
        ]));

        // Whichever of the two is printed is enough, and the larger one counts.
        Assert.Equal(3, GitLabInstance.UnreadableIn(["- Ci::Variable failures: 3"]));
        Assert.Equal(7, GitLabInstance.UnreadableIn(["- Ci::Variable failures: 0", "Total: 7 row(s) affected"]));

        Assert.Null(GitLabInstance.UnreadableIn([]));
        Assert.Null(GitLabInstance.UnreadableIn(["rake aborted!", "Don't know how to build task 'gitlab:doctor:secrets'"]));
    }

    [Fact]
    public void Only_a_plain_description_reaches_a_script()
    {
        var script = RailsScripts.EnsureRunner("GitLab Setup runner on workshop");

        Assert.StartsWith("d = 'GitLab Setup runner on workshop'; ", script, StringComparison.Ordinal);
        Assert.Contains("runner_type: 'instance_type'", script, StringComparison.Ordinal);
        Assert.Contains("'GitLab Setup runner on workshop'", RailsScripts.RunnerOnline("GitLab Setup runner on workshop"), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => RailsScripts.EnsureRunner("x'; User.delete_all; '"));
        Assert.Throws<ArgumentException>(() => RailsScripts.RunnerOnline("x' || true || '"));
        Assert.Throws<ArgumentException>(() => RailsScripts.EnsureRunner(string.Empty));
        Assert.Throws<ArgumentException>(() => RailsScripts.EnsureRunner(new string('a', 62)));
    }

    [Fact]
    public void The_settings_script_carries_two_plain_values()
    {
        Assert.Contains(
            "s.update!(signup_enabled: false, usage_ping_enabled: true); ",
            RailsScripts.WriteSettings(new InstanceSettings(SignupEnabled: false, ServicePingEnabled: true)),
            StringComparison.Ordinal);
    }
}
