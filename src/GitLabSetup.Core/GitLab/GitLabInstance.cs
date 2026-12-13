using System.Globalization;
using System.Text.RegularExpressions;
using GitLabSetup.Core.Abstractions;
using GitLabSetup.Core.Docker;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.GitLab;

/// <summary>A command inside the GitLab container did not do what it was asked to.</summary>
public sealed class GitLabCommandException(string message, string detail) : Exception(message)
{
    /// <summary>The end of the command's output, for the log.</summary>
    public string Detail { get; } = detail;
}

public enum RootPassword
{
    /// <summary>The first password GitLab made up is still the one that works.</summary>
    Initial,

    /// <summary>The person has signed in and set a password of their own.</summary>
    Changed
}

public sealed record InstanceSettings(bool SignupEnabled, bool ServicePingEnabled);

public sealed record InstanceCounts(int Projects, int Users, int Variables);

public sealed record RunnerRegistration(string Token, bool Created);

/// <summary>
/// GitLab's web server could not load, more than once: what it said the first time, and
/// the end of the log.
/// </summary>
public sealed record WebServerFailure(int Times, string Reason, string Tail)
{
    private const string Marker = "Unable to load application: ";

    /// <summary>The fewest failed loads that are not a passing moment of a start.</summary>
    public const int Enough = 3;

    public static WebServerFailure? Find(IReadOnlyList<string> lines)
    {
        var times = 0;
        string? reason = null;

        foreach (var line in lines)
        {
            var at = line.IndexOf(Marker, StringComparison.Ordinal);

            if (at >= 0)
            {
                times++;
                reason ??= Clean(line[(at + Marker.Length)..]);
            }
        }

        return times >= Enough
            ? new WebServerFailure(times, reason!, string.Join(Environment.NewLine, lines.TakeLast(20)))
            : null;
    }

    /// <summary>The message as GitLab wrote it into its JSON log: unescaped, without the rest of the line, not too long.</summary>
    private static string Clean(string text)
    {
        var end = text.IndexOf("\"}", StringComparison.Ordinal);
        var message = (end >= 0 ? text[..end] : text)
            .Replace("\\u003c", "<", StringComparison.Ordinal)
            .Replace("\\u003e", ">", StringComparison.Ordinal)
            .Replace("\\u0026", "&", StringComparison.Ordinal)
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Trim();

        return message.Length > 240 ? message[..240] + " …" : message;
    }
}

/// <summary>What is worth reading in the output of GitLab's restore program.</summary>
/// <param name="Progress">The lines that say what was restored, in order.</param>
/// <param name="ExpectedErrors">
/// Lines like "ERROR: must be owner of extension pg_trgm". The restore runs as a database
/// user that may not alter extensions, tries anyway and is refused. GitLab's documentation
/// lists them and says the backup is restored successfully in spite of them.
/// </param>
/// <param name="OtherErrors">Lines that say ERROR and are not of that kind.</param>
public sealed partial record RestoreDigest(IReadOnlyList<string> Progress, int ExpectedErrors, IReadOnlyList<string> OtherErrors)
{
    public static RestoreDigest Of(IEnumerable<string> lines)
    {
        var progress = new List<string>();
        var other = new List<string>();
        var expected = 0;

        foreach (var raw in lines)
        {
            var line = raw.Trim();

            if (Expected().IsMatch(line))
            {
                expected++;
            }
            else if (line.StartsWith("ERROR", StringComparison.Ordinal))
            {
                other.Add(line);
            }
            else if (Step().IsMatch(line) || line.StartsWith('{'))
            {
                progress.Add(line);
            }
        }

        return new RestoreDigest(progress, expected, other);
    }

    [GeneratedRegex(@"^(ERROR:\s+must be owner of extension \S+|WARNING:\s+no privileges (could be revoked|were granted) for ""public"")$")]
    private static partial Regex Expected();

    /// <summary>"2026-12-11 00:13:55 UTC -- Restoring repositories ... done"</summary>
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \S+ -- ")]
    private static partial Regex Step();
}

