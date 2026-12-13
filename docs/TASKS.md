# Tasks

Status of the work. `[x]` done, `[ ]` open.

## Research and design

- [x] Where GitLab runs on a Windows PC: Docker Desktop, WSL by hand, a virtual machine
- [x] GitLab in Docker: image, volumes, ports, configuration through the Compose file
- [x] Backup and restore: what GitLab's archive holds and what it leaves out
- [x] Pages, registry and runner on one computer without wildcard DNS and without HTTPS
- [x] Specification and plan
- [x] Assumptions checked against GitLab's documentation ([Research](RESEARCH.md))

## Core

- [x] Log seam with redaction; secret registry
- [x] Seam for local programs; elevated start
- [x] Files, folders, this computer
- [x] Docker command line; Docker Desktop
- [x] Versions, choices, Compose file
- [x] The GitLab inside the container: tools and scripts
- [x] Runner: download, fingerprint, configuration, service
- [x] Scheduled task
- [x] Backup run, manifest, catalogue, retention, copy of the application
- [x] Wizard engine, session, settings, jobs
- [x] Set-up: the ten steps
- [x] Back up now
- [x] Test a restore
- [x] Restore onto this computer
- [x] Try it with a test project; remove the test project
- [x] Overview

## Application

- [x] Theme, window, step templates
- [x] Overview page and the jobs
- [x] Screens for the steps that ask something
- [x] Diagnostic log in the window and in a file
- [x] Windowless modes: nightly backup, runner service helper
- [x] Showcase mode

## Tests

- [x] Stand-ins for Docker with a GitLab inside, files and a share, Windows
- [x] Whole runs of every job
- [x] A second run changes nothing - set-up and restore
- [x] No secret in the log, the settings, the window or on the local disk
- [x] Failure paths: share, Docker, ports, downloads, prompts, damaged backups
- [x] Test project: whole runs, a failing job, no runner, a green pipeline with a missing result, somebody else's project
- [x] The parts: versions, Compose file, retention, task XML, runner configuration, program output
- [x] Source-tree guard

## Documentation

- [x] README, user guide, troubleshooting
- [x] Security, configuration, architecture, tech sheet
- [x] Research, specification, plan, tasks, changelog
- [x] Screenshots from showcase mode

## Release

- [x] `dotnet build` without warnings, `dotnet test` green
- [x] Self-contained published copy
- [ ] Secret scan of files and history before the first push
- [ ] Public repository

## The real run

On a Windows 11 PC with Docker Desktop and a share on a Synology NAS. The numbers refer to
the acceptance checks in the [Specification](SPECIFICATION.md#6-acceptance).

- [x] A1 - set-up to the end, first password replaced (GitLab 19.6.3, Runner 19.6.2; two faults found and fixed on the way, see the changelog)
- [ ] A2 - create, clone and push a project over HTTP and SSH (created through the application and cloned over HTTP by the runner; a push from a person's git, and SSH, not yet)
- [x] A3 - a pipeline on the runner reads a CI variable (test project, seven jobs)
- [x] A4 - a Pages site opens (on GitLab's name, port 8091)
- [x] A5 - an image is pushed to the registry (from a job, over HTTP)
- [x] A6 - Back up now (29 MB, four files and the manifest on the share, read back)
- [x] A7 - Test a restore passes (twice: the first time it ran the computer out of memory on the way, see the changelog; again with the small test copy in 12 minutes, 1 project, 2 users, 1 CI variable, every encrypted value readable, the copy at 5.6 GB at most)
- [x] A8 - the nightly task ran by itself (two nights, 02:00, result 0, 29 MB on the share each; the first night Docker was slow to answer at first and the run waited for it)
- [x] A9 - a second run of the set-up changes nothing (twice to the end: right after a restart of the computer, where it started Docker Desktop and GitLab, and again the next night)
- [x] A10 - no secret in the log (after the set-up, the test project, two backups and the restore test: no token, no key, no secrets-file entry)
- [x] A11 - Try it with a test project and Remove the test project, from the window (Try it: passed, seven jobs, version 1.0.1 published and found; Remove: passed from the window in 3 minutes, the project and its Pages site gone, a project of the person's own left alone)
- [x] A12 - the real GitLab with two web processes: changed from the window in step 4, container created again in 6 seconds, ready again after 2.5 minutes, data and Pages site still there; 11.2 GB before (13 web processes), 5.6 GB right after the start
- [x] A14 - Restore onto this computer, over the GitLab that was there: a fresh backup, then the test project removed, then the backup restored from the window. 16 minutes; the person's group and project and the removed test project with its Pages site came back, 2 projects, 2 users, 1 CI variable, every encrypted value readable, sign-in with the old password, the runner in touch without a new administrator prompt, the nightly task in place, two web processes kept, nothing amber or red in the log, no secret in it
- [ ] A13 - Docker Desktop starts by itself after a restart of the computer. It did not: the computer was restarted, the person signed in, and Docker Desktop stayed off for eight hours until the application started it. The set-up had written the entry for the start at sign-in and reported it; Docker Desktop's own setting "Start Docker Desktop when you sign in" was off. Whether the entry was lost, never reached Windows, or was removed by Docker Desktop because of its own setting is not known yet

## Later

- [ ] Upgrade GitLab from inside the application, along the supported upgrade path
- [ ] HTTPS with a certificate for a home name
- [ ] Update the runner together with GitLab
- [ ] A reminder in the overview when no restore was tested for a long time
- [ ] An installer
