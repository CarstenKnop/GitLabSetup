# Configuration

The files the application keeps, its command line, and everything it sets in Docker,
GitLab and Windows. Paths are the defaults; `workshop` and `\\nas\backup\gitlab` are
examples.

---

## 1. On this computer

### The application's own folder: `%LOCALAPPDATA%\GitLabSetup`

| File | Contents |
|------|----------|
| `settings.json` | The choices (below). No secrets |
| `last-backup.json` | When the last backup ran, whether it worked, one sentence, the backup's name |
| `last-restore-test.json` | The same for the last restore test |
| `logs\gitlab-setup-<date>.log` | The diagnostic log; one file per day, fourteen days |

`settings.json`:

| Field | Meaning | Default |
|-------|---------|---------|
| `HomeFolder` | The installation folder | empty = `C:\GitLab` (on the disk Windows is on) |
| `BackupShare` | The backup folder | - |
| `Options.ImageTag` | GitLab version as an image tag, e.g. `19.6.1-ee.0` | the newest release at set-up |
| `Options.Hostname` | The name GitLab answers to | the computer's name |
| `Options.WebPort` | Port of the website | 8081 |
| `Options.SshPort` | Port for Git over SSH | 2222 |
| `Options.Pages`, `Options.PagesPort` | GitLab Pages | on, 8091 |
| `Options.Registry`, `Options.RegistryPort` | Container registry | on, 5050 |
| `Options.WebProcesses` | Processes that serve the website; 0 leaves it to GitLab | 2 in a new set-up; 0 where the setting is missing |
| `Runner`, `RunnerVersion` | Whether a CI runner is part of the set-up, and its version | on |
| `BackupHour`, `BackupMinute` | Start of the nightly backup, local time | 02:00 |
| `KeepDays` | Days a backup is kept | 14 |
| `DisableSignup` | Public sign-up off | true |
| `ServicePing` | Usage statistics to GitLab Inc. | false |
| `ApprovedPlan` | Fingerprint of the plan you approved, so an unchanged plan is not asked for again | - |
| `TestProject` | The test project was created with the application and not removed since; the overview then offers to remove it | false |
| `TestProjectPassedUtc` | When the test project's pipeline last passed with every result in place | - |

Change these through **Check the set-up**, not by hand: the application compares what is
installed with what the file says.

### The installation folder: `C:\GitLab`

| Path | Contents |
|------|----------|
| `compose\docker-compose.yml` | The description of the GitLab container. Written by the application and compared on every run |
| `app\` | A copy of the application. The scheduled task and the administrator prompt start this copy, so neither depends on a network drive |
| `runner\gitlab-runner.exe` | The official runner program |
| `runner\config.toml` | The runner's configuration, **with its token** |
| `staging\` | Exists only during a backup or restore |
| `restore-test\` | The Compose file of the throw-away copy, only during a restore test |

To use another folder, set `HomeFolder` in `settings.json` **before** the first set-up. It
has to be on a local disk.

## 2. On the share

```
\\nas\backup\gitlab
├── READ-ME-FIRST.txt             what to do on a new computer
├── app\                          a ready-to-run copy of the application
└── backups\
    ├── 20261210-020000\          one folder per backup, named after the moment (UTC)
    │   ├── 1796868000_2026_12_10_19.6.1-ee_gitlab_backup.tar
    │   ├── gitlab-config.tar
    │   ├── runner-config.toml    only with a runner
    │   ├── docker-compose.yml
    │   └── manifest.json         written last
    └── ...
