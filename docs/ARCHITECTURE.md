# Architecture

How the code is organised, and why it is organised that way.

---

## 1. Two projects and a test project

```
GitLabSetup.Core        net10.0            every decision, no window
GitLabSetup.App         net10.0-windows    WPF: shows, asks, wires things together
GitLabSetup.Core.Tests  net10.0            xUnit v3, offline
```

`Core` knows nothing about WPF. Everything that decides something - what to install, when
a backup is complete, which backups may go, what counts as a successful restore - is in
`Core` and is tested there. `App` turns states into pixels and clicks into calls; it has no
tests of its own and is kept thin enough not to need many.

The nightly backup and the administrator helper for the runner service are not separate
programs. They are the same executable started with a switch (`--backup`,
`--runner-service`), which ends without opening a window. One program means one thing to
copy to the share and one version to reason about.

## 2. The idea everything rests on: look, then change, then look again

GitLab Setup is not an installer that runs once. Every step is written as

1. **look** at how things are;
2. if they are as they should be, say so and **change nothing**;
3. otherwise change the one thing, and **read back** that it took.

That makes every job safe to stop and repeat, turns a second run of the set-up into a
health check, and means the application remembers almost nothing: what is true is asked of
Docker, GitLab, Windows and the share each time. The settings file holds the person's
choices, not the state of the world.

The tests hold each job to this: after a complete run, a second run must leave the
stand-in Docker, every file and the settings exactly as they were.

## 3. Steps, jobs and the engine

```csharp
public interface ISetupStep
{
    string Id { get; }
    string Title { get; }
    bool CanSkip { get; }
    Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken ct);
}
```

A step returns `Done`, `NeedsInput` (the person has to type, choose or approve something)
or `Failed`. While it runs it reports through `IStepReporter`: a line of progress, a
success, a warning, a detail.

A **job** is an ordered list of steps (`Jobs.For`):

| Job | Steps |
|-----|-------|
| Set up | machine, docker, share, options, install, signin, settings, runner, schedule, finish |
| Back up now | backup |
| Test a restore | docker, share, pick, test-start, restore-data, verify, cleanup |
| Restore | machine, docker, share, restore-plan, restore-install, restore-data, verify, runner, schedule, finish |
| Try it with a test project | project-create, project-pipeline, project-check |
| Remove the test project | project-remove |

Steps are shared between jobs. `RestoreDataStep` and `VerifyStep` do not know whether they
work on the real GitLab or on the throw-away copy; they ask `tools.Target(session)`.

The **engine** (`WizardEngine`) runs the steps of one job in order and stops at the first
that is not `Done`. It turns exceptions into sentences (`Explain`), publishes every state
change and every line of activity, passes everything it publishes through the secret
registry, and supports running again from a given step and skipping a step that allows it.
It has no idea what GitLab is.

The **session** (`SetupSession`) is the memory of one run of one job: what the person
typed, what the steps found, what was changed and how to undo it. It is created fresh for
every run from the saved settings and thrown away afterwards.

### Approvals

Nothing is changed before the person has seen what will happen. The approval is not a
flag but a **fingerprint of the plan**: the set-up's covers every choice; a restore's
covers the backup, the choices and whether a GitLab is replaced; a test's covers the
backup. A step compares the approved fingerprint with the current one and asks again when
they differ. Replacing an existing GitLab needs a second, separate confirmation that no
fingerprint can supply.

## 4. The seams

Everything outside the process is reached through an interface, collected in one record,
the `Toolbox`:

| Seam | Real implementation | Stands for |
|------|---------------------|-----------|
| `IDocker` | `DockerCli` over `IProcessRunner` | The `docker` program |
| `IDockerDesktop` | `WindowsDockerDesktop` (App) | Is it installed, start it, start at sign-in |
| `IFileSystem` | `RealFileSystem` | Local disk and the share |
| `IMachine` | `SystemMachine` | Windows version, memory, ports in use |
| `IProcessRunner` | `ProcessRunner` | Starting any program |
| `IElevatedRunner` | `ElevatedRunner` | Starting one program through the administrator prompt |
| `IVersionCatalog` | `DockerHubCatalog` | The list of GitLab versions |
| `IRunnerDownloads` | `RunnerDownloads` | The runner program and its fingerprint |
| `IRunnerService` | `WindowsRunnerService` | The runner as a Windows service |
| `IScheduledTasks` | `WindowsScheduledTasks` | Task Scheduler |
| `IWebProbe` | `WebProbe` | Does an address answer |
| `ISettingsStore` | `JsonSettingsStore` | The settings file |
| `ITimeline` | `SystemTimeline` | The clock and every wait |
| `IAppLog` | Serilog behind two filters | The diagnostic log |

There is no REST client for GitLab. The application talks to the GitLab *inside the
container*, through `docker exec`: GitLab's own tools for backup, restore and checks, and
small Ruby one-liners handed to `gitlab-rails runner` for the few things that have no tool
(`GitLabInstance`, `RailsScripts`). That needs no API token - which would be one more
secret to keep - and works before any user exists. The scripts answer with `@@key=value`
lines so that whatever else GitLab prints around them does no harm.

### Running programs

`CommandSpec` is a file name and a **list** of arguments. Nothing passes through a shell.
Input can be a text or a file streamed to the program's standard input; that is how the
configuration archive reaches a Docker volume without its path or content appearing on a
command line. Output is collected line by line, logged unless the command is marked as
possibly carrying a secret, and capped by a timeout.

## 5. The parts of Core