/// <summary>
/// One GitLab container, and the things the steps ask of it. Every method is one or two
/// commands run inside the container; nothing here keeps state.
/// <para>
/// GitLab is asked through its own tools - <c>gitlab-rails</c>, <c>gitlab-backup</c>,
/// <c>gitlab-ctl</c> - so the application needs no access token and no password.
/// </para>
/// </summary>
public sealed partial class GitLabInstance(IDocker docker, string container)
{
    public const string BackupFolder = "/var/opt/gitlab/backups";
    public const string BackupSuffix = "_gitlab_backup.tar";
    public const string ConfigArchive = "/tmp/gitlab-setup-config.tar";
    public const string RestoredMarker = "/var/opt/gitlab/.gitlab-setup-restored";

    private const string InitialPasswordFile = "/etc/gitlab/initial_root_password";

    private const string ReadyCheck =
        "test -f /opt/gitlab/etc/gitlab-healthcheck-rc && /opt/gitlab/bin/gitlab-healthcheck --fail --max-time 10 > /dev/null 2>&1";

    public string Container => container;

    /// <summary>How long GitLab may start before its log is read for a web server that cannot load.</summary>
    internal static readonly TimeSpan LogLookAfter = TimeSpan.FromMinutes(5);

    private async Task<WebServerFailure?> WebServerFailureAsync(CancellationToken cancellationToken)
    {
        try
        {
            var logs = await docker.LogsAsync(container, 3000, cancellationToken).ConfigureAwait(false);

            return logs.Ok ? WebServerFailure.Find(logs.Lines) : null;
        }
        catch (CommandTimeoutException)
        {
            return null;
        }
    }

    public Task<ContainerInfo?> StateAsync(CancellationToken cancellationToken) =>
        docker.ContainerAsync(container, cancellationToken);

