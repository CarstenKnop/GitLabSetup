# Tech sheet

The facts on one page.

## Product

| | |
|---|---|
| Name | GitLab Setup |
| Purpose | Self-hosted GitLab on a Windows PC, in Docker Desktop, with a nightly backup on a network share and a tested restore |
| Kind | Windows desktop application: an overview and four guided jobs |
| Version | 1.0.0 |
| Licence | MIT |
| Author | Carsten Knop |

## Platform

| | |
|---|---|
| Runs on | Windows 10 (22H2) and 11, 64-bit |
| Runtime | .NET 10; the published copy brings its own |
| Language | C# 14, nullable reference types on |
| User interface | WPF, MVVM |
| Build | .NET SDK 10, `dotnet build`, solution file `GitLabSetup.slnx` |
| Tests | `dotnet test`, Microsoft.Testing.Platform |
| Publish | `dotnet publish src/GitLabSetup.App -p:PublishProfile=win-x64` - self-contained, `artifacts\publish` |

## Packages

| Package | Version | Used for |
|---------|---------|----------|
| CommunityToolkit.Mvvm | 8.4.2 | Observable properties and commands |
| Microsoft.Extensions.DependencyInjection | 10.0.12 | Wiring the application together |
| Serilog, Serilog.Sinks.File, Serilog.Sinks.Debug | 4.4.0, 7.0.0, 3.0.0 | The diagnostic log |
| xunit.v3 | 4.0.1 | Tests |

The Core library has no package references.

## What it drives

| Program | How | For |
|---------|-----|-----|
| `docker` (Docker Desktop, Linux containers) | Command line, argument lists | Image, container, volumes, commands inside the container |
| GitLab Omnibus image `gitlab/gitlab-ee:<X.Y.Z>-ee.0` | `docker exec`: `gitlab-backup`, `gitlab-ctl`, `gitlab-rake`, `gitlab-rails runner` | Backup, restore, checks, settings, the runner's registration |
| `gitlab-runner.exe` (official, Windows amd64) | Download, then `install` / `start` / `restart` with administrator rights | CI runner as a Windows service |
| `schtasks.exe`, PowerShell `Export-ScheduledTask` | Command line | The nightly task |
| `sc.exe` | Command line | State of the runner service |
| `winget` | Command line, only on request | Installing Docker Desktop |

## Network

| To | Why | When |
|----|-----|------|
| `hub.docker.com` | List of GitLab versions | Step "Address and options" |
| Docker Hub registry | The GitLab image, job images | By Docker |
| `gitlab.com` | List of runner releases | Step "CI runner" |
| `s3.dualstack.us-east-1.amazonaws.com` (the bucket `gitlab-runner-downloads`) | Runner program and its fingerprints | Step "CI runner" |
| GitLab's own address | Does it answer | Last step |

## Defaults

| | |
|---|---|
| Installation folder | `C:\GitLab` |
| Application data | `%LOCALAPPDATA%\GitLabSetup` |
| Web / SSH / Pages / registry port | 8081 / 2222 / 8091 / 5050 |
| Web processes | 2 (`puma['worker_processes']`); 0 lets GitLab decide |
| Restore test ports | 18080 / 18022, this computer only |
| Restore test memory | about 6 GB free in Docker; two web processes, no monitoring |
| Backup time | 02:00 local time |
| Days to keep | 14; the newest three always |
| Runner | Docker executor, 4 jobs at once, default image `alpine:latest`, not privileged |
| Wait for Docker Desktop | 5 minutes |
| Wait for GitLab to become ready | 30 minutes |
| Backup run, at most | 6 hours |

## Minimum computer

| | Refused below | Warned below |
|---|---|---|
| Windows build | 19045 | - |
| Processor cores | 4 | 8 |
| Memory | about 8 GB | about 16 GB |
| Free disk space | 25 GB | 60 GB |

## Code

| | |
|---|---|
| `GitLabSetup.Core` | about 6,200 lines |
| `GitLabSetup.App` | about 4,900 lines of C# and XAML |
| Tests | more than 330, all offline, a few seconds |

## Limits

HTTP only. GitLab runs while the person is signed in. No in-application GitLab upgrade.
Nothing is configured on the NAS. One GitLab per computer. English only. See the
[README](../README.md#limits).