**`GitLab/`** - `GitLabVersion` (only exact release tags are versions), `InstallOptions`
(the choices, their problems, their fingerprint), `Deployment` (the names Docker knows one
GitLab by: the real one and the test copy share none), `ComposeFile` (the same options
always give the same text, which is how "nothing to do" is told from "changed by hand"),
`GitLabInstance` (the conversation with the GitLab inside).

**`TestProject/`** - the files of the test project lie in `Content/` as ordinary files,
are left out of compilation and embedded in the library under their paths.
`TestProjectContent` reads them back with Unix line ends, whatever the disk they were
built from had. The project is created inside GitLab by a script that receives the files
as JSON on its input, so no access token is needed and nothing is cloned or pushed from
this computer; the commit is made by GitLab's own service class, which starts the pipeline
as a push would. The project is recognised by the first words of its description, and the
scripts that change or remove anything check for them first.

**`Backup/`** - `BackupJob` is the whole backup run and is used unchanged by the window and
by the nightly task. Order matters and is fixed: archive in the container, configuration
archive, copy out, fingerprints, copy to the share, read back, manifest last, then - and
only then - retention. `BackupCatalog` reads the share; `Retention` is a pure function from
a list of backups and a date to the ones that may go; `AppCopy` keeps the copies of the
application on the local disk and on the share current.

**`Runner/`** - download and fingerprint check, the configuration file, the service.

**`Schedule/`** - the task as the XML document Task Scheduler takes and gives back, so what
was created can be read and compared.

**`Local/`** - programs, files, folders (`Locations`, `ShareLayout`), this computer
(`MachineCheck` is a pure function from a report to findings).

**`Security/`** - `Redactor` masks by shape; `SecretRegistry` masks by value.

**`Wizard/`** - contracts, engine, session, settings, the steps, `OverviewProbe`.

## 6. The App

- **`Composition`** builds the `Toolbox` with the real implementations. It is the only
  place that knows them.
- **`MainViewModel`** owns the window: the overview or one job. **`OverviewViewModel`**
  turns an `Overview` into lines with a colour and a sentence. **`StepViewModel`** shows
  any step; the steps that ask something have a view model of their own
  (`InputStepViewModels`) with exactly the fields they need.
- **`WizardRunner`** runs the engine off the UI thread and brings its events back.
- **`Logging`** - Serilog to a daily file, wrapped in the redacting log, plus the list in
  the window.
- **`Showcase`** - example data and steps that do nothing, for screenshots and for looking
  without touching.

The theme (colours, type scale, control styles) is plain XAML resource dictionaries.

## 7. Logging and secrets

```
step / engine ──► RedactingAppLog ──► Serilog file
                      │                 window list
                      ├─ SecretRegistry  (values the application knows to be secret)
                      └─ Redactor        (shapes that look like secrets)
```

A value is registered the moment it is obtained. Commands that may print a secret are
marked `LogOutput = false` at the place they are built, so their output never reaches the
log at all; the two filters are the second and third line of defence. See
[Security](SECURITY.md).

## 8. Testing

All tests are offline and take a few seconds.

- **A test world** (`TestWorld`) stands in for one computer: a `FakeDocker` with a GitLab
  inside it that behaves in the ways that matter - it starts slowly, refuses ports that are
  taken, ties encrypted values to the secrets file they were written with, refuses a
  restore whose preconditions are not met, hears from a runner only when a service is
  running; a `FakeFileSystem` with a share that can be unreachable, read-only or full; fake
  Windows services, tasks and prompts; a clock that only moves when something waits.
- **Whole-run tests** run each job from the first step to the last against that world, then
  again, and assert on the world: what exists, what changed, what was logged.
  A restore on a "new computer" is a second world that is handed the first one's share.
- The fake GitLab also **runs pipelines**: one moves on each time it is asked about, can
  wait for a runner that never comes, fail in a chosen job, or pass and leave out one of
  the things it should have published - which is how "green, but the package is not
  there" is tested.
- **Unit tests** cover the pure parts: versions, the Compose file, retention, the task XML,
  the runner configuration, reading the output of `docker` and `sc`.
- **`SourceTreeGuardTests`** reads the repository and fails on anything that looks like a
  secret or a personal detail.

What the tests cannot prove is that the real GitLab, Docker and Windows behave as the
stand-ins do. That is what the real run in [Tasks](TASKS.md) and the notes in
[Research](RESEARCH.md) are for.

## 9. Decisions worth knowing

| Decision | Why |
|----------|-----|
| Docker Desktop, not WSL by hand or a virtual machine | One supported product the person can see, update and uninstall; the official GitLab image runs unchanged |
| Enterprise Edition image without a licence | Same features as Community Edition; a licence can be added later without migrating |
| Exact version, never `latest` | A restore needs exactly the version of the backup; an upgrade must be a decision |
| Data in Docker volumes on the local disk | A database on a network share is slow and gets corrupted |
| Secrets file inside the backup folder | A backup without it cannot be restored completely; see [Security](SECURITY.md) |
| Secrets put into the volume before GitLab's first start | GitLab then never creates secrets of its own that would not fit the data |
| A scheduled task as the person, not a service | Docker Desktop only runs while the person is signed in; the task needs the person's sign-in for the share and no stored password |
| The same executable for window, backup and helper | One thing to copy to the share; one version |
| The task starts a local copy of the application | A network drive is not there for a task, nor for the administrator side of Windows |
| No GitLab API client | No token to create, store and rotate |
| Plain HTTP in this version | Certificates for a home name are a project of their own |
