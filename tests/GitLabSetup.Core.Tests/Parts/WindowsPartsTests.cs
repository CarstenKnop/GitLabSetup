using System.Net;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.GitLab;
using GitLabSetup.Core.Local;
using GitLabSetup.Core.Runner;
using GitLabSetup.Core.Schedule;
using GitLabSetup.Core.Security;
using GitLabSetup.Core.Tests.Fakes;
using GitLabSetup.Core.Wizard;

namespace GitLabSetup.Core.Tests.Parts;

/// <summary>
/// The thin layers over the programs of Windows and Docker: what is asked of them, word
/// for word, and how their answers are read.
/// </summary>
public sealed class WindowsPartsTests : IDisposable
{
    private static readonly ScheduledTask Nightly = new(
        ScheduledTask.BackupTaskName, @"C:\GitLab\app\GitLabSetup.exe", ScheduledTask.BackupSwitch, 2, 0, @"WORKSHOP\builder");

    private static readonly InstallOptions Usual = new() { ImageTag = "19.6.1-ee.0", Hostname = "workshop" };

    private readonly FakeProcessRunner _commands = new();
    private readonly RecordingLog _log = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "GitLabSetup.Tests." + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    private static CommandResult Answer(int exitCode, params string[] lines) => new(exitCode, lines);

    // ----- the scheduled task ----------------------------------------------------

    [Fact]
    public void A_task_survives_being_written_and_read()
    {
        var xml = TaskXml.Build(Nightly);

        Assert.Equal(Nightly, TaskXml.Read(Nightly.Name, xml));
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", xml, StringComparison.Ordinal);
        Assert.Contains("<StartBoundary>2026-01-01T02:00:00</StartBoundary>", xml, StringComparison.Ordinal);
        Assert.Contains("<DaysInterval>1</DaysInterval>", xml, StringComparison.Ordinal);

        // It runs as the person, while they are signed in, without a stored password and without extra rights.
        Assert.Contains("<UserId>WORKSHOP\\builder</UserId>", xml, StringComparison.Ordinal);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml, StringComparison.Ordinal);
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", xml, StringComparison.OrdinalIgnoreCase);

