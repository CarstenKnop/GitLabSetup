# Research

The facts the design rests on, where each was checked, and what it means for the
application. Everything here was read in December 2026, for GitLab 19.6 and GitLab Runner
19.6, from GitLab's documentation, GitLab's source code, Docker's documentation, or by a
request to the service itself.

Each fact carries one of four marks:

| Mark | Meaning |
|------|---------|
| **Documented** | The documentation says so |
| **Source** | Not in the documentation; read from GitLab's source code |
| **Inferred** | Follows from documented facts, but nobody wrote it down |
| **Open** | Only a real run can show it. Listed again in [section 13](#13-still-to-be-shown-by-a-real-run) |

Nothing in this document was tried against a running GitLab yet. The tests of this
repository run against stand-ins; this document is the list of what those stand-ins assume.

---

## 1. Where GitLab runs on a Windows PC

GitLab has no Windows version; the server runs on Linux. On a Windows PC that leaves a
Linux container, a Linux distribution in WSL 2 set up by hand, or a virtual machine.

| Route | For | Against |
|-------|-----|---------|
| Docker Desktop with the official image | One program to install; a version is a tag; the whole installation is one Compose file and three volumes | Runs while a person is signed in to Windows |
| The Linux package in a WSL 2 distribution | No Docker | WSL also stops when nobody is signed in unless it is kept alive by other means; more to set up by hand and to describe |
| A virtual machine (Hyper-V) | Starts with Windows, without a sign-in | A second operating system to keep up to date; the most work to automate |

The application uses Docker Desktop, as chosen by its first user.

- **Documented:** GitLab's installation instructions for Docker say that Docker for Windows
  is not officially supported, and name the reason: known problems with the permissions of
  volumes. <https://docs.gitlab.com/install/docker/installation/>
- **Inferred:** those problems concern folders of the Windows disk mounted into the
  container. The application mounts no Windows folder. It uses three named volumes, which
  Docker Desktop keeps inside its Linux machine on a Linux file system.
- **Shown by the real run:** GitLab 19.6.3 starts and runs this way.

**Consequence:** named volumes only, never a Windows folder; the limit is said in the
README.

## 2. The image, its size and its health

- **Documented:** a single computer is expected to have 8 processor cores and 16 GB of
  memory; with adjustments GitLab runs in 8 GB.
  <https://docs.gitlab.com/install/requirements/>
- **Documented:** every example gives the container 256 MB of shared memory
  (`shm_size: '256m'`). <https://docs.gitlab.com/install/docker/installation/>
- **Source:** the image has a health check of its own, every 60 seconds, five attempts,
  no grace period at the start. Docker reports `starting`, `healthy` or `unhealthy`.
  <https://gitlab.com/gitlab-org/omnibus-gitlab/-/blob/master/docker/Dockerfile>
- **Seen in the real run:** the opposite happens. In a new container the health check
  finds no address to ask yet - the file it reads it from is written at the end of GitLab's
  configuration - skips the request and reports success. Docker called the container
  `healthy` one minute after its start; GitLab answered two minutes later.
- **Requested:** the tags of `gitlab/gitlab-ee` at Docker Hub have the form `X.Y.Z-ee.0`.
  The list can be filtered by a part of the name and ordered by the time of the push - which
  is not the order of the versions, because older lines receive patches too.

**Consequences:** fewer than 4 cores or about 8 GB stop the set-up, fewer than 8 cores or
16 GB are a warning. The wait for readiness goes on through `unhealthy` as long as the
container runs, and gives up only on a container that does not stay up or after the time
limit. `healthy` alone is not taken for ready: the application runs the image's health
check itself, and only once that file exists. The versions fetched from Docker Hub are sorted as versions, not taken in the
order they arrive.

## 3. Addresses and ports

- **Documented:** the web server inside the container listens on the port of
  `external_url`, so the port is published with the same number on both sides; GitLab's own
  example uses 8929. SSH is different: any port outside, 22 inside, and
  `gitlab_shell_ssh_port` tells GitLab which number to show.
  <https://docs.gitlab.com/install/docker/configuration/>
- **Documented:** GitLab's own services listen on a list of ports inside the container.
  If `external_url` uses 8080, the web server takes the port the application server wants,
  and GitLab answers with error 502.
  <https://docs.gitlab.com/administration/package_information/defaults/>,
  <https://docs.gitlab.com/omnibus/troubleshooting/>
- **Source:** the Pages service listens on `localhost:8090` inside the container, a port
  the table above does not list.
  <https://gitlab.com/gitlab-org/omnibus-gitlab/-/blob/master/files/gitlab-cookbooks/gitlab-pages/attributes/default.rb>

**Consequences:** the web, Pages and registry ports are published with the same number
inside and outside. A number that one of GitLab's services uses inside is refused before
anything is installed (`InstallOptions.UsedInside`). The proposals avoid them: 80 or 8929
for the website, 8091 for Pages, 5050 for the registry. An earlier draft proposed 8090 for
Pages and 8080 as the second choice for the website; both would have failed.

## 4. GitLab Pages without a wildcard name

Pages normally gives every group its own name below a Pages domain, which needs a wildcard
entry in DNS - something a home network does not have.

- **Documented:** with `gitlab_pages['namespace_in_path'] = true`, sites are served below
  one name, as `http://<name>:<port>/<group>/<project>`. Generally available since 17.4.
  Setting `pages_external_url` switches Pages on; plain HTTP needs nothing further.
  <https://docs.gitlab.com/administration/pages/#configure-single-domain-sites>
- **Documented:** the Pages name must not be a name *below* the name of GitLab itself.
- **Not covered:** the same name as GitLab on another port. The documentation neither
  allows nor forbids it, and the configuration code does not check it. Browsers do not
  separate cookies by port, so a Pages site on the same name can see the cookies of
  GitLab's website.
- **Shown by the real run:** the test project's site opens on GitLab's name and port 8091.
  GitLab gives it an address of its own, `http://<name>:8091/<project>-<six characters>`,
  and serves it at `http://<name>:8091/<group>/<project>` as well. The application asks
  GitLab for the address instead of building it.

**Consequences:** Pages gets a port of its own on GitLab's name. Because of the cookies,
the [Security](SECURITY.md) document says to publish only Pages sites you trust - which is
the case for an instance without public sign-up.

## 5. The container registry over HTTP

- **Source:** `registry_external_url 'http://<name>:5050'` alone switches the registry on
  and makes the web server listen on that port without TLS. The registry itself uses 5000
  inside the container.
  <https://gitlab.com/gitlab-org/omnibus-gitlab/-/blob/master/files/gitlab-cookbooks/gitlab/libraries/registry.rb>
- **Documented:** HTTP is possible, not recommended, and not described further.
  <https://docs.gitlab.com/administration/packages/container_registry/>
- **Documented:** a Docker that pushes to a registry without TLS must list it under
  `insecure-registries`.
- **Documented:** since GitLab 19.0 a new installation keeps the registry's index in a
  database of its own. Two pages disagree about whether a backup then includes that
  database by itself or only with extra credentials. The index stays in files when
  `registry['database']['enabled'] = false` is set before the first start, and the backup
  includes the registry's files without anything further.
  <https://docs.gitlab.com/administration/packages/container_registry_metadata_database/>,
  <https://docs.gitlab.com/omnibus/settings/backups/>

**Consequences:** the Compose file sets `registry['database']['enabled'] = false`. A
backup must not depend on which of two pages is right. The price is the registry's newer
features that need the database, such as faster clean-up; nothing a small instance misses.

## 6. The first password

- **Documented:** GitLab writes a made-up password for `root` to
  `/etc/gitlab/initial_root_password`, in a line starting with `Password:`. The file is
  removed at the first restart after 24 hours. It does not exist when a password was
  given in the configuration. <https://docs.gitlab.com/install/docker/installation/>
- **Source:** `User#valid_password?` tells whether a password still fits.
- **Seen in the real run:** the file belongs to `root` with access for nobody else, and
  `gitlab-rails runner` runs as the user `git`, who may not read it.

**Consequences:** the application gives no password in the configuration - it would be
in the Compose file for good. It reads the file once, shows the password in the window
only, and asks GitLab whether it still fits; the step is done when it no longer does.
The file is read with `cat` as root, and the password handed to GitLab's code through the
command's input, never on a command line.
The configuration archive of a backup is made after that, and still contains the file
until GitLab removes it; by then the password in it is worthless.

## 7. Settings of a private instance

- **Documented:** `signup_enabled` and `usage_ping_enabled` are application settings.
  <https://docs.gitlab.com/api/settings/>
- **Source:** `Gitlab::CurrentSettings.current_application_settings.update!(...)` changes
  them from inside the container.

**Consequence:** the application changes these two through `gitlab-rails runner`, which
needs no access token, and reads them back.

- **Source (19.6.3):** `SessionsController#should_redirect_to_sm_onboarding?` sends a
  person who can administer everything to `/admin/registrations/groups/new` and then
  `/admin/registrations/profile/new` at every sign-in while `Group.exists?` is false.
  *Skip* only redirects. The profile form, with the e-mail box ticked, queues
  `CreateWelcomeProductInteractionWorker`, which posts the person's details to GitLab's
  subscription portal.
- **Shown:** with only the test project, which lives in a user's namespace, there was no
  group and both pages came back at every sign-in.

**Consequence:** the application creates no group of its own; the troubleshooting guide
says that one group ends the pages, and what the profile page's *Continue* sends.

## 8. The runner

**The program**

- **Documented:** the program for Windows is downloaded from
  `https://s3.dualstack.us-east-1.amazonaws.com/gitlab-runner-downloads/v<version>/binaries/gitlab-runner-windows-amd64.exe`.
  The runner should have the same major and minor version as GitLab.
  <https://docs.gitlab.com/runner/install/windows/>
- **Requested:** next to it lies `release.sha256`, which the documentation does not
  mention: one line per file, a SHA-256 fingerprint, a tab, and the path. It lists other
  files with similar names.
- **Documented:** `install` registers a Windows service named `gitlab-runner`, which runs
  as the built-in system account unless a user is given.

**Creating it**

- **Documented:** a runner is created in GitLab first and receives a token starting with
  `glrt-`; the documented ways are the website and the API with a personal access token.
  <https://docs.gitlab.com/tutorials/automate_runner_creation/>
- **Source:** `Ci::Runners::CreateRunnerService` does the same from inside the container
  and returns the token; an administrator must be given as the user.
  <https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/services/ci/runners/create_runner_service.rb>
- **Source:** a runner counts as connected when `contacted_at` is recent. The value is
  kept in memory and written to the database only now and then, so it has to be read from
  the record, not searched for in the database.
- **Shown by the real run:** "recent" cannot mean minutes. Thirteen minutes after its last
  job, a runner whose service was running and polling had a last contact thirteen minutes
  old: GitLab's front end answers an idle runner's polling without passing it on. GitLab
  itself calls a runner online for two hours after the last contact. The application asks
  GitLab that question (`online?`) instead of setting a limit of its own; a runner that
  never reported is not online by the same rule.
- **Inferred:** a `config.toml` written by hand, with the address and the token, is as good
  as one written by `gitlab-runner register`. The runner creates its own identifier beside
  the file at its first start.

**Running jobs**

- **Documented:** a runner on Windows with the `docker` executor and Linux containers is a
  supported combination. <https://docs.gitlab.com/runner/executors/docker/#supported-configurations>
- **Documented (Docker):** the system account may use Docker Desktop's connection.
  <https://docs.docker.com/desktop/setup/install/windows-permission-requirements/>
- **Inferred:** that connection exists only while Docker Desktop runs, which means while
  a person is signed in. The service starts with Windows and finds nothing to talk to
  until then; a job that arrives in between fails.
- **Documented:** `extra_hosts` and `clone_url` are settings of the runner.
  <https://docs.gitlab.com/runner/configuration/advanced-configuration/>
  `clone_url` changes the address for cloning only; artifacts and the rest still use `url`.
- **Shown by the real run:** a job container reaches GitLab by the computer's name - for
  cloning, artifacts, the package registry and the API. The application
  adds `extra_hosts = ["<name>:host-gateway"]`, a feature of Docker, so that the name
  leads to the computer from inside a job. For `localhost` it sets `clone_url` to
  `host.docker.internal` instead - which, by the sentence above, covers cloning but not
  artifacts.

**Consequences:** the application creates the runner through the service class, writes
`config.toml` itself so that the token never appears on a command line, checks the
downloaded program against the published fingerprint by its whole path, and waits until
GitLab has heard from the runner. It proposes the computer's name, not `localhost`, as
the address; with `localhost`, pipelines that upload artifacts are expected to fail.

## 9. What a backup holds

- **Documented:** `gitlab-backup create` writes one archive to
  `/var/opt/gitlab/backups`, named `<id>_gitlab_backup.tar`; the id contains the time, the
  date, the version and the edition. `BACKUP=<id>` chooses the id.
- **Documented:** the archive holds the database, the repositories, uploads, CI
  artifacts, Pages sites, packages and the registry's images.
- **Documented:** it does **not** hold `/etc/gitlab` - and with it `gitlab-secrets.json`,
  without which the encrypted values of the database cannot be read - nor the SSH host
  keys, which in the Docker image lie in `/etc/gitlab` as well. Settings given through
  `GITLAB_OMNIBUS_CONFIG` are in neither.
- **Documented:** `gitlab-ctl backup-etc` archives `/etc/gitlab` into a folder below it,
  with a name that contains the time.
  <https://docs.gitlab.com/administration/backup_restore/backup_gitlab/>,
  <https://docs.gitlab.com/omnibus/settings/backups/>,
  <https://docs.gitlab.com/install/docker/backup/>

**Consequences:** a backup set is four things: GitLab's archive, an archive of
`/etc/gitlab`, the Compose file (which is where the settings are), and the runner's
`config.toml` - plus a manifest with a fingerprint of each. The application archives
`/etc/gitlab` with `tar` itself, not with `backup-etc`: the result is the same, the
file name is known in advance, and the archive can be unpacked into an empty volume before
GitLab starts for the first time. GitLab's advice to keep the secrets apart from the data
is not followed - see [Security](SECURITY.md) for why, and for what that asks of the share.

## 10. Restoring

- **Documented:** a backup can be restored only into exactly the same version and
  edition.
- **Documented:** the secrets file must be in place, and GitLab configured with it,
  before the data is restored.
- **Documented:** the target must be empty; repositories that already exist make the
  restore fail.
- **Documented:** the order in Docker: stop `puma` and `sidekiq`, run
  `gitlab-backup restore BACKUP=<id>`, refresh the database's statistics, restart the
  container, run `gitlab:check`. The archive must belong to the user `git`.
  `GITLAB_ASSUME_YES=1` answers the questions the restore would ask.
- **Documented:** `gitlab:doctor:secrets` tries to decrypt every encrypted value.
  **Source:** it prints one `failures: N` line per kind of record, then
  `Total: N row(s) affected`, with colour codes around the lines.
- **Documented:** the backup folder needs room for several times the archive.
  <https://docs.gitlab.com/administration/backup_restore/restore_gitlab/>,
  <https://docs.gitlab.com/administration/raketasks/check/>

- **Documented:** during a restore, lines such as `ERROR: must be owner of extension
  pg_trgm` and `WARNING: no privileges could be revoked for "public"` are expected: the
  restore runs as a database user without superuser rights and tries to alter objects it
  may not. "The backup is successfully restored in spite of these warning messages."
  **Shown:** six such lines for `pg_trgm`, `btree_gist` and `amcheck`; the program ended
  with exit code 0 and printed about 50,000 lines in all, nearly all of them `ALTER TABLE`.
  <https://docs.gitlab.com/administration/backup_restore/restore_gitlab/>
- **Documented:** for little memory GitLab advises `puma['worker_processes'] = 0`,
  `sidekiq['concurrency']` of 5 or 10 and `prometheus_monitoring['enable'] = false`, and
  names 2.5 GB of memory with 1 GB of swap as what such a GitLab wants.
  <https://docs.gitlab.com/omnibus/settings/memory_constrained_envs/>
- **Shown:** without those settings a GitLab on 32 processors, in a Docker with 15.5 GB,
  runs thirteen web processes. The real GitLab used 10.6 GB an hour after its start and
  12.8 GB half a day later; with a test copy of the same size
  beside it, Docker's 15.5 GB and 4 GB of swap were full, the load went above 100,
  `docker inspect` took longer than 45 seconds and the check of encrypted values took
  five minutes for 29 MB of data. It passed all the same.
- **Documented:** single mode is "an experiment" and "not ready for production use"; a
  node "must never have fewer than two Puma workers".
  <https://docs.gitlab.com/administration/operations/puma/>
- **Shown:** in GitLab 19.6.3 single mode does not work at all: Puma stops with
  `Unable to load application: ArgumentError: Can't reinstall subscriptions`, is started
  again by GitLab about every 40 seconds, and the container stays "running" and
  "unhealthy". The image tails every service's log to its own output, so `docker logs`
  shows the line. A test copy in that state took 3.1 GB.
- **Shown:** `gitlab:check` answers "no" to "Database contains orphaned GroupMembers?"
  when all is well; every other question it asked was answered "yes" or "skipped".
- **Documented:** where the number of web processes is not set, GitLab takes the smaller
  of the number of processors and what fits into the memory at about 1 GB each, after
  1.5 GB for everything else, and never fewer than two: "A node must never have fewer
  than two Puma workers." The number is set with `puma['worker_processes']`.
  <https://docs.gitlab.com/administration/operations/puma/>
- **Shown:** the same GitLab with `puma['worker_processes'] = 2` used 5.6 GB right after its
  start, where it had used 11.2 GB with thirteen; Docker had 9 GB left instead of 3.
- **Shown:** a test copy with two web processes, sampled every 12 seconds, peaked at 5.6 GB
  while GitLab's own check ran. It started in 4 minutes, restored 29 MB in 1.5 minutes,
  restarted in 2 minutes; the whole test took 12 minutes. The application asks for 6 GB.
- **Open:** how much the real GitLab grows to over days with two web processes.

**Consequences:** a restore always starts from empty volumes - a test copy with volumes of
its own, or, after a separate confirmation, the real ones removed first. The test copy
gets the settings for little memory, the real GitLab keeps GitLab's defaults; a restore
onto a computer never inherits them. The restore program's output is read, not logged:
the lines that say what happened are kept, the expected refusals are counted, any other
error line is shown. The
configuration archive is unpacked into the empty configuration volume before the first
start, so GitLab configures itself with the old secrets from the beginning. The image is
the exact version the manifest names. The result of the secrets check is read from the
sum line and the single lines, whichever is larger; a result that cannot be read is an
error.

## 11. Windows

- **Documented (Microsoft):** a scheduled task can run as a user without a stored
  password ("S4U"); it then has no access to network resources that need that user's
  password. A task set to run "only when the user is logged on" has the user's own access.
- **Inferred:** the nightly task must therefore run in the signed-in session to reach the
  share with the saved sign-in - which fits, because Docker Desktop runs only then too.
- **Shown:** the task ran at 02:00 without anybody at the computer and wrote its backup
  to the share with the sign-in Windows remembered.

**Consequence:** the task is created for the signed-in person, without a password, and
catches up after a missed night ("start as soon as possible after a missed start").

## 12. The test project

What the test project needed, all of it found out on the real instance:

- **Shown:** a project, a masked CI/CD variable and a commit of many files can be made
  from inside the container with GitLab's own service classes (`Projects::CreateService`,
  `Files::MultiService`), without an access token. The commit starts a pipeline as a push
  does. A commit into a repository that already has the branch needs `start_branch`; the
  first, into an empty repository, was made without it.
