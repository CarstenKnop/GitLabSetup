using GitLabSetup.Core.Wizard;

namespace GitLabSetup.App.ViewModels;

/// <param name="RailTitle">Two or three words for the step rail.</param>
/// <param name="Purpose">What the step does and why it is needed, in plain words.</param>
/// <param name="ByHand">How to do the same thing without this application.</param>
public sealed record StepText(string RailTitle, string Purpose, string ByHand);

/// <summary>
/// The words shown for each step. Kept together, apart from the logic, so the explanation
/// of a whole job can be read - and edited - in one place. The headings come from the
/// steps themselves.
/// </summary>
public static class StepTexts
{
    public static StepText For(string stepId, JobKind job) => stepId switch
    {
        StepIds.Machine => new StepText(
            "This computer",
            "GitLab is a large program. It wants a 64-bit Windows 10 or 11, at least four processor cores, 8 GB of memory - 16 GB is comfortable - " +
            "and some tens of gigabytes of free disk space. This step only looks; it changes nothing. " +
            "A computer that is too small is told so here, before anything is downloaded.",
            "Open Settings, System, About for the processor and the memory, and File Explorer, This PC for the free space on the disk Windows is on."),

        StepIds.Docker => new StepText(
            "Docker Desktop",
            "GitLab is published as a Linux program. Docker Desktop runs it on Windows, in a small Linux system of its own, without touching the rest of the computer. " +
            "This step finds Docker Desktop and starts it if it is not running. If it is missing, the step offers to install it - only when you press the button for it.",
            "Install Docker Desktop from docker.com, start it, accept its terms and wait until it says that the engine is running. " +
            "It must be set to Linux containers, which is how it comes."),

        StepIds.Share => new StepText(
            "Backup location",
            job is JobKind.Restore or JobKind.RestoreTest
                ? "The backups are in a folder on your NAS. Type its path here. The folder is opened with the sign-in Windows already has for the NAS: " +
                  "this application never asks for the password of the NAS and never sees it. Nothing is written to the folder in this step."
                : "GitLab's own data stays on this computer's disk, where it is fast. What protects it is a backup every night into a folder on your NAS. " +
                  "Create that folder on the NAS yourself and type its path here. It is opened with the sign-in Windows already has for the NAS: " +
                  "this application never asks for the password of the NAS and never sees it. The step writes one small test file and removes it again.",
            "In File Explorer, type the path of the folder into the address bar, for example \\\\nas\\backup\\gitlab. " +
            "When Windows asks, sign in to the NAS and tick \"Remember my credentials\". Check that you can create and delete a file there."),

        StepIds.Options => new StepText(
            "Address and options",
            "Here you decide what the installation looks like: the name GitLab answers to, the ports, which parts are switched on, and when the backup runs. " +
            "The suggestions work for one computer on a home network. Below them is the full list of what the set-up will do. " +
            "Nothing on this computer is changed before you press \"Start the setup\".",
            "Nothing to do by hand - this step only collects choices. They are kept in settings.json in this application's folder in your Windows profile."),

        StepIds.Install => new StepText(
            "Install GitLab",
            "The step writes a small file that describes the GitLab container - version, address, ports, where the data lives - downloads that exact version of GitLab, " +
            "starts it and waits until GitLab says it is ready. The first start takes several minutes: GitLab builds its database. " +
            "The version is pinned on purpose. A backup can only be restored into the same version it was made with.",
            "Write a docker-compose.yml for the image gitlab/gitlab-ee with an exact version tag, three named volumes for /etc/gitlab, /var/log/gitlab and /var/opt/gitlab, " +
            "and the address in GITLAB_OMNIBUS_CONFIG. Run \"docker compose up -d\" and watch \"docker ps\" until the container is healthy."),

        StepIds.SignIn => new StepText(
            "First sign-in",
            "GitLab makes up a password for its administrator, \"root\", and keeps it in a file for the first 24 hours. " +
            "This step shows it to you once so you can sign in and replace it with a password only you know. " +
            "It is never written to the log or to the settings, and this application never learns the new one: it only asks GitLab whether the first one still works.",
            "Run \"docker exec gitlab cat /etc/gitlab/initial_root_password\" in a terminal, sign in as root with that password, and change it under Edit profile, Password."),

        StepIds.Settings => new StepText(
            "Instance settings",
            "A new GitLab lets anyone who can reach it create an account. On a home network that is rarely wanted, so the step switches public sign-up off - " +
            "you create accounts for the people you choose. It also sets whether GitLab may send usage statistics to GitLab Inc., as you chose.",
            "In GitLab: Admin area, Settings, General. Under \"Sign-up restrictions\" untick \"Sign-up enabled\". " +
            "Under Settings, Metrics and profiling, Usage statistics, set \"Enable Service Ping\" as you like."),

        StepIds.Runner => new StepText(
            "CI runner",
            "Pipelines need a program that runs their jobs. The step downloads GitLab's own runner program in the version that matches your GitLab, checks the download against the published checksum, " +
            "makes it known to GitLab and installs it as a Windows service, so it is there after every restart. Each job runs in a fresh Linux container in Docker. " +
            "Installing a service needs administrator rights: Windows asks you once.",
            "Download gitlab-runner-windows-amd64.exe from GitLab's download site, create a runner in GitLab under Admin area, CI/CD, Runners, " +
            "and in a terminal opened as administrator run \"gitlab-runner.exe register\", \"install\" and \"start\"."),

        StepIds.Schedule => new StepText(
            "Nightly backup",
            "Once a day Windows starts this application without a window. It has GitLab write a backup, adds the configuration and the secrets file - without which the backup cannot be read - " +
            "copies everything to the NAS, checks what arrived, and only then removes backups that are older than you chose. The newest three are always kept. " +
            "The step sets this up and makes the first backup right away, so you leave with one on the NAS.",
            "Run \"docker exec gitlab gitlab-backup create\", copy the archive out of the container, and copy /etc/gitlab/gitlab-secrets.json and gitlab.rb as well. " +
            "Put all of it on the NAS together. Create a task in Windows Task Scheduler that does this every day."),

        StepIds.Finish => new StepText(
            "Check and finish",
            "The last look: does GitLab answer at its address from this computer? Below are the things left to you, everything this run changed, and how to take it all back.",
            "Open GitLab's address in a browser on this computer and sign in."),

        StepIds.Backup => new StepText(
            "Back up now",
            "The same thing the nightly task does, right now: GitLab writes a backup, the configuration and the secrets file are added, everything is copied to the NAS and checked there. " +
            "Old backups are removed only after the new one has arrived. GitLab stays usable while this runs.",
            "Run \"docker exec gitlab gitlab-backup create\", copy the archive out of the container together with /etc/gitlab/gitlab-secrets.json and gitlab.rb, and put them on the NAS."),

        StepIds.Pick => new StepText(
            "Choose the backup",
            "A backup is only worth something if it can be restored. This test proves it: it starts a second, throw-away GitLab beside the real one, restores a backup from the NAS into it, " +
            "checks the result and removes it again. The real GitLab is not touched and stays usable. Choose the backup to test - normally the newest.",
            "Nothing to do by hand - this step only chooses."),

        StepIds.TestStart => new StepText(
            "Test copy",
            "The step starts an empty GitLab of the same version as the backup, under another name, with its own data, on ports only this computer can reach. " +
            "It gets the configuration and the secrets file from the backup, exactly as a new computer would.",
            "Start a second container from the same image with other volume names and other ports, after unpacking the configuration archive into its /etc/gitlab volume."),

        StepIds.RestoreData => new StepText(
            "Restore the data",
            job == JobKind.RestoreTest
                ? "The backup is fetched from the NAS, checked against the checksum recorded when it was made, and handed to GitLab's own restore program inside the test copy."
                : "The backup is fetched from the NAS, checked against the checksum recorded when it was made, and handed to GitLab's own restore program. " +
                  "Afterwards GitLab is restarted so everything picks up the restored data. This is the long step: allow ten minutes and more for a large GitLab.",
            "Copy the archive into /var/opt/gitlab/backups in the container, stop puma and sidekiq with gitlab-ctl, run \"gitlab-backup restore BACKUP=<name>\", " +
            "then \"gitlab-ctl reconfigure\" and \"gitlab-ctl restart\"."),

        StepIds.Verify => new StepText(
            "Check the result",
            "The step asks the restored GitLab three things: can it read everything it stores encrypted - that proves the secrets file belongs to the data; " +
            "does it hold as many projects, users and CI variables as the backup recorded; and does GitLab's own check find anything wrong.",
            "Run \"gitlab-rake gitlab:doctor:secrets\" and \"gitlab-rake gitlab:check SANITIZE=true\" in the container, then sign in and look at your projects."),

        StepIds.CleanUp => new StepText(
            "Remove test copy",
            "The throw-away GitLab has done its job. The step removes it with everything that was restored into it, so it uses neither memory nor disk space. The backup on the NAS stays as it is.",
            "Run \"docker compose -p gitlab-restore-test down -v\" in the folder the test copy was started from."),

        StepIds.RestorePlan => new StepText(
            "Choose the backup",
            "This brings a GitLab back from the NAS: on a new computer, or on this one after Windows was installed again. Choose the backup - normally the newest - " +
            "and the name GitLab is to answer to. Below is the full list of what will happen. Nothing is changed before you press \"Start the restore\". " +
            "If there already is a GitLab on this computer, the restore replaces it, and asks you separately before it does.",
            "Nothing to do by hand - this step only chooses."),

        StepIds.RestoreInstall => new StepText(
            "Install GitLab",
            "The step installs exactly the version of GitLab the backup was made with, and puts the configuration and the secrets file from the backup in place before the first start. " +
            "The secrets file holds the keys for everything GitLab stores encrypted; with another one the restored data would be unreadable.",
            "Unpack the configuration archive into the volume for /etc/gitlab, then start a container of the same version with the same docker-compose.yml."),

        StepIds.ProjectCreate => new StepText(
            "Create the project",
            "A GitLab that starts is not yet a GitLab where everything works. This job proves the rest with a small project of its own: " +
            "a Windows application, a library it uses, tests and a one-page website. The step creates the project under the administrator \"root\", " +
            "gives it one CI/CD variable whose value GitLab makes up, and puts the files in. The files are plain text you can read in GitLab. " +
            "If the project is already there, only what differs is brought up to date.",
            "In GitLab choose New project, Create blank project, and add files with the Web IDE or with git. " +
            "A CI/CD variable is created under Settings, CI/CD, Variables."),

        StepIds.ProjectPipeline => new StepText(
            "Run the pipeline",
            "Putting the files in starts the project's pipeline, and the runner on this computer takes its jobs. Each job uses one part of GitLab: " +
            "\"tests\" the runner and Docker, \"variable\" the encrypted CI/CD variables, \"library\" the NuGet package registry, " +
            "\"app\" a build that fetches that package again, \"container\" the container registry, \"pages\" GitLab Pages and \"release\" the Releases page. " +
            "A job that fails names the part that does not work. The first run downloads the tools it builds with and takes 5 to 10 minutes; later runs are quicker.",
            "Open the project in GitLab and look under Build, Pipelines. \"New pipeline\" starts one by hand."),

        StepIds.ProjectCheck => new StepText(
            "Check the results",
            "A green pipeline says the jobs ran. This step looks at what they left behind: the library and the application in the package registry, " +
            "the image in the container registry, the release with its download, and the website - which it opens from this computer and reads, " +
            "to see the version of this very pipeline and the note that the CI/CD variable could be read.",
            "In the project look under Deploy at Releases, Package registry, Container registry and Pages."),

        StepIds.ProjectRemove => new StepText(
            "Remove the project",
            "The step deletes the test project from GitLab, with everything its pipelines published: packages, the container image, releases and the site. " +
            "Only a project that carries this application's mark in its description is removed; a project of yours that happens to have the same name is left alone. " +
            "Backups made while the project existed still contain it.",
            "In the project choose Settings, General, Advanced, Delete project."),

        _ => new StepText(stepId, string.Empty, string.Empty)
    };
}