```

`manifest.json` (no secrets):

| Field | Meaning |
|-------|---------|
| `Format` | 1 |
| `CreatedUtc` | When the backup was made |
| `BackupId` | The name GitLab knows the backup by |
| `Options` | The choices of that installation - what a restore rebuilds |
| `Runner`, `RunnerVersion` | Whether there was a runner, and which |
| `Machine` | The computer's name |
| `AppVersion` | Version of the application that made it |
| `Projects`, `Users`, `Variables` | What GitLab held; -1 when it could not be counted |
| `Files` | Name, kind, size and SHA-256 of every file |

Folders in `backups` whose names are not a date and time are ignored and never deleted.

**Retention.** After a successful backup: complete backups older than `KeepDays` are
removed, except the newest three; folders without a manifest are removed when older than a
day.

## 3. In Docker

| Thing | Name |
|-------|------|
| Compose project | `gitlab` |
| Container | `gitlab`, restart policy `always` |
| Image | `gitlab/gitlab-ee:<version>-ee.0` |
| Volumes | `gitlab_config` (`/etc/gitlab`), `gitlab_logs` (`/var/log/gitlab`), `gitlab_data` (`/var/opt/gitlab`) |
| Published ports | web port, SSH port to 22, Pages port, registry port |
| Shared memory | 256 MB |

Set through the Compose file, in GitLab's `GITLAB_OMNIBUS_CONFIG`:

```
external_url 'http://workshop:8081'
gitlab_rails['gitlab_shell_ssh_port'] = 2222
pages_external_url 'http://workshop:8091'
gitlab_pages['namespace_in_path'] = true
registry_external_url 'http://workshop:5050'
registry['database']['enabled'] = false
puma['worker_processes'] = 2
```

The last line keeps the registry's index in files, where GitLab's backup includes it as it
is. The website, Pages and registry ports are the same number inside the container as
outside; numbers GitLab's own services use inside (8080, 8090, 8092, 5000, 9090 and the
others of its "package defaults") are refused.

A restore test uses the project and container `gitlab-restore-test`, the volumes
`gitlab_restore_test_config`, `_logs`, `_data`, the ports 18080 and 18022 bound to
`127.0.0.1`, and no Pages or registry.

Docker Desktop itself is set to start when you sign in to Windows.

## 4. In GitLab

| Setting | Value | Where to change it by hand |
|---------|-------|----------------------------|
| Sign-up enabled | off (unless chosen otherwise) | Admin area > Settings > General > Sign-up restrictions |
| Service Ping | off (unless chosen otherwise) | Admin area > Settings > Metrics and profiling > Usage statistics |
| An instance runner | "GitLab Setup runner on `<computer>`", runs untagged jobs | Admin area > CI/CD > Runners |

Nothing else is changed. No licence is installed; the Enterprise Edition image without a
licence has the Free features.

## 5. The runner

`C:\GitLab\runner\config.toml`:

```toml
concurrent = 4
check_interval = 0

[[runners]]
  name = "GitLab Setup runner on workshop"
  url = "http://workshop:8081"
  token = "<the runner's token>"
  executor = "docker"
  [runners.docker]
    image = "alpine:latest"
    privileged = false
    volumes = ["/cache"]
    extra_hosts = ["workshop:host-gateway"]
```

With the name `localhost`, `extra_hosts` is replaced by
`clone_url = "http://host.docker.internal"`, because inside a job's container `localhost`
is the container itself.

The file is yours to extend - more runners, other images, caches. The application rewrites
it only when GitLab's address or the token no longer match.

Windows service: `gitlab-runner`, automatic start, Local System, working directory
`C:\GitLab\runner`.

## 6. In Windows

| Thing | Value |
|-------|-------|
| Scheduled task | `GitLab Setup nightly backup`: daily at the chosen time; runs `C:\GitLab\app\GitLabSetup.exe --backup`; as you; only while you are signed in; no stored password; least privileges; started as soon as possible after a missed time; a second instance is not started |
| Service | `gitlab-runner` (above) |
| Docker Desktop | start at sign-in |

No firewall rule is created. Windows asks about Docker Desktop the first time another
device connects.

## 7. Command line

| Call | What it does |
|------|--------------|
| `GitLabSetup.exe` | The window |
| `GitLabSetup.exe --backup` | One backup without a window, then ends. Exit code 0 when the backup is on the share. Used by the scheduled task |
| `GitLabSetup.exe --runner-service <folder>` | Installs and starts or restarts the runner service for the runner in that folder, then ends. Started by the application itself through the Windows administrator prompt |
| `GitLabSetup.exe --showcase [scene]` | The window with example data; nothing is read from or changed on the computer. Scenes: `overview`, `options`, `install`, `signin`, `done`, `test`, `restore` |

## 8. Building

| Command | Result |
|---------|--------|
| `dotnet build` | Everything, without warnings |
| `dotnet test` | The tests of the Core library |
| `dotnet publish src/GitLabSetup.App -p:PublishProfile=win-x64` | A self-contained copy in `artifacts\publish` that runs without .NET installed |
