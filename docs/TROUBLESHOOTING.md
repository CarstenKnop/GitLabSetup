# Troubleshooting

What the problem messages mean and what to do. Every step can be run again with
**Try again** or **Check again**; a step whose result is in place changes nothing.

- [First: the log](#first-the-log)
- [This computer and Docker Desktop](#this-computer-and-docker-desktop)
- [Backup location](#backup-location)
- [Address and options](#address-and-options)
- [Install GitLab](#install-gitlab)
- [First sign-in and settings](#first-sign-in-and-settings)
- [CI runner](#ci-runner)
- [Nightly backup and Back up now](#nightly-backup-and-back-up-now)
- [Test a restore](#test-a-restore)
- [Restore onto this computer](#restore-onto-this-computer)
- [Using GitLab](#using-gitlab)

---

## First: the log

**Diagnostic log** at the bottom of the window shows what the application did, command by
command, with each exit code. **Open the log folder** opens
`%LOCALAPPDATA%\GitLabSetup\logs`; there is one file per day and the nightly backup writes
to the same files.

The log never contains a password, a token or a key. It does contain the name of your
computer and the path of your backup folder.

When a message ends with *"The diagnostic log has the details"*, the last lines the failed
program printed are in the log directly above the failure.

## This computer and Docker Desktop

**"GitLab cannot run on this computer as it is."**
Less than 4 processor cores (GitLab's own baseline is 8), less than about 8 GB of memory, less than 25 GB free, or a
Windows older than 10 22H2. The lines below the message say which. Memory and disk warnings
in amber do not stop the set-up.

**"Docker Desktop is not installed."**
Press the button to install it through winget, or install it from docker.com and press
**Check again**.

**"... Close this application and open it again."**
Docker was installed while the application was open. Windows tells a program where other
programs are when it starts, so a restart of the application is needed - not of the
computer, unless Docker's installer asks for one.

**"winget is not on this computer ..."**
winget is part of *App Installer* from the Microsoft Store. Install Docker Desktop from
docker.com instead.

**"Docker Desktop did not start within 5 minutes."**
- Open Docker Desktop yourself. The very first time it shows its terms and waits.
- It may ask to install or update WSL; let it, restart if asked.
- "Virtualization support not detected": switch virtualization on in the computer's
  firmware set-up (often called Intel VT-x, AMD-V or SVM).
- Preview builds of Windows occasionally break WSL. `wsl --update` in a terminal, then a
  restart, is the usual way out.

**"Switch to Linux containers ..."**
Right-click the Docker icon near the clock > *Switch to Linux containers*.

## Backup location

**"... is not a complete path."**
Type the whole path: `\\nas\backup\gitlab`, or a drive letter with a folder.

**"The folder ... cannot be opened."**
- Is the NAS on? Can File Explorer open the same path?
- Windows has no saved sign-in for the NAS. Open `\\nas\backup` in File Explorer, sign in,
  tick **Remember my credentials**. The nightly task has no window to ask in.
- A mapped drive letter (`Z:`) exists only while you are signed in and is sometimes not
  there for scheduled tasks. Prefer the form with the NAS's name, as in `\\nas\backup`.

**"... can be opened but not written to."**
The NAS account has read permission only. Give it read and write for that shared folder.

**"There is no complete backup in ..."** (restore and test)
The folder has no `backups` folder with a finished backup in it. Check that it is the
folder the set-up was given - not its parent, not `backups` itself.

## Address and options

**"The list of GitLab versions could not be fetched."**
Docker Hub did not answer. Type a version by hand in the form `19.6.1-ee.0` - the tags are
listed at hub.docker.com under `gitlab/gitlab-ee` - or try again later.

**"Port ... is already used by another program on this computer."**
Choose another number. To see who has it: `netstat -ano | findstr :8081`, then look the last
number up in Task Manager > Details. Port 80, if you choose it, is often taken by IIS or another web server.

**"Port ... is one that GitLab uses for itself inside its container."**
The website, Pages and the registry are served inside the container on the same number as
outside, and GitLab's own services already listen there on a number of ports - 8080, 8090,
8092, 5000 and 9090 among them. Take the proposal, or a number nobody uses, such as 8929.
The SSH port is free of this rule.

**"The name may contain letters, digits, dots and hyphens only ..."**
No spaces, no `http://`, no underscores.

**The step asks me to press "Start the setup" again.**
Something in the plan changed since you approved it - by you, or because a port that was
free is now taken. Read the plan and approve it again.

## Install GitLab

**"The image ... could not be downloaded."**
No internet connection, Docker Hub's download limit for anonymous users (wait an hour), or
a version that does not exist. The log has Docker's own message.

**"Docker could not start the GitLab container ... a port that another program took in the
meantime."**
Go back to step 4, choose another port, approve the plan again.

**"The GitLab container does not stay running."**
The last lines of the container's log are in the diagnostic log. The usual causes:
- Too little memory for Docker. Docker Desktop > Settings > Resources (or the file
  `.wslconfig` in your user folder) - GitLab needs 4 GB for itself.
- A full disk.

**"GitLab did not become ready within 30 minutes."**
On a slow disk the first start can take longer. Press **Check again** - the step only
looks; it does not start over. `docker logs gitlab --tail 50` shows what GitLab is doing.

## First sign-in and settings

**The password shown is not accepted.**
Sign in as `root`, not with an e-mail address. Copy the password with the button; it has no
spaces. If it was changed earlier, the step says so and moves on.

**I closed the window before changing the password.**
Start the set-up again. As long as the first password is valid the step shows it again.
GitLab deletes the file that holds it at its first reconfiguration after 24 hours; after
that, reset the password with
`docker exec -it gitlab gitlab-rake "gitlab:password:reset[root]"`.

**"GitLab did not answer the question ..."**
GitLab was still starting, or busy. Wait a minute and press **Try again**.

**Signing in shows "422: The change you requested was rejected".**
The sign-in page in the browser is older than the session GitLab knows, usually because it
was opened before GitLab was last started. GitLab's log says "Can't verify CSRF token
authenticity". Reload the sign-in page, then sign in.

**After every sign-in GitLab asks "Create your first project" and "Set up your profile".**
GitLab sends an administrator to these two pages at every sign-in for as long as it holds
no group; **Skip** stores nothing, so they come back. Create one group and they stop: fill
in the first page once (it makes a private group and project), or press **Skip** and use
*New group*. On the profile page, **Continue** with "I agree that GitLab can contact me by
email" ticked sends your name, e-mail, organization and country to GitLab Inc.; leave the
box empty, or press **Skip**, to keep them on this computer.

## CI runner

**"Windows asked for administrator rights and the answer was No."**
Nothing was changed. Press **Try again** and answer Yes. If you are not an administrator
of this computer, Windows asks for an administrator's password instead.

**"The downloaded runner program does not match the fingerprint GitLab publishes for it."**
The file was deleted and never started. Usually a download cut short - try again. If it
repeats, something between you and the download server changes files; do not work around it.

**"The runner service is running, but GitLab has not heard from it."**
The runner asks GitLab for work every few seconds. If GitLab never hears from it:
- `C:\GitLab\runner\gitlab-runner.exe verify` in a terminal shows whether the runner can
  reach GitLab's address and whether its token is accepted.
- The address in `C:\GitLab\runner\config.toml` must be reachable **from this computer**.
  A name that only other devices can look up does not work here.
- Event Viewer > Windows Logs > Application, source `gitlab-runner`, has the service's own
  messages.

**A pipeline fails with "Cannot connect to the Docker daemon" or "... docker_engine ...
The system cannot find the file specified".**
The runner service starts with Windows; Docker Desktop starts when you sign in. A job that
arrives in between fails. Retry the job. See also [Research](RESEARCH.md) on the runner and
Docker Desktop.

**A pipeline cannot clone: "Could not resolve host".**
Jobs run in containers, which do not know your computer's name. The runner's configuration
maps the name to the computer for them. If you changed GitLab's name by hand, run **Check
the set-up** so the configuration is written again.

## Nightly backup and Back up now

**The overview says the newest backup is old.**
- Was the computer on and were you signed in? The task runs only then, and catches up at
  the next sign-in.
- The line *Nightly backup* shows the last run's own message.
- Task Scheduler > *GitLab Setup nightly backup* > History shows whether Windows started it.

**"The backup folder ... cannot be reached."**
The NAS was off or the saved sign-in is gone. See [Backup location](#backup-location).
Older backups are untouched.

**"The copy of ... on the share has ... bytes instead of ... The share may be full."**
The share ran out of room or has a quota. The half backup has no manifest and is never
offered for a restore; it is removed a day later. Make room, or lower the days to keep in
**Check the set-up**.

**"GitLab is not ready ..."**
GitLab was starting. The next night, or **Back up now** a few minutes later, will do.

**"GitLab could not create the backup."**
The log has the output of `gitlab-backup`. Most often the local disk is full: the archive
is written inside the container first.

**"GitLab has not been set up with this application on this computer yet."**
The settings of the application are missing - a new Windows profile, or the folder
`%LOCALAPPDATA%\GitLabSetup` was deleted. Run **Check the set-up** and make the same
choices as before (the file `C:\GitLab\compose\docker-compose.yml` shows the name and the
ports). The installed version and the data are kept.

## Test a restore

**"The file ... is not what was written when the backup was made. It is damaged."**
The file on the share differs from the fingerprint in the manifest. Choose another backup,
and check the NAS's disks.

**"... encrypted value(s) cannot be read: the secrets file does not belong to this data."**
The serious one. The configuration archive of this backup holds a secrets file that does
not fit the data - for example because the container was recreated around old data with new
secrets at some point. Test older backups until one passes; restore from that if you ever
need to. If none passes, see GitLab's documentation on
["when the secrets file is lost"](https://docs.gitlab.com/administration/backup_restore/troubleshooting_backup_gitlab/)
while the running GitLab still works.

**"The backup recorded ... project(s); the restored GitLab has ..."**
The restore ran but something is missing. The test copy is still running at
`http://localhost:18080`; sign in with your own password and look. Do not delete older
backups until a test passes.

**"GitLab's own check reports: ..."** in amber
Shown for information; the test does not fail on it. Many lines of that check are about
things a throw-away copy does not have.

**"There is not enough free memory in Docker for a second GitLab."**
The test copy runs beside the real GitLab and needs about 6 GB of its own. The message
names what Docker has and what is in use. Stop containers you do not need, or give Docker
more: Docker Desktop, Settings, Resources - or, where Docker uses WSL, the line `memory=`
under `[wsl2]` in the file `.wslconfig` in your user folder, followed by a restart of
Docker Desktop. Nothing was started.

**"The program "docker" did not answer in time: ..."**
The computer is very busy or short of memory; Docker itself is waiting. Nothing is broken
by it. Wait a minute and press **Try again** - every step looks first at what is already
done. If it keeps happening, look at how much memory Docker has (above).

**"GitLab's web server cannot load and is started again and again ..."**
GitLab started, but the part that serves the website fails every time it loads; GitLab
restarts it, and waiting does not help. The message quotes GitLab's own reason, and the
end of the container's log is in the diagnostic log. The most likely cause is a line in
the description of the container that GitLab does not accept - for example a web process
count of 0. Run **Check the set-up**, look at step 4, and if nothing there is unusual,
search GitLab's issue tracker for the quoted reason.

**"ERROR: must be owner of extension ..." in the output of a restore**
Expected, and listed in GitLab's documentation: the restore may not alter those parts of
the database and does not need to. The application counts these lines and says so. Any
other error line of the restore is shown in amber, and the check that follows shows
whether it matters.

**The test copy is still there.**
After a failed check that is intended. Start the test again - it removes the old copy
first - or remove it by hand:
`docker compose -p gitlab-restore-test -f C:\GitLab\restore-test\docker-compose.yml down -v`.

## Restore onto this computer

**"There is already a GitLab on this computer. A restore removes it ..."**
Intended. Tick the box only if what is on this computer may go.

**"The GitLab on this computer was restored from ... already. Nothing will be replaced."**
This GitLab came from exactly that backup and may have been worked in since. Nothing is
restored a second time. To go back to that backup anyway, remove GitLab first
([user guide](USER-GUIDE.md#undoing-everything), step 3 with `-v`) and restore again.

**"Port ... is used by another program on this computer."**
A restore uses the ports the backup was made with. Close the other program, then
**Check again**.

**After a restore on a new computer, clones cannot push.**
The address changed with the computer's name. In each clone:
`git remote set-url origin http://newname/group/project.git`. Or restore with the old name
and make that name lead to the new computer on your network.

**SSH warns that the host key changed.**
It should not: the host keys are part of the backup. If it does, the configuration archive
was not restored - look at the step *Install GitLab* in the log.

## Using GitLab

**Other devices cannot open the address.**
- Windows Firewall: allow *Docker Desktop Backend* for private networks.
- The name: other devices must be able to look up the computer's name. If they cannot, use
  a name your router knows, or add the name on those devices.
- The computer is asleep, or you are signed out.

**`docker push` to the registry says "server gave HTTP response to HTTPS client".**
Add `workshop:5050` (your name and port) to `insecure-registries` in that computer's Docker
settings: Docker Desktop > Settings > Docker Engine.

**Pages sites do not open.**
Sites are served below the Pages address, `http://workshop:8091/<group>/<project>`. See
[Research](RESEARCH.md) for what was verified about Pages without wildcard DNS.

**GitLab is slow.**
It needs memory. Close what you can, or give Docker more. The first minutes after sign-in
are always slow.
