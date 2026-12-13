# Specification

What the application has to do, and how to tell that it does.

All names are examples: the computer is `workshop`, the backup folder `\\nas\backup\gitlab`.

---

## 1. Purpose

One sentence: **"If this machine dies, I install GitLab on a new machine, restore, and
carry on."** At most the work since the last nightly backup is lost.

A Windows application that

- installs a self-hosted GitLab on the computer it runs on;
- puts a complete, restorable backup on a network share every night;
- proves, on request, that a backup restores;
- restores onto the same or another computer.

The application does the work. The person types one folder, approves one plan and sets one
password.

## 2. Who it is for

Somebody who wants their own GitLab at home or in a small office, on a Windows PC they also
work at, with a NAS in the house - and who does not want to learn Docker Compose, GitLab's
backup tooling, runner registration and Task Scheduler to get there, nor rehearse a restore
by hand.

## 3. Fixed decisions

| # | Decision |
|---|----------|
| D1 | GitLab runs in Docker Desktop on the PC, from the official `gitlab/gitlab-ee` image, without a licence |
| D2 | The image is pinned to an exact version |
| D3 | GitLab does not run on the NAS; no live data is on a network share |
| D4 | GitLab Pages, the container registry and a CI runner are part of the default set-up |
| D5 | The CI runner is the official `gitlab-runner.exe` as a Windows service on the same PC, never on the NAS |
| D6 | The NAS holds backups only. The application changes nothing on the NAS |
| D7 | The repository is public: no secrets, no personal details, anywhere in it |

## 4. Requirements

### Set-up

| # | Requirement |
|---|-------------|
| S1 | Check the computer (Windows, cores, memory, disk) and say plainly when it is not enough |
| S2 | Find Docker Desktop; start it when it is not running; install it only on request |
| S3 | Ask for the backup folder and prove it can be written to with the person's Windows sign-in |
| S4 | Propose every choice; refuse choices that cannot work, with a sentence each |
| S5 | Show everything that will be changed; change nothing before an explicit approval; ask again when the plan changes |
| S6 | Install GitLab and wait until it is ready |
| S7 | Have the person replace GitLab's first password; never log or store it |
| S8 | Apply the settings of a private instance: public sign-up off, usage statistics by choice |
| S9 | Install a CI runner whose program was checked against its published fingerprint |
| S10 | Schedule a nightly backup that does not depend on a window, a network drive letter or a stored password |
| S11 | Make the first backup at once and read it back |
| S12 | End with the address, what is left to the person, every change, and the way back |
| S13 | A second run changes nothing and reports the state |

### Backup

| # | Requirement |
|---|-------------|
| B1 | A backup contains everything a restore needs: data, configuration, secrets file, SSH host keys, runner configuration, the choices |
| B2 | A backup is complete only when every file was read back from the share; an incomplete one is never offered for a restore |
| B3 | Every file has a fingerprint, checked before it is used |
| B4 | Old backups are removed only after a new one is safe, and never the newest three |
| B5 | A failed night changes nothing on the share and is visible the next time the application is opened |
| B6 | Nothing of a backup stays on the local disk |
| B7 | The share also holds a runnable copy of the application and a note for the person |

### Restore test

| # | Requirement |
|---|-------------|
| T1 | Restore a chosen backup into a second GitLab that shares nothing with the real one |
| T2 | The second GitLab is reachable from this computer only |
| T3 | Check that every encrypted value can be read and that the counts match what the backup recorded |
| T4 | Remove the copy after a passed test; leave it for inspection after a failed one |
| T5 | The real GitLab is not stopped, changed or queried |

### Restore

| # | Requirement |
|---|-------------|
| R1 | Work on a computer that has nothing but Windows and access to the share |
| R2 | Install exactly the version the backup was made with |
| R3 | Put the secrets in place before GitLab first starts |
| R4 | Replace an existing GitLab only after a separate, explicit confirmation |
| R5 | Bring the runner and the nightly backup back |
| R6 | Follow the new computer's name when the old computer's name was the address; keep any other name |
| R7 | A second run of the same restore changes nothing |

### Test project

| # | Requirement |
|---|-------------|
| P1 | Create a project whose pipeline uses the runner, an encrypted CI/CD variable, the NuGet and the generic package registry, the container registry, Pages and releases |
| P2 | Wait for the pipeline; name the job that failed and the part of GitLab it stands for |
| P3 | Check from outside the pipeline that the package, the download, the image, the release and the site of this pipeline exist |
| P4 | A second run creates nothing twice; a project of the same name that is not the application's is not touched |
| P5 | Remove the project again on request, and only the application's own |
| P6 | The value of the variable is made up inside GitLab and never reaches the application |

### Everywhere

| # | Requirement |
|---|-------------|
| X1 | Every step explains what it does and why, and every failure says what to do next |
| X2 | Every step can be stopped and run again |
| X3 | No secret in the log, the settings, the window's activity list, or on a command line |
| X4 | Nothing the person types is ever executed |
| X5 | The application runs without administrator rights; the one action that needs them shows the Windows prompt |
| X6 | No telemetry |

## 5. Not in this version

- Upgrading GitLab from inside the application
- Creating the share or accounts on the NAS; an off-site copy
- HTTPS
- Outgoing e-mail
- An installer
- More than one GitLab per computer; other container runtimes; other operating systems

## 6. Acceptance

**Automated** - `dotnet build` without warnings, `dotnet test` green, including for each
job: a whole run against the stand-in world; a second run that changes nothing; no secret
of the run in the log, the settings, the window or the local disk outside the runner's
configuration; and the guard that reads the repository.

**For real, on a Windows 11 PC with a NAS share:**

| # | Check |
|---|-------|
| A1 | The set-up runs to the end; GitLab opens in the browser; the first password was replaced |
| A2 | A project can be created, cloned and pushed to, over HTTP and over SSH |
| A3 | A pipeline runs on the runner; a CI variable is readable in it |
| A4 | A Pages site is published and opens |
| A5 | An image can be pushed to the registry |
| A6 | **Back up now** puts a complete backup on the share |
| A7 | **Test a restore** passes with that backup |
| A8 | The nightly task ran by itself once |
| A9 | A second run of the set-up changes nothing |
| A10 | The log of all of the above contains no secret |
| A11 | **Try it with a test project** passes; **Remove the test project** removes it |

A3, A4 and A5 are what the test project's pipeline does; a passed A11 shows them.

The state of these checks is recorded in [Tasks](TASKS.md).
