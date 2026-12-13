# Plan

How the specification is turned into a working application, and in which order.

---

## 1. Shape of the solution

```
GitLabSetup.slnx
├── src/GitLabSetup.Core         no UI; everything that can be tested without a window
│   ├── Abstractions             log and clock seams
│   ├── Security                 Redactor, SecretRegistry
│   ├── Local                    programs, files, folders, this computer
│   ├── Docker                   the docker program, Docker Desktop
│   ├── GitLab                   versions, choices, Compose file, the GitLab inside
│   ├── Runner                   download, configuration, Windows service
│   ├── Schedule                 the task in Task Scheduler
│   ├── Backup                   backup run, manifest, share, retention
│   └── Wizard                   engine, session, settings, jobs, steps, overview
├── src/GitLabSetup.App          WPF: composition root, view models, views, showcase
└── tests/GitLabSetup.Core.Tests
```

The step contract, the engine, the log with its two filters, the theme and the source-tree
guard follow the same author's earlier guided applications; each repository is
self-contained and they share no library.

## 2. What is new compared with a one-route wizard

1. **Several jobs.** The window opens on an overview of the real state and offers jobs;
   each job is its own list of steps run by the same engine.
2. **Local programs instead of web APIs.** One seam for starting programs - argument
   lists, input through standard input, streamed output, timeouts - with Docker, the
   scheduler, the runner service and the share on top, each behind an interface.
3. **Administrator rights for one action**, through the Windows prompt, by a second copy
   of the application that does that one thing.
4. **Work without a window.** The nightly backup is the same executable with a switch.

## 3. Risks, and what was done about them

| Risk | Answer |
|------|--------|
| A backup that cannot be restored | The secrets file travels with every backup; fingerprints; read-back; and a restore test as a job of its own |
| A restore test that damages the real GitLab | Separate project, container, volumes and ports; bound to this computer only; a test asserts that every Docker call of the job names the copy |
| Retention deleting the only good backup | Only after a new backup is complete; never the newest three; incomplete ones do not count |
| A restore replacing work by mistake | A separate confirmation; an approval tied to the backup and the choices; a backup already restored is not restored again |
| Secrets in a public repository or a log | No secret is stored; three layers of redaction; whole-run tests that search for the run's secrets; the source-tree guard |
| The nightly task silently not working | It starts a local copy, as the person, with no stored password; its result is written down and shown on the overview; the age of the newest backup is read from the share itself |
| Docker Desktop only runs while signed in | Said plainly, in the plan, at the end, and in the documentation; the task catches up after a missed night |
| The stand-ins behave differently from the real programs | A list of assumptions in [Research](RESEARCH.md), each checked against the documentation and in a real run |
| A preview build of Windows breaking WSL | Outside the application's control; the Docker step explains what it sees |

## 4. Build order

1. Skeleton: solution, projects, engine, theme, logging, guard test; `dotnet build` and
   `dotnet test` green.
2. The seam for local programs and the wrappers for Docker, the scheduler, the runner and
   files.
3. Backup: run, manifest, catalogue, retention, the copy of the application.
4. The steps of the set-up and their screens.
5. Back up now, the restore test, the restore.
6. The overview.
7. The stand-in world and the tests: whole runs for each job, second runs, secret
   searches, the parts.
8. Documentation, showcase, screenshots.
9. A self-contained published copy.
10. The real run: set-up, backup, restore test, nightly task.

## 5. Where the result differs from the first plan

| First plan | What was built | Why |
|------------|----------------|-----|
| HTTP or HTTPS as a choice | HTTP only | Certificates for a home name need a domain or a private authority - a project of their own. Said under Limits |
| A separate console program for the nightly backup | The same executable with `--backup` | One thing to copy to the share, one version |
| `gitlab-ctl backup-etc` for the configuration | An archive of `/etc/gitlab` made with `tar` in the container | A fixed file name and place, and the same archive can be unpacked into an empty volume before GitLab's first start |
| GitLab keeps its own archives in the container | Only the newest archive stays in the container | The copies on the share are the backups; the local disk should not fill up |
| Pluggable error explanations | One function that maps exception types to sentences | Enough for one application; simpler to read |
| One file per step | The restore's two shared steps and their helper share a file | They are read together |
| Version and time as drop-down lists | Text boxes and a list | Simpler, and a version can be typed when the list cannot be fetched |
| Docker Desktop is updated when old | It is started and used as it is; installed on request | An update is the person's decision and Docker Desktop offers it itself |
| A firewall rule on request | None; a reminder | Windows asks about Docker Desktop by itself |
| Pages content is checked in a restore test | Counts and encrypted values are checked | The test copy has Pages switched off so that it needs no further ports |
