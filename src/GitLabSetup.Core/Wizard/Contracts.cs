using GitLabSetup.Core.Abstractions;

namespace GitLabSetup.Core.Wizard;

/// <summary>The things the application can do. Each is its own ordered list of steps.</summary>
public enum JobKind
{
    /// <summary>Install and configure GitLab on this computer. Run again, it is a health check.</summary>
    Setup,

    /// <summary>Make a backup now and put it on the share.</summary>
    Backup,

    /// <summary>Restore the newest backup into a throw-away copy, check it, remove it again.</summary>
    RestoreTest,

    /// <summary>Bring GitLab back on a new or reinstalled computer from a backup on the share.</summary>
    Restore,

    /// <summary>Put a small project into GitLab whose pipeline uses every part of it, and check what comes out.</summary>
    TestProject,

    /// <summary>Take that project out of GitLab again.</summary>
    RemoveTestProject
}

/// <summary>Stable identifiers of the steps. A step keeps its identifier in every job it is part of.</summary>
public static class StepIds
{
    public const string Machine = "machine";
    public const string Docker = "docker";
    public const string Share = "share";
    public const string Options = "options";
    public const string Install = "install";
    public const string SignIn = "signin";
    public const string Settings = "settings";
    public const string Runner = "runner";
    public const string Schedule = "schedule";
    public const string Finish = "finish";

    public const string Backup = "backup";

    public const string Pick = "pick";
    public const string TestStart = "test-start";
    public const string RestoreData = "restore-data";
    public const string Verify = "verify";
    public const string CleanUp = "cleanup";

    public const string RestorePlan = "restore-plan";
    public const string RestoreInstall = "restore-install";

    public const string ProjectCreate = "project-create";
    public const string ProjectPipeline = "project-pipeline";
    public const string ProjectCheck = "project-check";
    public const string ProjectRemove = "project-remove";
}

public enum StepState
{
    /// <summary>Not started.</summary>
    Pending,

    /// <summary>The application is working.</summary>
    Running,

    /// <summary>The application is waiting for the person to do something outside it, e.g. in the browser.</summary>
    WaitingForYou,

    /// <summary>The step stopped because it needs something typed or chosen in the application.</summary>
    NeedsInput,

    Done,

    /// <summary>The person chose not to do this step.</summary>
    Skipped,

    Failed
}

public enum StepOutcome
{
    Done,
    NeedsInput,
    Failed
}

/// <param name="Outcome">How the step ended.</param>
/// <param name="Message">One or two sentences for the person.</param>
/// <param name="Detail">Extra technical detail for the log.</param>
public sealed record StepResult(StepOutcome Outcome, string Message, string? Detail = null)
{
    public static StepResult Done(string message) => new(StepOutcome.Done, message);

    public static StepResult NeedsInput(string message) => new(StepOutcome.NeedsInput, message);

    public static StepResult Failed(string message, string? detail = null) => new(StepOutcome.Failed, message, detail);
}

public sealed record StepStatus(string StepId, StepState State, string Message);

public sealed record StepActivity(string StepId, DateTimeOffset Timestamp, LogLevel Level, string Message);

/// <summary>How a step tells the person - and the log - what it is doing.</summary>
public interface IStepReporter
{
    /// <summary>Something that happened; shown in the step's activity list.</summary>
    void Info(string message);

    void Success(string message);

    void Warning(string message);

    /// <summary>What the application is doing right now; replaces the previous status line.</summary>
    void Working(string message);

    /// <summary>The application is waiting for the person to act outside it.</summary>
    void Waiting(string message);

    /// <summary>Technical detail for the log file only.</summary>
    void Detail(string message);
}

/// <summary>
/// One step of a job.
/// <para>
/// The contract that makes every job safe to run again: <see cref="RunAsync"/> first finds
/// out whether the step's outcome already holds and returns <see cref="StepOutcome.Done"/>
/// without changing anything if it does. A step that cannot continue without the person
/// returns <see cref="StepOutcome.NeedsInput"/>; the input is written to the
/// <see cref="SetupSession"/> and the step is run again.
/// </para>
/// </summary>
public interface ISetupStep
{
    string Id { get; }

    string Title { get; }

    /// <summary>True when the job works without this step.</summary>
    bool CanSkip { get; }

    Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken);
}

/// <summary>
/// The application cannot go on by itself; the message says what the person has to do.
/// Shown as it is - it is written for the person, not for the log.
/// </summary>
public sealed class NeedsYouException(string message) : Exception(message);
