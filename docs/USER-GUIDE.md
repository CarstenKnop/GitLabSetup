# User guide

Everything the application does, job by job, and what is left to you.

- [Before you start](#before-you-start)
- [The overview](#the-overview)
- [Set up GitLab on this computer](#set-up-gitlab-on-this-computer)
- [Back up now](#back-up-now)
- [Test a restore](#test-a-restore)
- [Restore onto this computer](#restore-onto-this-computer)
- [Try it with a test project](#try-it-with-a-test-project)
- [Remove the test project](#remove-the-test-project)
- [Living with it](#living-with-it)
- [Upgrading GitLab](#upgrading-gitlab)
- [Undoing everything](#undoing-everything)

All names in this guide are examples: the computer is called `workshop`, the backup folder
is `\\nas\backup\gitlab`.

---

## Before you start

**On the NAS** - once, by hand. The application never changes anything on the NAS.

1. Create a shared folder for backups, or pick one you have. On a Synology NAS:
   *Control Panel > Shared Folder > Create*.
2. Give the account you use from Windows read and write permission for it. An account that
   is used for nothing else is best.
3. Create a folder for GitLab inside it, for example `gitlab`.
4. On the Windows PC, open `\\nas\backup` in File Explorer, sign in, and tick
   **Remember my credentials**. The nightly backup runs without a window and cannot ask.

**On the PC**

- Make sure nobody else needs ports 8081, 2222, 8091 and 5050. If one is taken, the
  application proposes another.
- Decide how you want to reach GitLab. The proposal is the computer's own name
  (`http://workshop:8081`), which works from every device on your network that can look that
  name up. `localhost` works from this computer only.

## The overview

The application opens on a page that shows how things stand **right now**. Nothing on it is
remembered from an earlier run; every line was looked at a moment ago.

| Line | What it tells you |
|------|-------------------|
| GitLab | Whether the container exists, runs and is healthy; its version and address |
| Docker Desktop | Whether Docker is installed and its engine is running |
| CI runner | Whether the Windows service is installed and running |
| Nightly backup | Whether the scheduled task exists and at what time it starts |
| Backups on the NAS | How many complete backups are on the share and how old the newest is |
| Restore test | When a restore was last tested, with which backup, and how it ended |
| Test project | Only while the test project is in GitLab: when its pipeline last passed |

Beside it are the jobs. **Look again** reads everything afresh.

A newest backup older than a day and a half, a failed nightly run, a stopped service or a
restore test that never happened are shown in amber or red, with what to do.

## Set up GitLab on this computer

Ten steps. Each one explains itself in the window; this is the same in one place.

### 1. This computer

Reads the Windows build, the number of processor cores, the installed memory and the free
space on the disk GitLab goes to. Less than 4 cores, 8 GB of memory or 25 GB of disk stops
the set-up; less than 8 cores, 16 GB of memory or 60 GB of disk is a warning you can live
with - those are GitLab's own baselines, meant for more people than a household has.

### 2. Docker Desktop

Looks for the `docker` program and asks whether its engine is running.

- **Not installed:** the step stops and offers to install Docker Desktop through winget.
  Nothing is installed until you press the button. You can also install it yourself from
  docker.com and press **Check again**. After an installation the application usually has
  to be closed and opened once, because Windows tells running programs about new programs
  only at their start.
- **Installed, not running:** the application starts Docker Desktop and waits up to five
  minutes. The very first time, Docker Desktop shows its terms in its own window - accept
  them there.
- **Running Windows containers:** GitLab needs Linux containers. Right-click the Docker icon
  near the clock and choose *Switch to Linux containers*.

The step also makes sure Docker Desktop starts when you sign in to Windows, because GitLab
can only run while Docker does.

### 3. Backup location

Type the folder, for example `\\nas\backup\gitlab`. The application opens it, writes a small
file, reads it back and deletes it - with your own Windows sign-in, exactly as the nightly
task will. If the folder already holds backups, it says how many and how old.

A folder on the same disk as GitLab is accepted with a warning: it protects against a
mistake, not against a dead disk.

### 4. Address and options

Everything that decides what your GitLab looks like, proposed for you:

| Choice | Proposal | Notes |
|--------|----------|-------|
| Name | The computer's name | What people and Git type. Letters, digits, dots, hyphens |
| GitLab version | The newest release | Looked up at Docker Hub, then pinned. Never "latest" |
| Web port | 8081 | Part of the address: `http://workshop:8081`. With 80 the address needs no number, but another web server may want that port |
| SSH port | 2222 | For Git over SSH. Not 22, which Windows may use itself |
| GitLab Pages | On, port 8091 | Sites appear below `http://workshop:8091/`. Some numbers are refused because GitLab uses them inside its container |
| Container registry | On, port 5050 | For Docker images built by your pipelines |
| Web processes | 2 | How many processes serve the website, about 1 GB of memory each. 2 is enough for a household and the least GitLab works with. With 0 GitLab decides and starts one for every processor - ten and more on a large computer |
| CI runner | On | A Windows service on this computer that runs pipelines |
| Backup time | 02:00 | A missed night is caught up on at the next sign-in |
| Days to keep | 14 | The newest three backups are always kept |
| Public sign-up | Off | Only you create accounts |
| Usage statistics | Off | GitLab's "Service Ping" to GitLab Inc. |

Below the choices is **the plan**: every change the set-up will make. Nothing has been
changed up to here. Press **Start the setup** to approve exactly this plan. If you change a
choice afterwards - now or in a later run - the application shows the plan again and waits.

To change a choice of a GitLab that is already set up - the number of web processes, a
port - start **Check the set-up**, open step 4, change it and press **Apply these
choices**. GitLab is then created again from the same data and is away for a few minutes
while it starts.

### 5. Install GitLab

Writes a Docker Compose file to `C:\GitLab\compose`, downloads the image (about 2 GB),
creates the container and waits until GitLab reports itself healthy. The first start takes
5 to 15 minutes: GitLab creates its database and its secrets.

### 6. First sign-in

GitLab makes up a password for the administrator `root`. The application reads it out of
the container and shows it **once**.

1. Press **Open GitLab in the browser**.
2. Sign in as `root` with the password shown.
3. Click your avatar, then *Edit profile > Password*, and set a password of your own. Use a
   password manager.
4. Come back and press **Continue**.

The application checks with GitLab that the first password no longer works, then forgets
it. It never sees yours.

### 7. Instance settings

Switches public sign-up off and usage statistics as chosen in step 4. This step can be
skipped; both settings are under *Admin area > Settings* in GitLab.

### 8. CI runner

Downloads the official `gitlab-runner.exe` in the version that belongs to your GitLab,
compares it with the fingerprint GitLab publishes, creates a runner for the whole instance
inside GitLab, writes the runner's configuration, and installs it as the Windows service
`gitlab-runner`.

Installing a service needs administrator rights. **Windows asks once** - the prompt names
GitLab Setup. Answer **Yes**. If you answer No, nothing is changed and **Try again** asks
again.

Pipelines run in Linux containers in the same Docker Desktop, four at a time at most. A job
that names no image gets `alpine:latest`.

### 9. Nightly backup

Copies the application to `C:\GitLab\app`, so the scheduled task does not depend on where
you started it from. Creates the task **GitLab Setup nightly backup** in Windows Task
Scheduler: every day at the chosen time, as you, only while you are signed in, without a
stored password. Then it makes the first backup right away and reads it back from the
share. See [Back up now](#back-up-now) for what a backup is.

### 10. Check and finish

Opens GitLab's address from this computer the way a browser would. Then it shows:

- the address, with buttons to open and copy it;
- the addresses for Git over SSH, Pages and the registry;
- **Please note** - the few things that are left to you (below);
- **What this run changed**, each with how to undo it.

**What is left to you**

- **Copy the backup folder somewhere else as well.** After the set-up your work exists in
  two places: this computer and the NAS, usually in the same building. On a Synology NAS,
  Hyper Backup can send the folder to a second NAS or to a cloud store - encrypted, because
  of what the folder holds.
- **Create an account of your own** for daily work (*Admin area > Users*) and keep `root`
  for administration.
- **Windows Firewall** asks the first time another device connects to Docker Desktop.
  Allow it for private networks.
- **The registry speaks plain HTTP.** A computer that pushes images to it has to list
  `workshop:5050` under `insecure-registries` in its Docker settings.

## Back up now

One step, the same code the nightly task runs:

1. GitLab writes its own backup archive: repositories, database, uploads, CI artifacts,
   Pages, registry images.
2. The application adds what GitLab's archive deliberately leaves out: the folder
   `/etc/gitlab` with `gitlab-secrets.json`, `gitlab.rb` and the SSH host keys. **Without
   the secrets file a restored GitLab cannot read CI variables, two-factor secrets or
   tokens.**
3. It adds the runner's configuration and the Compose file, counts projects, users and CI
   variables, and writes `manifest.json` with a SHA-256 fingerprint of every file.
4. Everything is copied into a new folder `backups\<date>-<time>` on the share and every
   size is read back. The manifest is written last: a folder without one is a backup that
   never finished and is never offered for a restore.
5. Only now are old backups removed: complete ones older than the days to keep, but never
   the newest three; unfinished ones after a day.
6. The share also gets a current copy of the application (`app\`) and the note
   `READ-ME-FIRST.txt`.

GitLab stays usable during a backup. Nothing of the backup stays on the local disk.

If a nightly run fails - the NAS was off, the share was full - the older backups are left
alone, the failure is noted, and the overview shows it the next time you open the
application.

## Test a restore

The only proof that a backup is worth anything. Takes 10 to 20 minutes and can be repeated
at any time.

1. Choose a backup - the newest is proposed - and press **Start the test**.
2. The application looks at how much memory Docker has free - the copy needs about 6 GB -
   and creates a second GitLab, `gitlab-restore-test`, with empty volumes of its own, on
   ports 18080 and 18022, reachable from this computer only, without Pages and registry,
   and set to use little memory: two web processes, no monitoring. The saved
   configuration and secrets are put in place before it starts.
3. Every file fetched from the share is compared with its fingerprint in the manifest.
4. The data is restored with GitLab's own restore tool.
5. The check: GitLab is asked whether it can decrypt everything it stores encrypted, the
   numbers of projects, users and CI variables are compared with what the backup recorded,
   and GitLab's own self-check runs.
6. The test copy and its volumes are removed.

The real GitLab is not stopped, not changed and not asked anything during the test.

If the check fails, the test copy is **left running** at `http://localhost:18080` so that
you can look, and the next test removes it first. The result of the last test is shown on
the overview.

## Restore onto this computer

For a new computer, a reinstalled Windows, or going back to an earlier state.

**On a new computer** open the backup folder in File Explorer and start
`app\GitLabSetup.exe` - the copy the last backup put there.

1. **This computer** and **Docker Desktop** - as in the set-up. Docker Desktop is installed
   if you ask for it.
2. **Backup location** - type the folder. It has to hold at least one complete backup.
3. **What will be restored** - the newest backup is proposed; choose an older one if you
   need to. The page shows what the backup holds and what the restore will do.
   - *The name.* If GitLab answered to the old computer's name, the new computer's name is
     proposed. If it answered to a name of its own (`gitlab.example.com`), that is kept.
     You can type another.
   - *A GitLab is already here.* Then the restore **removes it, with everything in it**.
     That needs a tick of its own in addition to **Start the restore**.
4. **Install GitLab** - the exact version the backup was made with. The saved configuration
   and secrets are put into the configuration volume first, so GitLab never invents secrets
   that do not fit the data.
5. **Restore the data** and **Check the result** - as in the test.
6. **CI runner** - a runner for this computer is registered and installed (one Windows
   prompt). The old computer's runner stays listed in GitLab as offline; delete it under
   *Admin area > CI/CD > Runners*.
7. **Nightly backup** - the task is created again and a fresh backup is made.

You sign in with the password you had. Clones on other computers keep working if the name
stayed the same; otherwise change their remote with `git remote set-url`.

A backup that this GitLab was already restored from is not restored a second time over the
work you have done since. To go back to it anyway, restore a different backup first, or
remove GitLab ([Undoing everything](#undoing-everything)) and restore.

## Try it with a test project

Shows that the parts of GitLab the set-up switched on really work, by using them. Takes
about ten minutes the first time, less afterwards, and can be repeated at any time.

1. **Create the test project.** The application creates the project `gitlab-setup-test`
   under the administrator `root`, private, with one CI/CD variable, `DEMO_SECRET`, whose
   value GitLab makes up, and puts fourteen small files in: a Windows application
   (`DemoApp`), a library it uses (`Demo.Greeter`), tests, a one-page website and the
   pipeline file. If the project is already there, only files that differ are put right.
2. **Run the pipeline.** The runner on this computer takes the jobs. Each uses one part of
   GitLab:

   | Job | What it does | What it shows |
   |-----|--------------|---------------|
   | `tests` | Runs the library's tests | The runner takes jobs, reaches GitLab and runs them in Docker |
   | `variable` | Reads `DEMO_SECRET` | Jobs can read a CI/CD variable that GitLab keeps encrypted |
   | `library` | Packs the library and pushes it | The NuGet package registry accepts a package |
   | `app` | Builds the application with the library *from the registry* and uploads it as a zip file | A build can fetch a package again; the registry accepts a download |
   | `container` | Builds an image of the website and pushes it | The container registry accepts an image |
   | `pages` | Publishes the website | GitLab Pages works |
   | `release` | Creates the release `v1.0.<number>` with the zip file as its download | The Releases page works |

   A job that fails names the part that does not work; the end of its log is in the
   diagnostic log. **Try again** starts a new pipeline.
3. **Check the results.** The application asks GitLab for the package, the download, the
   image and the release of this very pipeline, and opens the published site from this
   computer to read the version on it and the note that the variable could be read.

Afterwards the project is yours to look at: **Open the project in the browser**, its
releases and its site. It is an ordinary project - read its files, change something, push,
and watch the pipeline publish version `1.0.<next number>`.

Running the job again creates nothing twice: it compares the files and runs the pipeline
once more. A project named `gitlab-setup-test` that the application did not create - it
knows its own by the first words of the description - is left alone, and the job says so.

The project is part of every backup made while it exists. That makes it a good companion
for **Test a restore**: the restored copy must contain it.

## Remove the test project

Offered on the overview while the test project is in GitLab. Deletes the project with its
repository, packages, container image, releases and Pages site. Nothing else in GitLab is
touched, and a project without the application's mark is never deleted. Backups made
earlier still contain the project.

## Living with it

- **GitLab runs while you are signed in.** Lock the screen instead of signing out if others
  should reach it. After a restart it is back a few minutes after you sign in.
- **Open the application now and then.** The overview is the health check. **Check the
  set-up** runs through all ten steps again, repairs what is missing or stopped and is also
  the way to change a choice: another backup time, another port, Pages off.
- **Test a restore** after the set-up and every few months, and after every GitLab upgrade.
- **Try it with a test project** after the set-up, after a restore onto a new computer and
  after every GitLab upgrade.
- **Disk space.** Each backup is a full copy. Fourteen days of a 3 GB GitLab are 42 GB on
  the NAS.
- **The log** is in `%LOCALAPPDATA%\GitLabSetup\logs`, one file per day, fourteen days. The
  nightly runs write there too.

## Upgrading GitLab

Not done by the application in this version. By hand:

1. Read GitLab's [upgrade paths](https://docs.gitlab.com/update/upgrade_paths/). Major
   versions cannot be skipped, and some versions are required stops.
2. **Back up now**, and wait for it to finish.
3. In `C:\GitLab\compose\docker-compose.yml` change the version in the line `image:`.
4. In a terminal:
   `docker compose -p gitlab -f C:\GitLab\compose\docker-compose.yml up -d`
5. Wait until GitLab is healthy. Open the application and run **Check the set-up**: it
   notices the new version and keeps it.
6. **Back up now** again - a restore needs a backup made with the version it restores
   into - and **Test a restore**.
7. The runner is not upgraded for you. A runner one minor version behind keeps working. To
   bring it up to date: in a terminal opened as administrator run
   `C:\GitLab\runner\gitlab-runner.exe stop`, delete `C:\GitLab\runner\gitlab-runner.exe`,
   and run **Check the set-up** - it downloads the version that belongs to your GitLab and
   starts the service again.

## Undoing everything

In this order. The last step of the set-up shows the same list with your paths.

1. **The nightly task.** Task Scheduler > Task Scheduler Library > right-click
   *GitLab Setup nightly backup* > Delete.
2. **The runner.** In a terminal opened as administrator:
   `C:\GitLab\runner\gitlab-runner.exe stop`, then
   `C:\GitLab\runner\gitlab-runner.exe uninstall`.
3. **GitLab.** `docker compose -p gitlab -f C:\GitLab\compose\docker-compose.yml down`
   removes the container and keeps the data. With `-v` at the end the data - every
   repository - is deleted as well. Be sure of your backup first.
4. **The folder** `C:\GitLab` and the folder `%LOCALAPPDATA%\GitLabSetup`.
5. **The image**, to get the disk space back: `docker image rm` with the name shown by
   `docker image ls`.
6. **Docker Desktop**, if you installed it only for this: Windows Settings > Apps.
7. **The backups** on the share are untouched by all of this. Delete the folder when you
   are sure, and remember what it holds.