- **Shown:** NuGet over plain HTTP needs `--allow-insecure-connections` for adding the
  source and for pushing, and the job token as the password of `gitlab-ci-token`.
- **Shown:** an image is built and pushed from a job without Docker-in-Docker by kaniko,
  with `--insecure --skip-tls-verify` for the registry over HTTP.
- **Documented:** `CI_REGISTRY_IMAGE` exists only where the container registry is enabled
  for the project. The image job has a rule on it. With the registry on, the job runs -
  that is shown; that it is left out without a registry has not been tried.
  <https://docs.gitlab.com/ci/variables/predefined_variables/>
- **Shown:** a release with a link to a file in the generic package registry is created
  through the API with the job token.
- **Found on the way:** a job must not be called `image` - that is a keyword of the
  pipeline file, and GitLab refuses the whole file.

## 13. Still to be shown by a real run

The acceptance checks in the [Specification](SPECIFICATION.md#6-acceptance) cover these;
[Tasks](TASKS.md) records which have passed.

| What | Why it is open | Check |
|------|----------------|-------|
| GitLab runs in Docker Desktop on named volumes | Not officially supported on Windows | A1 - shown |
| A Pages site opens on GitLab's name and another port | Not covered by the documentation | A4 - shown |
| Pages on port 8091 starts beside its own service on 8090 | Read from source | A4 - shown |
| A push to the registry over HTTP, with the index in files | Read from source | A5 - shown from a job; `docker push` from the computer itself not tried |
| The runner, created through the service class with a hand-written `config.toml`, takes jobs | Read from source | A3 - shown |
| The runner's service reaches Docker Desktop as the system account | Documented by Docker, not by GitLab | A3 - shown |
| A job reaches GitLab by the computer's name through `host-gateway` | A feature of Docker, combined here | A3 - shown |
| The configuration archive, unpacked before the first start, gives a GitLab that reads the old values | The documented way copies the file into a configured GitLab | A7 - shown |
| The lines `gitlab:doctor:secrets` prints | Read from source | A7 - shown |
| A test copy with the settings for little memory fits into 6 GB | Measured once: 5.6 GB at its peak | A7 - shown |
| The nightly task reaches the share | Depends on the saved sign-in | A8 - shown |
| A restore over a GitLab with data brings back exactly the backup, including what was deleted after it | The documented restore starts from an empty GitLab | A14 - shown on the same computer; a new computer not tried |
| What happens when Docker Desktop's "run as a service" or a sign-in-free start is wanted | Not looked at | - |