    /// <summary>
    /// Waits until GitLab says it is healthy. The first start takes several minutes: it
    /// builds its database and configures every part of itself.
    /// </summary>
    public async Task WaitUntilHealthyAsync(ITimeline timeline, Action<TimeSpan> onTick, TimeSpan limit, CancellationToken cancellationToken)
    {
        var started = timeline.UtcNow;
        var notRunning = 0;
        var logLooked = TimeSpan.Zero;

        while (true)
        {
            ContainerInfo? state;
            var asked = true;

            try
            {
                state = await docker.ContainerAsync(container, cancellationToken).ConfigureAwait(false);

                // Docker's word alone is not enough: in a new container the image's own check
                // has nothing to ask yet and reports "healthy" while GitLab is still being
                // configured.
                if (state is { IsHealthy: true } && await AnswersAsync(cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (CommandTimeoutException)
            {
                // A GitLab that is starting can keep the computer so busy that Docker does
                // not answer for a while. That is a reason to go on waiting, not to give up.
                state = null;
                asked = false;
            }

            // A container that keeps falling over is not going to become healthy by waiting.
            notRunning = !asked || state is { IsRunning: true } ? 0 : notRunning + 1;

            if (notRunning >= 6)
            {
                var logs = await docker.LogsAsync(container, 30, cancellationToken).ConfigureAwait(false);

                throw new GitLabCommandException(
                    "The GitLab container does not stay running. The last lines of its log are in the diagnostic log below.",
                    logs.Tail(30));
            }

            var waited = timeline.UtcNow - started;

            // A web server that cannot load is restarted by GitLab again and again, and the
            // container stays "running". Its log tells, waiting does not.
            if (asked && state is { IsRunning: true } && waited >= LogLookAfter && waited - logLooked >= TimeSpan.FromMinutes(1))
            {
                logLooked = waited;

                if (await WebServerFailureAsync(cancellationToken).ConfigureAwait(false) is { } failure)
                {
                    throw new GitLabCommandException(
                        "GitLab's web server cannot load and is started again and again (" + failure.Times.ToString(CultureInfo.InvariantCulture)
                        + " times in the recent log), so waiting will not help. GitLab says: " + failure.Reason
                        + " The last lines of its log are in the diagnostic log below.",
                        failure.Tail);
                }
            }

            if (waited > limit)
            {
                throw new TimeoutException(
                    "GitLab did not become ready within " + ((int)limit.TotalMinutes).ToString(CultureInfo.InvariantCulture)
                    + " minutes. It may simply need longer on this computer: press Check again in a few minutes.");
            }

            onTick(waited);
            await timeline.DelayAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// True when GitLab's website answers inside the container. The image's health check
    /// is run by hand, and only once the file it reads its address from exists - GitLab
    /// writes that file at the end of its configuration.
    /// </summary>
    public async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        var result = await docker.ExecAsync(container, ["sh", "-c", ReadyCheck],
            new ExecOptions { Purpose = "Does GitLab answer", Timeout = TimeSpan.FromSeconds(45), LogOutput = false },
            cancellationToken).ConfigureAwait(false);

        return result.Ok;
    }

    /// <summary>The first password GitLab made up for "root", or null once GitLab has removed the file.</summary>
    public async Task<string?> InitialPasswordAsync(CancellationToken cancellationToken)
    {
        var result = await docker.ExecAsync(container, ["cat", InitialPasswordFile],
            new ExecOptions { Purpose = "Read the first password", Timeout = TimeSpan.FromSeconds(45), LogOutput = false },
            cancellationToken).ConfigureAwait(false);

        if (!result.Ok)
        {
            return null;
        }

        foreach (var line in result.Lines)
        {
            var match = PasswordLine().Match(line);

            if (match.Success)
            {
                return match.Groups[1].Value.Trim();
            }
        }

        return null;
    }

    public async Task<RootPassword> RootPasswordAsync(CancellationToken cancellationToken)
    {
        // The file belongs to root, and GitLab's own code runs as another user that may
        // not read it. So it is read here, and handed to GitLab through the command's
        // input - never on a command line.
        var first = await InitialPasswordAsync(cancellationToken).ConfigureAwait(false);

        if (first is null)
        {
            return RootPassword.Changed;
        }

        var values = await RailsAsync("Has the first password been changed", RailsScripts.RootPassword, true, cancellationToken, first).ConfigureAwait(false);

        return Value(values, "root") == "initial" ? RootPassword.Initial : RootPassword.Changed;
    }

    public async Task<InstanceSettings> SettingsAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Read the instance settings", RailsScripts.ReadSettings, true, cancellationToken).ConfigureAwait(false);

        return new InstanceSettings(Value(values, "signup") == "true", Value(values, "ping") == "true");
    }

    public async Task ApplySettingsAsync(InstanceSettings wanted, CancellationToken cancellationToken) =>
        await RailsAsync("Change the instance settings", RailsScripts.WriteSettings(wanted), true, cancellationToken).ConfigureAwait(false);

    /// <summary>How much is in this GitLab; written into each backup so a restore can be compared with it.</summary>
    public async Task<InstanceCounts> CountsAsync(CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Count projects and users", RailsScripts.Counts, true, cancellationToken).ConfigureAwait(false);

        return new InstanceCounts(Number(values, "projects"), Number(values, "users"), Number(values, "variables"));
    }

    /// <summary>
    /// Finds the runner with this description, or creates it, and returns its token. The
    /// output of this command is kept out of the log.
    /// </summary>
    public async Task<RunnerRegistration> EnsureRunnerAsync(string description, CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Register the CI runner", RailsScripts.EnsureRunner(description), false, cancellationToken).ConfigureAwait(false);
        var token = Value(values, "token");

        if (string.IsNullOrEmpty(token))
        {
            throw new GitLabCommandException("GitLab did not hand out a token for the CI runner.", "No token in the reply.");
        }

        return new RunnerRegistration(token, Value(values, "created") == "true");
    }

    /// <summary>
    /// True when GitLab counts the runner as online: it has heard from it at least once
    /// and within the last two hours. A tighter limit would be wrong: GitLab's front end
    /// answers an idle runner by itself, so the time of the last contact moves only when
    /// there is work, or about once an hour.
    /// </summary>
    public async Task<bool> RunnerOnlineAsync(string description, CancellationToken cancellationToken)
    {
        var values = await RailsAsync("Is the CI runner in touch", RailsScripts.RunnerOnline(description), true, cancellationToken).ConfigureAwait(false);

        return Value(values, "online") == "true";
    }

    /// <summary>Has GitLab write a backup archive named <c>{id}_gitlab_backup.tar</c> into its backup folder.</summary>
    public async Task CreateBackupAsync(string backupId, Action<string>? onLine, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        var result = await docker.ExecAsync(container, ["gitlab-backup", "create", "BACKUP=" + backupId],
            new ExecOptions { Purpose = "Create the backup", Timeout = TimeSpan.FromHours(8), OnLine = onLine },
            cancellationToken).ConfigureAwait(false);

        Require(result, "GitLab could not create the backup.");
    }

    /// <summary>
    /// Packs /etc/gitlab - the secrets file, gitlab.rb and the SSH host keys - into one
    /// archive and copies it out. The copy inside the container is removed again at once.
    /// </summary>
    public async Task SaveConfigurationAsync(string localPath, CancellationToken cancellationToken)
    {
        var pack = await docker.ExecAsync(container,
            ["sh", "-c", "umask 077 && tar --exclude=etc/gitlab/config_backup -cf " + ConfigArchive + " -C / etc/gitlab"],
            new ExecOptions { Purpose = "Pack the configuration and secrets" }, cancellationToken).ConfigureAwait(false);

        try
        {
            Require(pack, "The configuration of GitLab could not be packed.");
            Require(await docker.CopyOutAsync(container, ConfigArchive, localPath, cancellationToken).ConfigureAwait(false),
                "The configuration of GitLab could not be copied out of the container.");
        }
        finally
        {
            await docker.ExecAsync(container, ["rm", "-f", ConfigArchive],
                new ExecOptions { Purpose = "Remove the packed configuration" }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async Task CopyBackupOutAsync(string backupId, string localPath, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        Require(await docker.CopyOutAsync(container, BackupFolder + "/" + backupId + BackupSuffix, localPath, cancellationToken).ConfigureAwait(false),
            "The backup could not be copied out of the container.");
    }

    /// <summary>Removes every backup archive in the container except the one named.</summary>
    public Task<CommandResult> KeepOnlyBackupAsync(string backupId, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        return docker.ExecAsync(container,
            ["find", BackupFolder, "-maxdepth", "1", "-name", "*" + BackupSuffix, "!", "-name", backupId + BackupSuffix, "-delete"],
            new ExecOptions { Purpose = "Remove older backups inside the container" }, cancellationToken);
    }

    public async Task CopyBackupInAsync(string localPath, string backupId, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        var target = BackupFolder + "/" + backupId + BackupSuffix;

        Require(await docker.CopyInAsync(localPath, container, target, cancellationToken).ConfigureAwait(false),
            "The backup could not be copied into the container.");

        // GitLab restores as its own user and refuses an archive it cannot read.
        Require(await docker.ExecAsync(container, ["chown", "git:git", target],
                new ExecOptions { Purpose = "Hand the backup to GitLab" }, cancellationToken).ConfigureAwait(false),
            "The backup could not be handed to GitLab.");
    }

    public Task<CommandResult> RemoveBackupAsync(string backupId, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        return docker.ExecAsync(container, ["rm", "-f", BackupFolder + "/" + backupId + BackupSuffix],
            new ExecOptions { Purpose = "Remove the restored archive from the container" }, cancellationToken);
    }

    /// <summary>
    /// Notes inside GitLab's data which backup was restored into it. A second run of a
    /// restore reads this and leaves the data alone, instead of putting the old backup
    /// over work done since.
    /// </summary>
    public async Task MarkRestoredAsync(string backupId, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        Require(await docker.ExecAsync(container, ["sh", "-c", "printf '%s' '" + backupId + "' > " + RestoredMarker],
                new ExecOptions { Purpose = "Note which backup was restored" }, cancellationToken).ConfigureAwait(false),
            "The note about the restored backup could not be written.");
    }

    /// <summary>The backup that was restored into this GitLab, or null when none was.</summary>
    public async Task<string?> RestoredBackupAsync(CancellationToken cancellationToken)
    {
        var result = await docker.ExecAsync(container, ["cat", RestoredMarker],
            new ExecOptions { Purpose = "Which backup was restored here", Timeout = TimeSpan.FromSeconds(45) },
            cancellationToken).ConfigureAwait(false);

        var text = result.Ok && result.Lines.Count > 0 ? result.Lines[0].Trim() : null;

        return string.IsNullOrEmpty(text) || !BackupIdPattern().IsMatch(text) ? null : text;
    }

    /// <summary>Stops the parts of GitLab that use the database, as a restore requires.</summary>
    public async Task StopApplicationAsync(CancellationToken cancellationToken)
    {
        foreach (var service in (string[])["puma", "sidekiq"])
        {
            Require(await docker.ExecAsync(container, ["gitlab-ctl", "stop", service],
                    new ExecOptions { Purpose = "Stop " + service }, cancellationToken).ConfigureAwait(false),
                "GitLab's " + service + " service could not be stopped.");
        }
    }

    /// <summary>
    /// Has GitLab restore a backup. The program prints one line for every statement of the
    /// database - tens of thousands - so its output is not logged as it is; what is worth
    /// reading comes back in the digest.
    /// </summary>
    public async Task<RestoreDigest> RestoreBackupAsync(string backupId, Action<string>? onLine, CancellationToken cancellationToken)
    {
        RequireBackupId(backupId);

        var result = await docker.ExecAsync(container, ["gitlab-backup", "restore", "BACKUP=" + backupId, "force=yes"],
            new ExecOptions
            {
                Purpose = "Restore the backup",
                Timeout = TimeSpan.FromHours(8),
                OnLine = onLine,
                LogOutput = false,
                Environment = [new("GITLAB_ASSUME_YES", "1")]
            },
            cancellationToken).ConfigureAwait(false);

        Require(result, "GitLab could not restore the backup.");

        return RestoreDigest.Of(result.Lines);
    }

    public async Task ReconfigureAsync(Action<string>? onLine, CancellationToken cancellationToken) =>
        Require(await docker.ExecAsync(container, ["gitlab-ctl", "reconfigure"],
                new ExecOptions { Purpose = "Reconfigure GitLab", Timeout = TimeSpan.FromMinutes(30), OnLine = onLine },
                cancellationToken).ConfigureAwait(false),
            "GitLab could not apply its configuration.");

    public async Task RestartAsync(CancellationToken cancellationToken) =>
        Require(await docker.RestartAsync(container, cancellationToken).ConfigureAwait(false),
            "The GitLab container could not be restarted.");

    /// <summary>
    /// Asks GitLab whether everything it stores encrypted can still be read with the
    /// secrets file in place. The number is how many values can not.
    /// </summary>
    public async Task<int> UnreadableSecretsAsync(CancellationToken cancellationToken)
    {
        var result = await docker.ExecAsync(container, ["gitlab-rake", "gitlab:doctor:secrets"],
            new ExecOptions { Purpose = "Check the encrypted values", Timeout = TimeSpan.FromMinutes(20) },
            cancellationToken).ConfigureAwait(false);

        Require(result, "GitLab could not check its encrypted values.");

        return UnreadableIn(result.Lines)
            ?? throw new GitLabCommandException(
                "GitLab's check of its encrypted values gave no result that could be read. The diagnostic log has what it printed.",
                result.Tail(8));
    }

    /// <summary>
    /// Reads the answer of <c>gitlab:doctor:secrets</c>: one "failures: N" line per kind of
    /// record and a "Total: N row(s) affected" line at the end, possibly wrapped in colour
    /// codes. Null when there is neither - silence is not taken for "all is well".
    /// </summary>
    internal static int? UnreadableIn(IEnumerable<string> lines)
    {
        var failures = 0;
        var total = 0;
        var seen = false;

        foreach (var raw in lines)
        {
            var line = ColourCode().Replace(raw, string.Empty);
            var sum = TotalLine().Match(line);

            if (sum.Success)
            {
                total = Math.Max(total, int.Parse(sum.Groups[1].Value, CultureInfo.InvariantCulture));
                seen = true;
                continue;
            }

            var match = FailuresLine().Match(line);

            if (match.Success)
            {
                failures += int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                seen = true;
            }
        }

        return seen ? Math.Max(failures, total) : null;
    }

    /// <summary>
    /// Refreshes the database's statistics after a restore, as GitLab's restore
    /// instructions ask, so the first queries are not slow. Worth doing, not worth failing for.
    /// </summary>
    public Task<CommandResult> AnalyzeDatabaseAsync(CancellationToken cancellationToken) =>
        docker.ExecAsync(container, ["gitlab-psql", "-c", "SET statement_timeout = 0; ANALYZE;"],
            new ExecOptions { Purpose = "Refresh the database statistics", Timeout = TimeSpan.FromMinutes(30) },
            cancellationToken);

    /// <summary>GitLab's own check of itself. Returns the lines that report a problem.</summary>
    public async Task<IReadOnlyList<string>> SelfCheckAsync(CancellationToken cancellationToken)
    {
        var result = await docker.ExecAsync(container, ["gitlab-rake", "gitlab:check", "SANITIZE=true"],
            new ExecOptions { Purpose = "GitLab's own check", Timeout = TimeSpan.FromMinutes(20) },
            cancellationToken).ConfigureAwait(false);

        var problems = CheckProblems(result.Lines);

        if (!result.Ok && problems.Count == 0)
        {
            problems.Add("The check ended with an error: " + result.Tail(3));
        }

        return problems;
    }

    /// <summary>
    /// The lines of GitLab's check that report a problem. Most questions are answered "yes"
    /// when all is well; the one about orphaned records is answered "no".
    /// </summary>
    internal static List<string> CheckProblems(IEnumerable<string> lines) =>
        [.. lines
            .Select(line => ColourCode().Replace(line, string.Empty).Trim())
            .Where(line => CheckGoodNo().IsMatch(line) ? CheckSaysYes().IsMatch(line) : CheckProblem().IsMatch(line))];

    private async Task<Dictionary<string, string>> RailsAsync(string purpose, string script, bool logOutput, CancellationToken cancellationToken, string? input = null)
    {
        // Starting GitLab's Rails environment takes most of a minute on its own.
        var result = await docker.ExecAsync(container, ["gitlab-rails", "runner", script],
            new ExecOptions { Purpose = purpose, Timeout = TimeSpan.FromMinutes(10), LogOutput = logOutput, Input = input },
            cancellationToken).ConfigureAwait(false);

        if (!result.Ok)
        {
            throw new GitLabCommandException(
                "GitLab did not answer the question \"" + purpose + "\". It may still be starting: wait a minute and try again.",
                logOutput ? result.Tail() : "The output is not logged because it may contain a token.");
        }

        return Marked(result.Lines);
    }

    /// <summary>Picks the <c>@@key=value</c> lines out of whatever else the command printed.</summary>
    internal static Dictionary<string, string> Marked(IEnumerable<string> lines)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var line in lines)
        {
            var text = line.Trim();

            if (!text.StartsWith("@@", StringComparison.Ordinal))
            {
                continue;
            }

            var equals = text.IndexOf('=', StringComparison.Ordinal);

            if (equals > 2)
            {
                values[text[2..equals]] = text[(equals + 1)..];
            }
        }

        return values;
    }

    private static string Value(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static int Number(Dictionary<string, string> values, string key) =>
        int.TryParse(Value(values, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1;

    private static void Require(CommandResult result, string message)
    {
        if (!result.Ok)
        {
            throw new GitLabCommandException(message + " The diagnostic log has the details.", result.Tail(12));
        }
    }

    private static void RequireBackupId(string backupId)
    {
        if (!BackupIdPattern().IsMatch(backupId))
        {
            throw new ArgumentException("Not a backup name this application wrote: " + backupId, nameof(backupId));
        }
    }

    [GeneratedRegex(@"^Password:\s*(\S.*)$")]
    private static partial Regex PasswordLine();

    [GeneratedRegex(@"failures:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex FailuresLine();

    [GeneratedRegex(@"Total:\s*(\d+)\s+row", RegexOptions.IgnoreCase)]
    private static partial Regex TotalLine();

    [GeneratedRegex(@"\x1B\[[0-9;]*m")]
    private static partial Regex ColourCode();

    [GeneratedRegex(@"\.\.\.\s*(no|failed)\b|^\s*Failure", RegexOptions.IgnoreCase)]
    private static partial Regex CheckProblem();

    /// <summary>Questions where "no" is the good answer.</summary>
    [GeneratedRegex(@"\borphaned\b", RegexOptions.IgnoreCase)]
    private static partial Regex CheckGoodNo();

    [GeneratedRegex(@"\.\.\.\s*yes\b", RegexOptions.IgnoreCase)]
    private static partial Regex CheckSaysYes();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,80}$")]
    private static partial Regex BackupIdPattern();
}

/// <summary>
/// The small Ruby programs handed to <c>gitlab-rails runner</c>. Each answers with
/// <c>@@key=value</c> lines, so warnings GitLab prints around them do no harm.
/// <para>
/// Nothing the person typed is pasted into a script without a strict check first.
/// </para>
/// </summary>
public static partial class RailsScripts
{
    /// <summary>Expects the first password on its input; answers whether it still fits.</summary>
    public const string RootPassword =
        "u = User.find_by(id: 1) || User.admins.order(:id).first; " +
        "p = STDIN.read.to_s.strip; " +
        "puts '@@root=' + ((u && !p.empty? && u.valid_password?(p)) ? 'initial' : 'changed')";

    public const string ReadSettings =
        "s = Gitlab::CurrentSettings.current_application_settings; " +
        "puts '@@signup=' + s.signup_enabled.to_s; " +
        "puts '@@ping=' + s.usage_ping_enabled.to_s";

    public const string Counts =
        "puts '@@projects=' + Project.count.to_s; " +
        "puts '@@users=' + User.count.to_s; " +
        "puts '@@variables=' + Ci::Variable.count.to_s";

    public static string WriteSettings(InstanceSettings wanted) =>
        "s = Gitlab::CurrentSettings.current_application_settings; " +
        "s.update!(signup_enabled: " + Ruby(wanted.SignupEnabled) + ", usage_ping_enabled: " + Ruby(wanted.ServicePingEnabled) + "); " +
        "puts '@@saved=true'";

    public static string EnsureRunner(string description) =>
        "d = '" + Checked(description) + "'; " +
        "r = Ci::Runner.instance_type.find_by(description: d); " +
        "if r.nil?; " +
        "admin = User.admins.order(:id).first; " +
        "res = Ci::Runners::CreateRunnerService.new(user: admin, params: { runner_type: 'instance_type', description: d, run_untagged: true }).execute; " +
        "raise res.message.to_s unless res.success?; " +
        "r = res.payload[:runner]; " +
        "puts '@@created=true'; " +
        "end; " +
        "puts '@@token=' + r.token";

    public static string RunnerOnline(string description) =>
        "r = Ci::Runner.instance_type.find_by(description: '" + Checked(description) + "'); " +
        "puts '@@online=' + (!r.nil? && r.online?).to_s";

    private static string Ruby(bool value) => value ? "true" : "false";

    private static string Checked(string description) =>
        DescriptionPattern().IsMatch(description)
            ? description
            : throw new ArgumentException("The runner description may contain letters, digits, spaces, dots and hyphens only.", nameof(description));

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._\-]{0,60}$")]
    private static partial Regex DescriptionPattern();
}
