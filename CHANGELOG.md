# Changelog

All notable changes to this project are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-10

First version.

### Added

- An overview that shows the real state of GitLab, Docker Desktop, the CI runner, the
  nightly task, the backups on the share and the last restore test, and offers the jobs.
- **Set up GitLab on this computer**, in ten steps:
  1. **This computer** - Windows build, cores, memory, free disk space.
  2. **Docker Desktop** - found, running Linux containers, started when needed, installed
     through winget on request, set to start at sign-in.
  3. **Backup location** - the folder is opened and written to with the person's own
     Windows sign-in.
  4. **Address and options** - name, ports, GitLab Pages, container registry, CI runner,
     backup time, days to keep, GitLab version looked up at Docker Hub and pinned; the list
     of changes and an explicit start.
  5. **Install GitLab** - Compose file, image, container, wait until ready.
  6. **First sign-in** - GitLab's first password shown once; waits until it was replaced.
  7. **Instance settings** - public sign-up off, usage statistics by choice.
  8. **CI runner** - the official `gitlab-runner.exe`, checked against its published
     fingerprint, registered as an instance runner with the Docker executor, installed as
     a Windows service through one administrator prompt.
  9. **Nightly backup** - a local copy of the application, a scheduled task without a
     stored password, the first backup, read back from the share.
  10. **Check and finish** - the address answers; reminders, every change, the way back.
- **Back up now** and the nightly run: GitLab's data archive, the configuration with the
  secrets file and SSH host keys, the runner's configuration, the Compose file and a
  manifest with a fingerprint of every file; read-back; retention that never removes the
  newest three backups; a copy of the application and a note on the share.
- **Test a restore**: a backup is restored into a throw-away GitLab that shares no
  container, volume or port with the real one and listens on this computer only; encrypted
  values and counts are checked; the copy is removed.
- **Restore onto this computer**: the exact version of the backup, secrets in place before
  the first start, data, checks, runner, nightly backup; a separate confirmation before an
  existing GitLab is replaced; the new computer's name takes the old one's place.
- **Try it with a test project**: a small project - a WPF application, a library, tests, a
  website - is created in GitLab and its pipeline run: tests, an encrypted CI/CD variable,
  a NuGet package, a build that fetches it again, a container image, a Pages site and a
  release. The application waits for the pipeline, names the part of GitLab behind a job
  that fails, and checks from outside that every result is there. **Remove the test
  project** deletes it again; a project that is not the application's own is never touched.
- Every step checks before it changes and reads back afterwards, so every job can be
  stopped and repeated, and a second run of the set-up is a health check.
- A diagnostic log in the window and in a daily file, with secrets removed by value and by
  shape before anything is written.
- Showcase mode (`--showcase`) with example data for screenshots.
- More than 370 offline tests, including whole runs of every job against a stand-in for
  Docker, GitLab, the share and Windows; "a second run changes nothing"; "no secret reaches
  the log, the settings or the window"; and a guard that scans the repository for secrets
  and personal details.

### Checked against GitLab's documentation

- Pages listens on 8091, not 8090, which the Pages service uses inside the container;
  ports that GitLab's own services use inside the container are refused.
- The registry keeps its index in files, so that the backup includes it without
  credentials of its own.
- The check of encrypted values is read from its sum line and through colour codes; no
  readable result is an error, not a pass.
- The database's statistics are refreshed after a restore.
- The runner is downloaded from the address GitLab's instructions give.

### Found in the first real run

- A new container is called "healthy" by Docker before GitLab has configured itself; the
  application now asks GitLab's website itself before it goes on.
- GitLab's own code may not read the file with the first password; the application reads
  it as root and hands it over through the command's input.

- A later run of the set-up said the runner was out of touch although it had just run
  pipelines: an idle runner's last contact is not refreshed every few seconds. The
  application now asks GitLab whether it counts the runner as online.
- The website's port is 8081 unless chosen otherwise: 80 is often wanted by another web
  server on the same computer.
- A set-up that stopped before its first backup is offered as "Continue the set-up", first
  on the overview, instead of "Check the set-up".
- The test project showed on the real instance: the runner created through GitLab's
  service class takes jobs; a job reaches GitLab by the computer's name; NuGet and generic
  packages, an image pushed over HTTP, a Pages site on GitLab's name and port 8091, and a
  release all work.
- The first restore test ran the computer out of memory. A GitLab sizes itself to the
  computer's processors - thirteen web processes, 12.8 GB in all, on 32 cores - and the
  test copy did the same beside the real one, in a Docker that had 15.5 GB. Docker stopped
  answering, and the step failed on a question that normally takes a moment. Since then:
  - the test copy is started with GitLab's settings for little memory - two web
    processes, five background threads, no monitoring, no agent server;
  - before it is started, the application asks Docker how much memory the running
    containers use, and starts nothing where less than 6 GB are left;
  - while it waits for a GitLab, a Docker that does not answer in time is asked again;
  - a program that does not answer in time is explained in a sentence, and failures the
    application knows are logged with their message instead of a stack trace.
- **Web processes** is a choice of its own in "Address and options". A new set-up
  proposes 2; a GitLab installed before keeps deciding for itself until the number is
  changed, and is then created again from the same data. On the computer where the
  memory ran out, two web processes took GitLab from 11.2 GB to 5.6 GB.
- GitLab's restore program prints a line for every statement of the database - about
  50,000 for an almost empty GitLab. They are no longer written to the log; the lines that
  say what was restored are. The lines "ERROR: must be owner of extension ...", which
  GitLab's documentation lists as expected, are counted and explained; any other error
  line is shown as a warning.
- The next restore test failed after 30 minutes: the test copy had been given GitLab's
  single mode for the web server (`puma['worker_processes'] = 0`), which GitLab's
  documentation calls an experiment. In GitLab 19.6 it could not load ("Can't reinstall
  subscriptions") and was started again and again, 40 times, while the application went
  on waiting. The test copy now runs two web processes, the least GitLab asks for. And
  while it waits for a GitLab, the application reads the container's log after five
  minutes: a web server that failed to load three times is reported with GitLab's own
  words, instead of half an hour of waiting and "it may simply need longer".
- GitLab's own check answers "no" to the question about orphaned records when all is
  well. The application showed that line as a problem; it no longer does.
- While it waits for a restart, the application no longer calls it "a first start".
- With Docker Desktop not running, the overview said that GitLab was not set up yet and
  offered a new set-up. A GitLab that is switched off now counts as the one that was set
  up here, and the overview offers "Check the set-up", which starts Docker and GitLab.
- GitLab asks an administrator "Create your first project" and "Set up your profile" at
  every sign-in until a group exists, and a sign-in page opened before a restart is
  refused with 422. Neither is the application's to change; the troubleshooting guide
  explains both, and what the profile page sends to GitLab Inc.
- "Restore onto this computer" ran from the window over the live GitLab: a project removed
  after the backup came back with its Pages site, in 16 minutes, without a new
  administrator prompt for the runner.

### Known limits

- Plain HTTP only.
- GitLab runs while the person is signed in to Windows.
- GitLab upgrades are done by hand.
