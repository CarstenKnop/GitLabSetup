# Security

What the application handles, where it ends up, and what that means for you.

---

## 1. In one paragraph

GitLab Setup runs as you, on your computer, and drives programs that are already trusted
there: Docker, Windows Task Scheduler, the GitLab container. It stores no secret of its
own and never asks for a password. The secrets that exist - GitLab's secrets file, the
runner's token, GitLab's first password - are created by GitLab, and the application moves
them only between the places they have to be: the container, the runner's configuration,
and the backup folder. **The backup folder is therefore as sensitive as GitLab itself.**

## 2. What is a secret here

| Secret | Created by | Where it lives | Seen by the application |
|--------|-----------|----------------|-------------------------|
| `gitlab-secrets.json` - the keys GitLab encrypts CI variables, two-factor secrets and tokens with | GitLab, at first start | The Docker volume `gitlab_config`; inside `gitlab-config.tar` in every backup | As bytes in an archive it copies. Never read, parsed, shown or logged |
| SSH host keys of GitLab | GitLab | Same volume, same archive | Same |
| First password of `root` | GitLab | A file in the container that GitLab deletes after 24 hours | Read once to show it to you in the window. Registered for redaction, never logged, never saved, forgotten when you have changed it |
| Your own `root` password | You, in the browser | GitLab's database | Never |
| Runner authentication token | GitLab, when the runner is created | `C:\GitLab\runner\config.toml`; `runner-config.toml` in every backup | Passed from GitLab to the file. Registered for redaction, never logged, never saved in the settings |
| `DEMO_SECRET`, the CI/CD variable of the test project | GitLab, from random bytes, when the test project is created | GitLab's database, encrypted and masked | Never. The value is made up and stored inside GitLab; the application only learns from the published site whether a job could read it |
| Sign-in for the NAS share | You, in Windows | Windows Credential Manager | Never. The share is opened as you |
| Everything in your repositories | You | Docker volume `gitlab_data`; the data archive in every backup | As bytes in an archive it copies |

## 3. What the application keeps

**`%LOCALAPPDATA%\GitLabSetup\settings.json`** - the backup folder, the name and ports,
which features are on, the backup time, the days to keep, the versions. There is no field
for a password or a token, and a test checks that none of the secrets above ever reaches
this file.

**`%LOCALAPPDATA%\GitLabSetup\last-backup.json`** and **`last-restore-test.json`** - when,
whether it worked, one sentence.

**`%LOCALAPPDATA%\GitLabSetup\logs`** - the diagnostic log, fourteen days.

**`C:\GitLab`** (the installation folder) - the Compose file (no secrets in it), a copy of
the application, the runner program and **the runner's `config.toml`, which holds the
runner token**. That file is readable by the users of this computer, as the runner program
leaves it. Who has it can run jobs as your runner. Remove the runner in GitLab's admin area
if the file ever leaks; a new one is created by the next **Check the set-up**.

**`C:\GitLab\staging`** exists only while a backup or restore runs. Archives pass through
it on the way between the container and the share and are deleted in every case - success,
failure or cancellation. A test checks this for each job.

## 4. The backup folder

Each backup folder on the share holds:

| File | Contents | Sensitive |
|------|----------|-----------|
| `<id>_gitlab_backup.tar` | Repositories, database, uploads, artifacts, Pages, registry | **Yes** - all your code and data. Encrypted values inside are useless without the next file |
| `gitlab-config.tar` | `/etc/gitlab`: the secrets file, `gitlab.rb`, SSH host keys | **Yes** - the keys to the file above |
| `runner-config.toml` | The runner's configuration with its token | Yes |
| `docker-compose.yml` | The description of the container | No |
| `manifest.json` | Versions, choices, counts, sizes and SHA-256 fingerprints | No secrets. Names your computer |

GitLab's own guidance is to keep the secrets file *apart* from the data backup. This
application deliberately keeps them together in one private folder, because a backup
without its secrets file cannot be restored completely, and a home set-up with the two in
different places is a set-up where one of them is missing on the day it is needed. The
price: **whoever can read that folder has everything.** So:

- Give the share to one account only, with a strong password, and do not use that account
  for anything else.
- Do not expose the share to the internet or to guests.
- **Encrypt the off-site copy.** Synology Hyper Backup offers client-side encryption; use
  it, and keep its key somewhere that is not the NAS.
- The backups are not encrypted by this application. Encrypting them would need a key that
  is not on the computer that just died - which is a password you would have to keep
  safely for years. The share's own protection, and the encrypted off-site copy, were
  judged the better trade for a home set-up.

The fingerprints in the manifest protect against damage - a failing disk, a copy cut short.
They do not protect against somebody who can write to the share: such a person can replace
the manifest as well.

## 5. Keeping secrets out of the log and the window

