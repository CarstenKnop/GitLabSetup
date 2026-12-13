# GitLab Setup

**Your own GitLab on your Windows PC - installed for you, backed up to your NAS every night, with a tested way back.**

![Platform: Windows 10 and 11](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![C# 14](https://img.shields.io/badge/C%23-14-239120)
![User interface: WPF, MVVM](https://img.shields.io/badge/UI-WPF%20%C2%B7%20MVVM-5C2D91)
![Tests: xUnit v3](https://img.shields.io/badge/tests-xUnit%20v3-2E7D32)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-F2C744)](LICENSE)

GitLab Setup is a guided Windows application that installs a self-hosted
[GitLab](https://about.gitlab.com/) in Docker Desktop, adds a CI runner, GitLab Pages and the
container registry, and puts a complete backup on a network share - a Synology NAS, for
example - every night. When the computer dies or is replaced, the same application on the
new computer brings everything back: **open the share, start the application, choose
"Restore onto this computer"**. At most the work since the last nightly backup is lost.

The application does the work. You type where the backups should go, read the plan, and set
your own password in the browser. Everything else - Docker, the container, the settings of a
private instance, the runner, the scheduled task, the first backup - happens by itself, and
every step says what it is doing and why.

![The overview: GitLab, Docker Desktop, runner, nightly backup, backups on the NAS and the last restore test, all in place](docs/images/overview.png)

<sub>All names, addresses and accounts in the screenshots are examples.</sub>

## Contents

- [What it looks like](#what-it-looks-like)
- [How it works](#how-it-works)
- [The jobs](#the-jobs)
- [Features](#features)
- [What you need](#what-you-need)
- [Getting started](#getting-started)
- [Using it](#using-it)
- [When the computer is gone](#when-the-computer-is-gone)
- [Safety in short](#safety-in-short)
- [Undoing it](#undoing-it)
- [When something does not work](#when-something-does-not-work)
- [Documentation](#documentation)
- [Project layout](#project-layout)
- [Built with](#built-with)
- [Limits](#limits)
- [Contributing](#contributing)
- [Licence](#licence)
- [Author](#author)

## What it looks like

**The plan before anything is changed.** Step 4 proposes an address, ports and a GitLab
version, and lists everything the set-up will do. Nothing is touched until you press
**Start the setup**.

![Step 4: address, ports, features, backup time, and the list of what will happen](docs/images/setup-options.png)

**Your turn, when it has to be you.** GitLab makes up a first password. The application
shows it once so that you can sign in and replace it with your own - in the browser, not
here.

![Step 6: the first password, shown once, and the instructions for changing it](docs/images/setup-first-sign-in.png)

<details>
<summary>More screenshots</summary>

**Step 5 - installing GitLab, with what Docker reports**

![Step 5: the image is downloaded and GitLab starts](docs/images/setup-install.png)

**Step 10 - the address, the reminders, every change and how to take it back**

![Step 10: GitLab's address, the reminders and the list of changes](docs/images/setup-finished.png)

**Test a restore - the proof that a backup works**

![Test a restore: the backup was restored into a throw-away copy and checked](docs/images/restore-test.png)

**Restore onto this computer - what will happen, before it happens**

![Restore: the chosen backup and the list of what the restore will do](docs/images/restore-plan.png)

</details>

## How it works

```mermaid
flowchart LR
    You["You and your<br/>other devices"] -- "http, Git over SSH" --> GitLab
    subgraph PC["Your Windows PC"]
        subgraph Docker["Docker Desktop"]
            GitLab["GitLab container<br/>data in Docker volumes<br/>on the local disk"]
        end
        Runner["CI runner<br/>Windows service"] -- "runs your pipelines<br/>in containers" --> Docker
        Task["Scheduled task<br/>every night"] -- "backup" --> GitLab
    end
    Task -- "data archive, configuration<br/>and secrets, manifest" --> NAS["Network share<br/>on your NAS"]
    NAS -. "Restore onto<br/>a new computer" .-> PC
```

GitLab runs in one container made from the official `gitlab/gitlab-ee` image, pinned to an
exact version. Without a licence that image gives you the Free features - the same as the
Community Edition - and keeps the door open for a licence later. Its data lives in Docker
volumes on the local disk, where a database belongs; nothing live sits on the network share.

Every night Windows starts the application without a window. It asks GitLab for a backup,
adds the files GitLab deliberately leaves out of its own backup - the configuration and the
secrets file that protects everything GitLab stores encrypted - writes a small manifest,
copies the lot to the share, reads it back, and only then removes backups that are too old.

A backup that was never restored is a hope, not a backup. **Test a restore** puts a backup
into a second, throw-away GitLab beside the real one, checks that every project and every
encrypted value is there, and removes it again.

A GitLab that starts is not yet a GitLab where everything works. **Try it with a test
project** puts a small project into your GitLab - a Windows application, a library, tests
and a website - and lets its pipeline use every part: the runner, an encrypted CI/CD
variable, the NuGet package registry, the container registry, Pages and the Releases page.
Then it looks at what came out. **Remove the test project** takes it away again.

![The test project: seven jobs passed, and the package, the image, the release and the site were found](docs/images/test-project.png)

## The jobs

| Job | What the application does | What you do |
|-----|---------------------------|-------------|
| **Set up GitLab on this computer** | Checks the computer and Docker Desktop, checks the share, proposes the choices, installs GitLab, applies the settings of a private instance, installs the CI runner, schedules the nightly backup and makes the first one | Type the share, press **Start the setup**, set your own password in the browser, answer **Yes** once when Windows asks for administrator rights |
| **Back up now** | Exactly what the nightly task does, with the window open | Nothing |
| **Test a restore** | Restores a backup into a throw-away GitLab on other ports, checks it, removes it. The real GitLab is never touched | Press **Start the test** |
| **Restore onto this computer** | Installs the version the backup was made with, puts configuration and secrets back *before* GitLab first starts, restores the data, checks it, brings the runner and the nightly backup back | Type the share, read the plan, press **Start the restore** |
| **Try it with a test project** | Creates a small project in GitLab, runs its pipeline - tests, a NuGet package, a build that uses it, a container image, a Pages site, a release - and checks what each job published | Nothing |
| **Remove the test project** | Deletes that project with everything it published. A project that does not carry the application's mark is never touched | Nothing |

The set-up has ten steps:

| # | Step | What happens |
|---|------|--------------|
| 1 | This computer | Windows version, processor cores, memory, free disk space |
| 2 | Docker Desktop | Found? Running Linux containers? Started if not; installed through winget only if you ask for it |
| 3 | Backup location | The folder you type is opened and written to with your own Windows sign-in |
| 4 | Address and options | Name, ports, Pages, registry, web processes, runner, backup time, days to keep, GitLab version - and the plan |
| 5 | Install GitLab | Writes the Compose file, downloads the image, starts the container, waits until GitLab is ready |
| 6 | First sign-in | Shows the first password once; waits until you have replaced it |
| 7 | Instance settings | Public sign-up off, usage statistics as you chose |
| 8 | CI runner | Downloads the official `gitlab-runner.exe`, checks its published fingerprint, registers it, installs the Windows service |
| 9 | Nightly backup | Copies the application to the local disk, creates the scheduled task, makes the first backup and reads it back |
| 10 | Check and finish | Opens GitLab's address from this computer; lists the reminders, every change and the way back |

Every step first looks whether its result is already in place and changes nothing if it is.
The set-up can be stopped, closed and started again at any point, and a second run is a
health check: it looks, repairs what is missing or stopped, and reports.

## Features

- **Does the work itself** - container, settings, runner, scheduled task, backup. You type a
  folder and set a password.
- **Explains everything** - each step says what it does and why, lists what happened, and
  ends with what was changed and how to undo it.
- **Looks before it changes** - nothing is changed until you have read the plan and pressed
  the start button. An approval is for exactly the plan you read: change a choice and it
  asks again.
- **A backup that can actually be restored** - the secrets file and the configuration travel
  with every backup, each file has a fingerprint in the manifest, and every copy is read back
  from the share before the backup counts.
- **Old backups go last** - only after tonight's backup is safely on the share, never the
  newest three, however old they are.
- **A restore you can rehearse** - in a second GitLab that shares no container, volume or
  port with the real one and listens on this computer only.
- **Everything a new computer needs is on the share** - the backups, a ready-to-run copy of
  this application and a note that says what to do.
- **Proof that it all works** - a test project whose pipeline goes through the runner, the
  package registry, the container registry, Pages and releases, checked from outside and
  removable with one click.
- **Replaces nothing without a second yes** - a restore onto a computer that already has a
  GitLab needs a tick of its own in addition to the start button.
- **Runs as you** - no administrator rights, except for one Windows prompt to install the
  runner service. No password of yours is ever typed into the application.
- **A diagnostic log without secrets** - in the window and in a file, with passwords, tokens
  and keys removed before anything is written.

## What you need

- Windows 10 (22H2) or Windows 11, 64-bit, with 4 processor cores and 8 GB of memory at the
  very least; 8 cores and 16 GB are GitLab's own baseline. About 25 GB of free disk space to start with.
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) set to Linux containers.
  If it is missing, the application offers to install it through winget.
- A folder on a network share that your Windows sign-in can write to, for example
  `\\nas\backup\gitlab`. Create the share on the NAS yourself; the application only uses it.
- Internet access for the downloads: the GitLab image (about 2 GB) and the runner program.
- To build from source: the [.NET 10 SDK](https://dotnet.microsoft.com/download).

## Getting started

Get the source, then in its folder build a copy that runs on any Windows PC without
installing .NET first:

```powershell
dotnet publish src/GitLabSetup.App -p:PublishProfile=win-x64
```

The result is in `artifacts\publish`. Start `GitLabSetup.exe` from there. This is the copy
to use for real: the application puts a copy of itself on the share, and a new computer has
to be able to start that copy with nothing else installed.

To try it from source, or to build everything and run the tests:

```powershell
dotnet run --project src/GitLabSetup.App
```

```powershell
dotnet build
```

```powershell
dotnet test
```

To look at the application without touching anything, start it in showcase mode. It shows
example data, and no button starts anything:

```powershell
dotnet run --project src/GitLabSetup.App -- --showcase done
```

The scenes are `overview`, `options`, `install`, `signin`, `done`, `test`, `restore` and
`project`.

## Using it

1. Start the application. The overview shows how things stand; on a new computer, press
   **Set up GitLab**.
2. Steps 1 and 2 run by themselves. If Docker Desktop has never been started, it asks you to
   accept its terms in its own window.
3. **Type the backup folder**, for example `\\nas\backup\gitlab`. If Windows has never opened
   that share, open it once in File Explorer and tick *Remember my credentials*.
4. **Read the plan** in step 4. The proposals are sensible; change what you like. Press
   **Start the setup**.
5. The download and GitLab's first start take 5 to 15 minutes. Then **sign in as `root`**
   with the password the application shows, set your own password, and press **Continue**.
6. Answer **Yes** when Windows asks for administrator rights for the runner service.
7. The last step shows the address. Press **Open GitLab in the browser** - and bookmark it.

Then press **Try it** beside *Try it with a test project*: ten minutes later you know that
pipelines, packages, the container registry, Pages and releases work on your GitLab - or
which of them does not.

From then on there is nothing to do. Open the application now and then: the overview shows
the age of the newest backup and the result of the last restore test. **Test a restore**
once after the set-up, and again every few months.

The [user guide](docs/USER-GUIDE.md) walks through every job step by step.

## When the computer is gone

On the new computer:

1. Open the backup folder on the NAS in File Explorer.
2. Start `app\GitLabSetup.exe` from that folder. (The note `READ-ME-FIRST.txt` beside it
   says the same.)
3. Choose **Restore onto this computer**, type the folder, read the plan, press
   **Start the restore**.

The application installs Docker Desktop if you ask it to, installs the same GitLab version,
puts the saved configuration and secrets in place, restores the data, checks that
everything can be read, registers a runner for the new computer and schedules the nightly
backup again. If the old computer's name was GitLab's address, the new computer's name
takes its place; you can type another one.

## Safety in short

- **The application stores no secrets.** Its settings are a folder, a name, some ports and
  some switches. There is no field in them that could hold a password or a token.
- **You never type a password into it.** The share is reached with the Windows sign-in you
  already use for it. GitLab's first password is shown once, never logged, never saved, and
  forgotten the moment you have replaced it.
- **The backup folder is the crown jewels.** It holds your repositories and the secrets file
  that decrypts everything GitLab stores encrypted. Whoever can read it can read everything.
  Keep the share private, and encrypt the copy you send off-site.
- **The runner's token is in one file**, the runner's own configuration on the local disk,
  and in the backup of that file. It is never logged.
- **Downloads are checked.** The runner program is compared with the fingerprint GitLab
  publishes for it and deleted if it does not match. The GitLab image comes from Docker Hub
  under its official name and an exact version, never `latest`.
- **Plain HTTP, for your home or office network.** This version does not set up HTTPS. Do
  not forward ports from the internet to it. See [Limits](#limits).
- **No secrets in this repository.** Everything the application keeps lives under
  `%LOCALAPPDATA%\GitLabSetup` and in the installation folder. A test scans the source tree
  for tokens, private addresses, share paths, e-mail addresses and personal paths.
- **No telemetry, no update check.** The application talks to Docker on this computer, to
  Docker Hub for the list of versions, and to GitLab's download server for the runner.

[docs/SECURITY.md](docs/SECURITY.md) has the full picture.

## Undoing it

Nothing the application does is permanent. In short: delete the scheduled task
"GitLab Setup nightly backup", stop and uninstall the service `gitlab-runner`, run
`docker compose down` for the project `gitlab` (with `-v` to delete GitLab's data as well),
and delete the installation folder. The backups on the share are yours to keep or delete.
The last step of the set-up lists exactly these steps with the paths from your computer,
and the [user guide](docs/USER-GUIDE.md#undoing-everything) has the full procedure.

## When something does not work

Every problem message says what the application found and what to do next, and **Try again**
re-runs a step at any time. The log - **Diagnostic log** at the bottom of the window, and
**Open the log folder** - shows every command with its result and never contains a secret.

[Troubleshooting](docs/TROUBLESHOOTING.md) lists the messages job by job.

## Documentation

| Document | What is in it |
|----------|---------------|
| [User guide](docs/USER-GUIDE.md) | Every job step by step, living with it, a new computer, undoing it all |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | What each problem message means and what to do |
| [Security](docs/SECURITY.md) | What is stored where, how secrets are handled, what the network sees |
| [Configuration](docs/CONFIGURATION.md) | Files and folders, the command line, what is set in GitLab, Docker and Windows |
| [Architecture](docs/ARCHITECTURE.md) | How the code is organised and why |
| [Tech sheet](docs/TECH-SHEET.md) | Versions, packages, interfaces and limits on one page |
| [Research](docs/RESEARCH.md) | The facts the design rests on, with sources, and what is still unverified |
| [Specification](docs/SPECIFICATION.md) | Goals, requirements and acceptance criteria |
| [Plan](docs/PLAN.md) | Solution shape, risks and build order |
| [Tasks](docs/TASKS.md) | The work breakdown and its status |
| [Changelog](CHANGELOG.md) | What changed in each version |

## Project layout

```
GitLabSetup.slnx
├── src/
│   ├── GitLabSetup.Core/          Logic without any user interface (net10.0)
│   │   ├── Abstractions/          The seams: log, clock
│   │   ├── Backup/                The backup run, the manifest, reading the share, retention
│   │   ├── Docker/                What is asked of the docker program, and Docker Desktop
│   │   ├── GitLab/                Versions, the choices, the Compose file, the GitLab inside
│   │   ├── Local/                 Programs, files, folders, this computer
│   │   ├── Runner/                Download, configuration and Windows service of the runner
│   │   ├── Schedule/              The task in Windows Task Scheduler
│   │   ├── Security/              Removal of secrets from everything shown or logged
│   │   ├── TestProject/           The test project: its files travel inside the library
│   │   └── Wizard/                Engine, session, settings, the jobs and their steps
│   └── GitLabSetup.App/           WPF application (net10.0-windows)
│       ├── Themes/                Colours, type scale, control styles
│       ├── Services/              Composition, logging, Windows specifics, showcase
│       ├── Converters/            State to colour, glyph and word
│       ├── ViewModels/            The overview, the window, one per step that asks something
│       └── Views/                 The window and the step templates
├── tests/
│   └── GitLabSetup.Core.Tests/    More than 370 xUnit tests for the Core library
└── docs/                          Guides, design documents, screenshots
```

## Built with

C# 14 on .NET 10, WPF with MVVM ([CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)),
[Serilog](https://serilog.net/) for diagnostics and [xUnit](https://xunit.net/) for tests.
The work itself is done by [Docker Desktop](https://www.docker.com/products/docker-desktop/),
the official [GitLab Omnibus image](https://docs.gitlab.com/install/docker/) with its own
backup and restore tools, and the official [GitLab Runner](https://docs.gitlab.com/runner/).

## Limits

- Windows only, with Docker Desktop. Docker Desktop needs a paid subscription in larger
  companies; read its terms.
- **GitLab runs while you are signed in to Windows.** Docker Desktop starts at sign-in, not
  at boot. Signed out, GitLab is down, and the nightly backup waits for your next sign-in.
  This is a computer you also work at, not a server.
- **Plain HTTP only.** No certificates are set up. Use it inside a network you trust. The
  container registry needs an `insecure-registries` entry on every computer that pushes to it.
- Upgrading GitLab to a newer version is not done by the application yet. The
  [user guide](docs/USER-GUIDE.md#upgrading-gitlab) describes the manual way.
- The share is not created for you, and nothing is configured on the NAS. An off-site copy
  of the backup folder is strongly recommended and is yours to set up, for example with
  Synology Hyper Backup.
- A restore needs the same GitLab version the backup was made with. The application takes
  care of that by installing exactly that version.
- No outgoing e-mail is configured.
- One GitLab per computer.
- English only.

## Contributing

Bug reports and suggestions are welcome as issues. For a bug, the relevant lines of the
diagnostic log help most - it contains no secrets, but it does contain the name of your
computer and the path of your backup folder, so replace those before posting. Pull requests
should keep `dotnet build` free of warnings and `dotnet test` green; logic belongs in
`GitLabSetup.Core` with a test beside it.

## Licence

Released under the [MIT Licence](LICENSE).

GitLab is a trademark of GitLab Inc. This project is not affiliated with or endorsed by
GitLab Inc., Docker Inc. or Synology Inc.

## Author

Carsten Knop