        // A night the computer was off is caught up on.
        Assert.Contains("<StartWhenAvailable>true</StartWhenAvailable>", xml, StringComparison.Ordinal);
        Assert.Contains("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_with_characters_xml_cares_about_comes_back_unchanged()
    {
        var task = Nightly with { Command = @"C:\R&D <new>\GitLabSetup.exe", Hour = 23, Minute = 5 };
        var read = TaskXml.Read(task.Name, TaskXml.Build(task));

        Assert.Equal(task, read);
        Assert.Equal("23:05", read!.TimeText);
    }

    [Fact]
    public void What_windows_gives_back_is_read_leniently_and_what_is_no_task_is_not_read_at_all()
    {
        var exported = TaskXml.Build(Nightly)
            .Replace(@"<Command>C:\GitLab\app\GitLabSetup.exe</Command>", "<Command>\"C:\\GitLab\\app\\GitLabSetup.exe\"</Command>", StringComparison.Ordinal);

        Assert.Equal(@"C:\GitLab\app\GitLabSetup.exe", TaskXml.Read(Nightly.Name, "a warning printed first\n" + exported)!.Command);

        Assert.Null(TaskXml.Read(Nightly.Name, "ERROR: The system cannot find the file specified."));
        Assert.Null(TaskXml.Read(Nightly.Name, "<Task version=\"1.2\"><Actions>"));
        Assert.Null(TaskXml.Read(Nightly.Name, TaskXml.Build(Nightly).Replace("CalendarTrigger", "LogonTrigger", StringComparison.Ordinal)));
        Assert.Null(TaskXml.Read(Nightly.Name, string.Empty));
    }

    [Fact]
    public void Two_tasks_are_the_same_when_they_start_the_same_program_at_the_same_time()
    {
        Assert.True(Nightly.SameAs(Nightly with { Command = @"c:\gitlab\APP\gitlabsetup.exe", UserId = "OTHER\\name", Name = "x" }));
        Assert.False(Nightly.SameAs(Nightly with { Minute = 30 }));
        Assert.False(Nightly.SameAs(Nightly with { Hour = 3 }));
        Assert.False(Nightly.SameAs(Nightly with { Arguments = string.Empty }));
        Assert.False(Nightly.SameAs(Nightly with { Command = @"D:\Tools\GitLabSetup.exe" }));
        Assert.Equal("02:00", Nightly.TimeText);
    }

    [Fact]
    public async Task The_task_is_looked_up_through_powershell_and_read_from_its_answer()
    {
        _commands.Programs["powershell.exe"] = _ => Answer(0, TaskXml.Build(Nightly).Split("\r\n"));

        var tasks = new WindowsScheduledTasks(_commands, _scratch);
        var found = await tasks.FindAsync(ScheduledTask.BackupTaskName, Ct);

        Assert.Equal(Nightly, found);

        var asked = Assert.Single(_commands.Started);

        Assert.Equal(new[] { "-NoProfile", "-NonInteractive", "-Command" }, asked.Arguments.Take(3));
        Assert.EndsWith("Export-ScheduledTask -TaskName 'GitLab Setup nightly backup' -ErrorAction Stop", asked.Arguments[3], StringComparison.Ordinal);

        _commands.Programs["powershell.exe"] = _ => Answer(1, "Export-ScheduledTask : No MSFT_ScheduledTask objects found");

        Assert.Null(await tasks.FindAsync(ScheduledTask.BackupTaskName, Ct));
    }

    [Fact]
    public async Task The_task_is_handed_to_windows_as_a_file_that_does_not_stay()
    {
        string? file = null;
        string? content = null;

        _commands.Programs["schtasks.exe"] = spec =>
        {
            file = spec.Arguments[4];
            content = File.ReadAllText(file);

            return Answer(0, "SUCCESS: The scheduled task has successfully been created.");
        };

        var tasks = new WindowsScheduledTasks(_commands, _scratch);
        await tasks.CreateAsync(Nightly, Ct);

        Assert.Equal(new[] { "/Create", "/TN", "GitLab Setup nightly backup", "/XML", file!, "/F" }, Assert.Single(_commands.Started).Arguments);
        Assert.Equal(TaskXml.Build(Nightly), content);
        Assert.StartsWith(_scratch, file, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(file));

        _commands.Programs["schtasks.exe"] = _ => Answer(1, "ERROR: Access is denied.");

        var refused = await Assert.ThrowsAsync<ScheduleException>(() => tasks.CreateAsync(Nightly, Ct));

        Assert.Equal("Windows did not accept the scheduled task: ERROR: Access is denied.", refused.Message);
        Assert.Empty(Directory.GetFiles(_scratch));

        _commands.Programs["schtasks.exe"] = _ => Answer(0);
        _commands.Started.Clear();

        Assert.True(await tasks.DeleteAsync(Nightly.Name, Ct));
        Assert.Equal(new[] { "/Delete", "/TN", "GitLab Setup nightly backup", "/F" }, Assert.Single(_commands.Started).Arguments);
    }

    [Theory]
    [InlineData("")]
    [InlineData("x' ; Remove-Item C:\\ -Recurse ; '")]
    [InlineData("name\\with\\folders")]
    [InlineData("\"quoted\"")]
    public async Task A_task_name_that_could_be_read_as_a_command_never_reaches_one(string name)
    {
        var tasks = new WindowsScheduledTasks(_commands, _scratch);

        await Assert.ThrowsAsync<ArgumentException>(() => tasks.FindAsync(name, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => tasks.CreateAsync(Nightly with { Name = name }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => tasks.DeleteAsync(name, Ct));

        Assert.Empty(_commands.Started);
        Assert.False(Directory.Exists(_scratch));
    }

    // ----- the runner ------------------------------------------------------------

    [Theory]
    [InlineData("workshop", "GitLab Setup runner on workshop")]
    [InlineData("WORK-PC.lan", "GitLab Setup runner on WORK-PC.lan")]
    [InlineData("my pc's", "GitLab Setup runner on my-pc-s")]
    [InlineData("", "GitLab Setup runner on this-computer")]
    [InlineData("a-very-long-computer-name-that-goes-on-and-on", "GitLab Setup runner on a-very-long-computer-name-that")]
    public void The_runner_is_named_after_the_computer_in_plain_characters(string machine, string expected)
    {
        var description = RunnerConfig.Description(machine);

        Assert.Equal(expected, description);

        // Whatever the computer is called, the name is one a script accepts.
        Assert.Contains(description, RailsScripts.EnsureRunner(description), StringComparison.Ordinal);
    }

    [Fact]
    public void The_runner_configuration_for_the_usual_choices()
    {
        string[] expected =
        [
            "# Written by GitLab Setup.",
            "concurrent = 4",
            "check_interval = 0",
            "",
            "[[runners]]",
            "  name = \"GitLab Setup runner on workshop\"",
            "  url = \"http://workshop:8081\"",
            "  token = \"" + TestSecrets.RunnerToken + "\"",
            "  executor = \"docker\"",
            "  [runners.docker]",
            "    image = \"alpine:latest\"",
            "    privileged = false",
            "    volumes = [\"/cache\"]",
            "    extra_hosts = [\"workshop:host-gateway\"]",
            ""
        ];

        var toml = RunnerConfig.Render("GitLab Setup runner on workshop", TestSecrets.RunnerToken, Usual);

        Assert.Equal(string.Join("\r\n", expected), toml);
        Assert.Equal(TestSecrets.RunnerToken, RunnerConfig.TokenIn(toml));
        Assert.Equal("http://workshop:8081", RunnerConfig.UrlIn(toml));

        // Should the file ever be printed into the log, the token is not readable there.
        Assert.DoesNotContain(TestSecrets.RunnerToken, Redactor.Redact(toml), StringComparison.Ordinal);
    }

    [Fact]
    public void With_localhost_jobs_clone_through_dockers_name_for_the_computer()
    {
        var toml = RunnerConfig.Render("x", TestSecrets.RunnerToken, Usual with { Hostname = "localhost", WebPort = 8929 });

        Assert.Contains("  url = \"http://localhost:8929\"\r\n  clone_url = \"http://host.docker.internal:8929\"\r\n", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("extra_hosts", toml, StringComparison.Ordinal);
        Assert.Contains(
            "clone_url = \"http://host.docker.internal\"\r\n",
            RunnerConfig.Render("x", TestSecrets.RunnerToken, Usual with { Hostname = "LOCALHOST", WebPort = 80 }),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("to\"ken")]
    [InlineData("to\\ken")]
    [InlineData("to\nken")]
    public void A_token_that_would_break_out_of_its_line_is_refused(string token)
    {
        Assert.Throws<ArgumentException>(() => RunnerConfig.Render("x", token, Usual));
    }

    [Fact]
    public void A_file_without_a_runner_has_no_token_and_no_address()
    {
        Assert.Null(RunnerConfig.TokenIn("concurrent = 4\r\n"));
        Assert.Null(RunnerConfig.UrlIn("# url = \"http://commented.example.com\"\r\n"));
    }

    [Fact]
    public void The_runner_version_is_the_newest_patch_of_the_same_minor_version()
    {
        const string releases = """
            [{"tag_name":"v19.7.0"},{"tag_name":"v19.6.2"},{"tag_name":"v19.6.10"},{"tag_name":"v19.6.0"},
             {"tag_name":"v19.6.11-rc1"},{"tag_name":"19.6.99"},{"name":"no tag"},{"tag_name":"v18.6.50"}]
            """;

        Assert.Equal("19.6.10", RunnerDownloads.Newest(releases, 19, 6));
        Assert.Equal("19.7.0", RunnerDownloads.Newest(releases, 19, 7));
        Assert.Null(RunnerDownloads.Newest(releases, 19, 5));
        Assert.Null(RunnerDownloads.Newest("{\"message\":\"429 Too Many Requests\"}", 19, 6));
    }

    [Fact]
    public void The_fingerprint_is_the_one_listed_for_the_windows_program()
    {
        var linux = new string('a', 64);
        var windows = new string('B', 64);
        var zip = new string('c', 64);

        var list = linux + "  binaries/gitlab-runner-linux-amd64\n"
            + zip + "  binaries/gitlab-runner-windows-amd64.zip\n"
            + new string('d', 64) + "  binaries/gitlab-runner-windows-386.exe\n"
            + new string('e', 64) + "\tbinaries/gitlab-runner-helper/gitlab-runner-helper.windows-amd64.exe\n"
            + windows + "\tbinaries/gitlab-runner-windows-amd64.exe\r\n";

        Assert.Equal(new string('b', 64), RunnerDownloads.ChecksumIn(list));
        Assert.Equal(new string('b', 64), RunnerDownloads.ChecksumIn(windows + " *gitlab-runner-windows-amd64.exe"));
        Assert.Null(RunnerDownloads.ChecksumIn(linux + "  binaries/gitlab-runner-linux-amd64\n"));
        Assert.Null(RunnerDownloads.ChecksumIn("abc123  binaries/gitlab-runner-windows-amd64.exe"));
        Assert.Null(RunnerDownloads.ChecksumIn(windows + "  binaries/gitlab-runner-windows-amd64.exe.sig"));
        Assert.Null(RunnerDownloads.ChecksumIn("<html>Access Denied</html>"));
    }

    [Fact]
    public void The_runner_comes_from_gitlabs_own_download_location()
    {
        Assert.Equal(
            "https://s3.dualstack.us-east-1.amazonaws.com/gitlab-runner-downloads/v19.6.2/binaries/gitlab-runner-windows-amd64.exe",
            RunnerDownloads.Binary("19.6.2").AbsoluteUri);
        Assert.Equal(
            "https://s3.dualstack.us-east-1.amazonaws.com/gitlab-runner-downloads/v19.6.2/release.sha256",
            RunnerDownloads.Checksums("19.6.2").AbsoluteUri);

        Assert.Throws<ArgumentException>(() => RunnerDownloads.Binary("19.6.2/../../other"));
        Assert.Throws<ArgumentException>(() => RunnerDownloads.Checksums("latest"));
        Assert.Throws<ArgumentException>(() => RunnerDownloads.Binary("19.6.2?file=other"));
    }

    [Fact]
    public async Task The_runner_version_falls_back_to_the_first_of_its_line_when_the_list_is_out_of_reach()
    {
        var handler = new StubHttpHandler()
            .Enqueue(HttpStatusCode.OK, "[{\"tag_name\":\"v19.6.3\"}]")
            .Enqueue(HttpStatusCode.OK, "[{\"tag_name\":\"v18.0.0\"}]")
            .EnqueueFailure(new HttpRequestException("No such host is known."));
        using var http = new HttpClient(handler);
        var downloads = new RunnerDownloads(http, _log);
        var gitlab = new GitLabVersion(19, 6, 1);

        Assert.Equal("19.6.3", await downloads.VersionForAsync(gitlab, Ct));
        Assert.Equal("19.6.0", await downloads.VersionForAsync(gitlab, Ct));
        Assert.Equal("19.6.0", await downloads.VersionForAsync(gitlab, Ct));

        Assert.All(handler.Requests, request => Assert.Equal("gitlab.com", request.Uri.Host));
        Assert.Equal(
            "The list of runner releases could not be fetched (No such host is known.); using 19.6.0.",
            Assert.Single(_log.Messages(LogLevel.Warning)));
    }

    [Fact]
    public async Task A_fingerprint_that_cannot_be_had_stops_the_download_before_it_starts()
    {
        var handler = new StubHttpHandler()
            .Enqueue(HttpStatusCode.OK, new string('a', 64) + "  binaries/gitlab-runner-windows-amd64.exe\n", "text/plain")
            .Enqueue(HttpStatusCode.OK, new string('a', 64) + "  binaries/gitlab-runner-linux-amd64\n", "text/plain")
            .Enqueue(HttpStatusCode.Forbidden, "<Error>AccessDenied</Error>", "application/xml");
        using var http = new HttpClient(handler);
        var downloads = new RunnerDownloads(http, _log);

        Assert.Equal(new string('a', 64), await downloads.ChecksumAsync("19.6.2", Ct));

        var unlisted = await Assert.ThrowsAsync<RunnerDownloadException>(() => downloads.ChecksumAsync("19.6.2", Ct));
        var refused = await Assert.ThrowsAsync<RunnerDownloadException>(() => downloads.ChecksumAsync("19.6.2", Ct));

        Assert.Equal("The published list of fingerprints for runner 19.6.2 does not mention gitlab-runner-windows-amd64.exe.", unlisted.Message);
        Assert.StartsWith("The list of fingerprints for runner 19.6.2 could not be fetched: ", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("        STATE              : 4  RUNNING ", ServiceState.Running)]
    [InlineData("        STATE              : 1  STOPPED ", ServiceState.Stopped)]
    [InlineData("        STATE              : 2  START_PENDING ", ServiceState.Changing)]
    [InlineData("        STATE              : 3  STOP_PENDING ", ServiceState.Changing)]
    [InlineData("        STATUS             : 4  RUNNING ", ServiceState.Running)]
    [InlineData("        ZUSTAND            : 1  STOPPED ", ServiceState.Stopped)]
    [InlineData("something else entirely", ServiceState.Changing)]
    public async Task The_state_of_the_service_is_read_from_the_word_windows_does_not_translate(string line, ServiceState expected)
    {
        _commands.Programs["sc.exe"] = _ => Answer(0,
            "SERVICE_NAME: gitlab-runner",
            "        TYPE               : 10  WIN32_OWN_PROCESS",
            line,
            "                                (STOPPABLE, NOT_PAUSABLE, ACCEPTS_SHUTDOWN)",
            "        WIN32_EXIT_CODE    : 0  (0x0)");

        Assert.Equal(expected, await WindowsRunnerService.StateAsync(_commands, Ct));
        Assert.Equal(new[] { "query", "gitlab-runner" }, Assert.Single(_commands.Started).Arguments);
    }

    [Fact]
    public async Task A_service_windows_does_not_know_is_not_installed()
    {
        _commands.Programs["sc.exe"] = _ => Answer(1060, "[SC] EnumQueryServicesStatus:OpenService FAILED 1060:");

        Assert.Equal(ServiceState.NotInstalled, await WindowsRunnerService.StateAsync(_commands, Ct));
    }

    [Fact]
    public async Task The_service_is_set_up_by_a_second_copy_of_the_application_with_administrator_rights()
    {
        var locations = new Locations(TestWorld.Home, TestWorld.State, new AppIdentity("1.0.0", "build-7", TestWorld.AppFolder, TestWorld.Executable));
        var elevated = new RecordingElevatedRunner();
        var service = new WindowsRunnerService(_commands, elevated, locations);

        Assert.True(await service.InstallAndStartAsync(Ct));

        // The copy on the local disk is started, with nothing but the switch and the folder.
        var (program, arguments) = Assert.Single(elevated.Started);

        Assert.Equal(@"C:\GitLab\app\GitLabSetup.exe", program);
        Assert.Equal(new[] { "--runner-service", @"C:\GitLab\runner" }, arguments);

        elevated.ExitCode = 3;

        Assert.False(await service.InstallAndStartAsync(Ct));

        // Which runner is installed is asked of the runner itself.
        Assert.Null(await service.InstalledVersionAsync(Ct));

        _commands.Programs[locations.RunnerExecutable] = _ => Answer(0, "Version:      19.6.2", "Git revision: 0a1b2c3d", "OS/Arch:      windows/amd64");

        Assert.Equal("19.6.2", await service.InstalledVersionAsync(Ct));
        Assert.Equal(new[] { "--version" }, _commands.Started[^1].Arguments);

        _commands.Programs[locations.RunnerExecutable] = _ => Answer(0, "something unexpected");

        Assert.Null(await service.InstalledVersionAsync(Ct));
    }

    [Fact]
    public async Task The_elevated_copy_installs_the_service_once_and_starts_or_restarts_it()
    {
        Directory.CreateDirectory(_scratch);

        var program = Path.Combine(_scratch, "gitlab-runner.exe");
        var config = Path.Combine(_scratch, "config.toml");
        var state = Answer(1060, "[SC] OpenService FAILED 1060:");

        _commands.Programs["sc.exe"] = _ => state;
        _commands.Programs[program] = _ => Answer(0);

        // Nothing to set up: neither the program nor its configuration is there.
        Assert.Equal(2, await WindowsRunnerService.SetUpAsync(_commands, _scratch, _log, Ct));
        Assert.Empty(_commands.Started);

        File.WriteAllText(program, "a stand-in, never started");
        File.WriteAllText(config, "concurrent = 4");

        Assert.Equal(0, await WindowsRunnerService.SetUpAsync(_commands, _scratch, _log, Ct));
        Assert.Equal(
            new[]
            {
                "query gitlab-runner",
                "install --working-directory " + _scratch + " --config " + config,
                "start"
            },
            _commands.Started.Select(spec => string.Join(' ', spec.Arguments)));

        state = Answer(0, "        STATE              : 4  RUNNING ");
        _commands.Started.Clear();

        Assert.Equal(0, await WindowsRunnerService.SetUpAsync(_commands, _scratch, _log, Ct));
        Assert.Equal(new[] { "query gitlab-runner", "restart" }, _commands.Started.Select(spec => string.Join(' ', spec.Arguments)));

        state = Answer(0, "        STATE              : 1  STOPPED ");
        _commands.Programs[program] = _ => Answer(1, "FATAL: Failed to start gitlab-runner: The service did not respond");
        _commands.Started.Clear();

        Assert.Equal(4, await WindowsRunnerService.SetUpAsync(_commands, _scratch, _log, Ct));
        Assert.Equal(new[] { "query gitlab-runner", "start" }, _commands.Started.Select(spec => string.Join(' ', spec.Arguments)));
        Assert.Contains(_log.Messages(LogLevel.Error), line => line.StartsWith("The service could not be started: FATAL:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--runner-service", "--runner-service")]
    [InlineData(@"C:\GitLab\runner", @"C:\GitLab\runner")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\My Files\runner", "\"C:\\My Files\\runner\"")]
    [InlineData(@"C:\My Files\", "\"C:\\My Files\\\\\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("a\\\"b", "\"a\\\\\\\"b\"")]
    [InlineData("tab\there", "\"tab\there\"")]
    public void An_argument_for_the_elevated_copy_is_quoted_the_way_windows_reads_it_back(string argument, string expected)
    {
        Assert.Equal(expected, ElevatedRunner.Quote(argument));
    }

    // ----- this computer ---------------------------------------------------------

    private static MachineReport Machine(int build = 26100, int cores = 24, double memoryGb = 32, double? diskGb = 230, bool windows = true, bool is64 = true) =>
        new("workshop", "Microsoft Windows 10.0." + build, windows, is64, build, cores,
            (long)(memoryGb * 1024 * 1024 * 1024), diskGb is { } disk ? (long)(disk * 1024 * 1024 * 1024) : null, @"C:\");

    [Fact]
    public void A_computer_with_room_to_spare_gets_four_good_findings()
    {
        Assert.Equal(
            new[]
            {
                new Finding(FindingLevel.Good, "Windows build 26100, 64-bit."),
                new Finding(FindingLevel.Good, "24 processor cores."),
                new Finding(FindingLevel.Good, "32 GB of memory."),
                new Finding(FindingLevel.Good, @"230 GB free on C:\.")
            },
            MachineCheck.Evaluate(Machine()));
    }

    [Fact]
    public void Each_thing_gitlab_cannot_do_without_is_a_blocker_with_the_number_it_needs()
    {
        static Finding Only(MachineReport machine) => Assert.Single(MachineCheck.Evaluate(machine), finding => finding.Level != FindingLevel.Good);

        Assert.Equal(
            new Finding(FindingLevel.Blocker, "Windows build 19044 is too old for Docker Desktop. Update Windows to version 22H2 or newer."),
            Only(Machine(build: 19044)));
        Assert.Equal(FindingLevel.Good, MachineCheck.Evaluate(Machine(build: 19045))[0].Level);
        Assert.Equal(
            new Finding(FindingLevel.Blocker, "2 processor cores. GitLab needs at least 4."),
            Only(Machine(cores: 2)));
        Assert.Equal(
            new Finding(FindingLevel.Blocker, "4 GB of memory. GitLab's own baseline is 16 GB; beside Windows, 8 GB is the least that works."),
            Only(Machine(memoryGb: 4)));
        Assert.Equal(
            new Finding(FindingLevel.Blocker, @"10 GB free on C:\. GitLab needs about 25 GB to start with."),
            Only(Machine(diskGb: 10)));
        Assert.Equal(
            new Finding(FindingLevel.Blocker, "This application needs a 64-bit Windows 10 or 11. This computer reports: Microsoft Windows 10.0.26100."),
            Only(Machine(is64: false)));
        Assert.Equal(FindingLevel.Blocker, Only(Machine(windows: false)).Level);
    }

    [Fact]
    public void What_is_enough_but_tight_is_a_warning()
    {
        // A computer sold with 8 GB reports a little less than that.
        Assert.Equal(
            new[] { new Finding(FindingLevel.Warning, "8 GB of memory. That is enough to run GitLab, but it will feel slow beside other work. 16 GB or more is comfortable.") },
            MachineCheck.Evaluate(Machine(memoryGb: 7.8)).Where(finding => finding.Level != FindingLevel.Good));
        Assert.Equal(FindingLevel.Good, MachineCheck.Evaluate(Machine(memoryGb: 15.8))[2].Level);
        Assert.Equal(
            new Finding(FindingLevel.Warning, "4 processor cores. That is enough for a few people; GitLab's own baseline is 8."),
            MachineCheck.Evaluate(Machine(cores: 4))[1]);
        Assert.Equal(FindingLevel.Good, MachineCheck.Evaluate(Machine(cores: 8))[1].Level);
        Assert.Equal(
            new Finding(FindingLevel.Warning, @"40 GB free on C:\. Enough to start; keep an eye on it as projects grow."),
            MachineCheck.Evaluate(Machine(diskGb: 40))[3]);
        Assert.Equal(
            new Finding(FindingLevel.Warning, @"The free room on C:\ could not be read. GitLab needs about 25 GB to start with."),
            MachineCheck.Evaluate(Machine(diskGb: null))[3]);
    }

    // ----- docker ----------------------------------------------------------------

    [Fact]
    public async Task Docker_that_is_not_on_the_computer_is_not_an_error()
    {
        var docker = new DockerCli(_commands);

        Assert.False(await docker.IsInstalledAsync(Ct));
        Assert.Null(await docker.EngineAsync(Ct));

        _commands.Programs["docker"] = _ => Answer(0, "Docker version 29.1.3, build f52814d");

        Assert.True(await docker.IsInstalledAsync(Ct));
        Assert.Equal(new[] { "--version" }, _commands.Started[^1].Arguments);
    }

    [Fact]
    public async Task The_engine_is_read_from_one_line_and_an_engine_that_is_down_is_no_engine()
    {
        var docker = new DockerCli(_commands);

        _commands.Programs["docker"] = _ => Answer(0, "WARNING: daemon is not using the default seccomp profile", "29.1.3|linux|24|33568112640");

        var engine = await docker.EngineAsync(Ct);

        Assert.Equal(new EngineInfo("29.1.3", "linux", 24, 33568112640), engine);
        Assert.True(engine!.RunsLinuxContainers);
        Assert.False((engine with { OsType = "windows" }).RunsLinuxContainers);
        Assert.Equal(new[] { "info", "--format", "{{.ServerVersion}}|{{.OSType}}|{{.NCPU}}|{{.MemTotal}}" }, _commands.Started[^1].Arguments);

        // Installed but not started: the client fails, or prints the template with nothing in it.
        _commands.Programs["docker"] = _ => Answer(1, "error during connect: open //./pipe/dockerDesktopLinuxEngine: The system cannot find the file specified.");
        Assert.Null(await docker.EngineAsync(Ct));

        _commands.Programs["docker"] = _ => Answer(0, "|||");
        Assert.Null(await docker.EngineAsync(Ct));

        _commands.Programs["docker"] = _ => throw new TimeoutException("Is the Docker engine running did not finish within 45 seconds.");
        Assert.Null(await docker.EngineAsync(Ct));
    }

    [Fact]
    public async Task A_container_is_read_from_one_line_and_one_that_does_not_exist_is_none()
    {
        var docker = new DockerCli(_commands);

        _commands.Programs["docker"] = _ => Answer(0, "gitlab/gitlab-ee:19.6.1-ee.0|running|healthy");

        var container = await docker.ContainerAsync("gitlab", Ct);

        Assert.Equal(new ContainerInfo("gitlab/gitlab-ee:19.6.1-ee.0", "running", "healthy"), container);
        Assert.True(container!.IsHealthy);
        Assert.Equal("gitlab", _commands.Started[^1].Arguments[^1]);
        Assert.Equal(new[] { "inspect", "--type", "container" }, _commands.Started[^1].Arguments.Take(3));

        Assert.False(new ContainerInfo("x", "running", "starting").IsHealthy);
        Assert.False(new ContainerInfo("x", "exited", "healthy").IsHealthy);
        Assert.False(new ContainerInfo("x", "restarting", "none").IsRunning);

        _commands.Programs["docker"] = _ => Answer(1, "Error response from daemon: No such container: gitlab");

        Assert.Null(await docker.ContainerAsync("gitlab", Ct));
    }

    [Fact]
    public async Task What_is_asked_of_docker_is_a_list_of_words_never_one_line_for_a_shell()
    {
        var docker = new DockerCli(_commands);

        _commands.Programs["docker"] = _ => Answer(0, "gitlab_config", "", "  gitlab_data ");

        Assert.Equal(new[] { "gitlab_config", "gitlab_data" }, await docker.VolumesAsync(Ct));

        string Last() => string.Join(' ', _commands.Started[^1].Arguments);

        await docker.ComposeUpAsync(@"C:\GitLab\compose\docker-compose.yml", "gitlab", null, Ct);
        Assert.Equal(@"compose -p gitlab -f C:\GitLab\compose\docker-compose.yml up -d", Last());

        await docker.ComposeDownAsync(@"C:\GitLab\compose\docker-compose.yml", "gitlab", removeVolumes: false, Ct);
        Assert.Equal(@"compose -p gitlab -f C:\GitLab\compose\docker-compose.yml down", Last());

        await docker.ComposeDownAsync(@"C:\GitLab\restore-test\docker-compose.yml", "gitlab-restore-test", removeVolumes: true, Ct);
        Assert.Equal(@"compose -p gitlab-restore-test -f C:\GitLab\restore-test\docker-compose.yml down -v", Last());

        await docker.PullAsync("gitlab/gitlab-ee:19.6.1-ee.0", null, Ct);
        Assert.Equal("pull gitlab/gitlab-ee:19.6.1-ee.0", Last());
        Assert.Equal(TimeSpan.FromHours(2), _commands.Started[^1].Timeout);

        await docker.CopyOutAsync("gitlab", "/var/opt/gitlab/backups/x.tar", @"C:\GitLab\staging\x.tar", Ct);
        Assert.Equal(@"cp gitlab:/var/opt/gitlab/backups/x.tar C:\GitLab\staging\x.tar", Last());

        await docker.CopyInAsync(@"C:\GitLab\staging\x.tar", "gitlab", "/var/opt/gitlab/backups/x.tar", Ct);
        Assert.Equal(@"cp C:\GitLab\staging\x.tar gitlab:/var/opt/gitlab/backups/x.tar", Last());

        await docker.RemoveContainerAsync("gitlab-restore-test", Ct);
        Assert.Equal("rm -f gitlab-restore-test", Last());

        await docker.RemoveVolumeAsync("gitlab_restore_test_data", Ct);
        Assert.Equal("volume rm gitlab_restore_test_data", Last());

        await docker.LogsAsync("gitlab", 40, Ct);
        Assert.Equal("logs --tail 40 gitlab", Last());

        await docker.RestartAsync("gitlab", Ct);
        Assert.Equal("restart gitlab", Last());

        Assert.All(_commands.Started, spec => Assert.Equal("docker", spec.FileName));

        // A path with a space stays one word.
        await docker.ComposeUpAsync(@"C:\My Files\docker-compose.yml", "gitlab", null, Ct);
        Assert.Equal(@"C:\My Files\docker-compose.yml", _commands.Started[^1].Arguments[4]);
    }

    [Fact]
    public async Task A_command_inside_the_container_carries_its_environment_and_its_wish_for_silence()
    {
        var docker = new DockerCli(_commands);
        _commands.Programs["docker"] = _ => Answer(0);

        await docker.ExecAsync(
            "gitlab",
            ["gitlab-backup", "restore", "BACKUP=1_2026_01_15_19.6.1-ee"],
            new ExecOptions
            {
                Purpose = "Restore",
                Timeout = TimeSpan.FromHours(6),
                LogOutput = false,
                Environment = [new("GITLAB_ASSUME_YES", "1")]
            },
            Ct);

        var spec = _commands.Started[^1];

        Assert.Equal(new[] { "exec", "-e", "GITLAB_ASSUME_YES=1", "gitlab", "gitlab-backup", "restore", "BACKUP=1_2026_01_15_19.6.1-ee" }, spec.Arguments);
        Assert.False(spec.LogOutput);
        Assert.Equal(TimeSpan.FromHours(6), spec.Timeout);
        Assert.Equal("Restore", spec.Purpose);
    }

    [Fact]
    public async Task The_saved_configuration_reaches_the_volume_through_the_input_not_through_a_mounted_folder()
    {
        var docker = new DockerCli(_commands);
        _commands.Programs["docker"] = _ => Answer(0);

        await docker.ExtractIntoVolumeAsync("gitlab/gitlab-ee:19.6.1-ee.0", "gitlab_config", "/etc/gitlab", @"C:\GitLab\staging\x\gitlab-config.tar", Ct);

        var spec = _commands.Started[^1];

        Assert.Equal(
            new[] { "run", "--rm", "-i", "-v", "gitlab_config:/etc/gitlab", "--entrypoint", "tar", "gitlab/gitlab-ee:19.6.1-ee.0", "-xf", "-", "-C", "/" },
            spec.Arguments);
        Assert.Equal(@"C:\GitLab\staging\x\gitlab-config.tar", spec.InputFile);
        Assert.DoesNotContain(spec.Arguments, argument => argument.Contains("staging", StringComparison.Ordinal));
    }

    // ----- what the application remembers ----------------------------------------

    [Fact]
    public void The_settings_file_holds_the_choices_and_a_damaged_one_means_defaults()
    {
        var path = Path.Combine(_scratch, "state", "settings.json");
        var store = new JsonSettingsStore(path, _log);

        Assert.Null(store.Load().Options);
        Assert.Equal(2, store.Load().BackupHour);
        Assert.Equal(14, store.Load().KeepDays);
        Assert.True(store.Load().DisableSignup);
        Assert.False(store.Load().ServicePing);

        store.Remember(settings =>
        {
            settings.BackupShare = TestWorld.Share;
            settings.Options = Usual;
            settings.KeepDays = 30;
        });

        var read = new JsonSettingsStore(path, _log).Load();

        Assert.Equal(TestWorld.Share, read.BackupShare);
        Assert.Equal(Usual, read.Options);
        Assert.Equal(30, read.KeepDays);
        Assert.NotNull(read.ToBackupRequest("workshop"));
        Assert.Null(new WizardSettings().ToBackupRequest("workshop"));
        Assert.Null(new WizardSettings { Options = Usual, BackupShare = "  " }.ToBackupRequest("workshop"));

        // There is no field in it that could hold a password or a token.
        var text = File.ReadAllText(path);

        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);

        File.WriteAllText(path, "{ damaged");

        Assert.Null(store.Load().Options);
        Assert.StartsWith("The saved settings could not be read and were ignored:", Assert.Single(_log.Messages(LogLevel.Warning)), StringComparison.Ordinal);
    }

    private sealed class RecordingElevatedRunner : IElevatedRunner
    {
        public List<(string Program, IReadOnlyList<string> Arguments)> Started { get; } = [];

        public int ExitCode { get; set; }

        public Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Started.Add((fileName, arguments));

            return Task.FromResult(ExitCode);
        }
    }
}