Three layers, each of which would be enough alone:

1. **Commands that can print a secret run silently.** Reading the first password and
   creating the runner are marked so that their output is never passed to the log.
2. **Known secrets are registered.** The moment the application holds the first password
   or a runner token, it registers the value; every line written to the log or shown in
   the window afterwards has it replaced.
3. **Shapes are masked.** Independent of what is registered, anything that looks like a
   GitLab token (`glrt-...`, `glpat-...`), a `Password:` line, a `token = "..."` line, a
   bearer header, a web token or a private key block is masked before it is written.

Secrets never travel on a command line, where other programs could read them: the
configuration archive is fed to Docker through the standard input, and the runner's token
is written to its file by the application itself.

Tests run every job from beginning to end against stand-ins for Docker, GitLab, the share
and Windows, and then search the log, the settings, everything the window showed and every
local file for the secrets of that run.

### The test project

The test project is created by a script inside the container, in the name of the
administrator, like the runner and the instance settings. No access token is created for
it and no password is needed. The project is private. Its files are fixed text that travels
inside the application - the same for everybody, readable in the repository - and reach
GitLab on the script's input, not on a command line. The scripts that change or delete
anything first check that the project's description begins with the application's mark; a
project of yours with the same name is not touched. The jobs of its pipeline run with the
job token GitLab gives every job, which ends with the job.

## 6. Nothing typed is ever executed

Programs are started with a list of arguments, never through a shell, so a name with a
space or a quote is one argument and nothing more. The values that end up inside a script
or a file - the name GitLab answers to, the runner's description, a backup's name, a task's
name, a runner version - are checked against a strict pattern first and refused otherwise.
The Compose file is never written from choices that have a problem. Tests try the obvious
injections for each.

## 7. Downloads

| What | From | Checked |
|------|------|---------|
| GitLab image | Docker Hub, `gitlab/gitlab-ee`, exact version tag | By Docker, against the registry's digests |
| Runner program | GitLab's download server, exact version | SHA-256 against the list GitLab publishes for that version; deleted and never started on a mismatch |
| Docker Desktop (only on request) | winget, the package `Docker.DockerDesktop` | By winget |
| Job images such as `alpine:latest` | Docker Hub, by the runner | By Docker |

The fingerprint list and the program come from the same server, so the check catches
damage and tampering on the way, not a compromised server. Nothing downloaded is run with
administrator rights except the runner, which is installed as a Windows service.

## 8. Administrator rights

The application runs without them. One action needs them: installing or restarting the
runner service. For that it starts a second copy of itself - the one on the local disk,
`C:\GitLab\app` - through the Windows prompt, with two fixed arguments. That copy does one
thing and ends.

**The runner service runs as Local System**, which is what the runner's own installer
does. Pipelines themselves run inside Linux containers, not on Windows - but a runner with
the Docker executor can start containers, and whoever can start containers on a computer
effectively controls Docker on it. **Only let people you trust push pipelines to this
GitLab.** Jobs are not started in privileged mode.

## 9. What the network sees

- GitLab answers on the ports you chose, on all network interfaces of the computer, in
  plain HTTP. Passwords and tokens typed into it cross your network unencrypted. That is
  acceptable on a home network you control and not beyond it. **Do not forward a port from
  the internet to this GitLab.** For access from outside use a VPN.
- Git over SSH is encrypted regardless.
- Pages sites are served on the same name as GitLab, on another port. Browsers do not
  separate cookies by port, so a script in a Pages site can act with the sign-in of
  whoever opens it. **Publish only Pages sites whose authors you trust** - on an instance
  without public sign-up those are the people you gave an account. Switch Pages off in
  step 4 if that is not the case.
- CI jobs run in containers on this computer, started by a runner that may use Docker
  Desktop. Whoever can push to a project with a pipeline can run programs here. That, too,
  is a reason to keep sign-up closed.
- The throw-away copy of a restore test listens on `127.0.0.1` only.
- The application itself connects to: Docker on this computer; `hub.docker.com` for the
  list of versions; `gitlab.com` for the list of runner releases; GitLab's download server
  for the runner. No telemetry, no update check.
- GitLab's own usage statistics ("Service Ping") are switched off unless you choose
  otherwise.

## 10. The repository

This repository contains no secret and nothing personal. Examples use `workshop`,
`\\nas\backup\gitlab` and `gitlab.example.com`. A test (`SourceTreeGuardTests`) reads every
file and fails the build on tokens, private keys, private network addresses, share paths
other than the example, user-profile paths and e-mail addresses; `.gitignore` excludes
settings, logs, archives and runner configurations in case a copy ever lands in the tree.

## 11. Reporting a problem

Please report security problems through the repository's private vulnerability reporting
rather than a public issue.
