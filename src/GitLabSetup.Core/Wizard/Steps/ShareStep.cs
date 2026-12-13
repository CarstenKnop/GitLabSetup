using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Settles where the backups go, and looks at what is already there.
/// <para>
/// The share is reached with the sign-in Windows already has for it. The application
/// never asks for the password of the NAS and never sees it.
/// </para>
/// </summary>
public sealed class ShareStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Share;

    public string Title => "Backup location";

    public bool CanSkip => false;

    public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var restoring = session.Job is JobKind.Restore or JobKind.RestoreTest;
        var input = Clean(session.ShareInput);

        if (input.Length == 0)
        {
            return Task.FromResult(StepResult.NeedsInput(restoring
                ? "Type the folder on the NAS that holds the backups, for example \\\\nas\\backup\\gitlab."
                : "Type the folder on the NAS the backups should go to, for example \\\\nas\\backup\\gitlab."));
        }

        if (!Path.IsPathFullyQualified(input))
        {
            return Task.FromResult(StepResult.NeedsInput(
                "\"" + input + "\" is not a complete path. It has to start with \\\\ and the name of the NAS, or with a drive letter."));
        }

        report.Working("Opening " + input + " …");

        if (!tools.Files.DirectoryExists(input))
        {
            return Task.FromResult(StepResult.NeedsInput(
                "The folder " + input + " cannot be opened. Check the spelling. If it is right, open the folder once in "
                + "File Explorer, sign in to the NAS there and tick \"Remember my credentials\", then press Check again."));
        }

        var share = new ShareLayout(input);

        if (!restoring)
        {
            var problem = WriteTest(input);

            if (problem is not null)
            {
                return Task.FromResult(StepResult.NeedsInput(
                    "The folder " + input + " can be opened but not written to (" + problem + "). "
                    + "Give your account write access to it on the NAS, then press Check again."));
            }

            report.Success("A test file could be written to the folder and removed again.");

            if (OnSameDisk(input))
            {
                report.Warning("This folder is on the same disk as GitLab itself. A backup there does not survive the loss of that disk. "
                    + "A folder on the NAS is what protects the data.");
            }
        }

        var sets = tools.Catalog.List(share);
        var complete = sets.Where(set => set.IsComplete).ToList();

        session.ShareRoot = input;
        session.Backups = sets;

        tools.Settings.Remember(settings => settings.BackupShare = input);

        var unfinished = sets.Count - complete.Count;

        if (unfinished > 0)
        {
            report.Info(StepTools.Number(unfinished) + " folder(s) hold a backup that never finished or is damaged; they are not offered for a restore.");
        }

        if (complete.Count == 0)
        {
            return Task.FromResult(restoring
                ? StepResult.NeedsInput("There is no complete backup in " + input + ". Is it the right folder? It should contain a folder called \"backups\".")
                : StepResult.Done("Backups will go to " + input + ". It holds no backup yet."));
        }

        var newest = complete[0];
        var summary = StepTools.Number(complete.Count) + " backup(s); the newest is " + StepTools.Describe(newest) + ".";

        if (!restoring && newest.Manifest is { } manifest && session.Machine is { } machine
            && !string.Equals(manifest.Machine, machine.Name, StringComparison.OrdinalIgnoreCase))
        {
            report.Info("The newest backup here was made on another computer (" + manifest.Machine + "). "
                + "If you meant to bring that GitLab back on this computer, go back to the overview and choose \"Restore onto this computer\".");
        }

        return Task.FromResult(StepResult.Done(restoring
            ? input + " holds " + summary
            : "Backups will go to " + input + ". It holds " + summary));
    }

    private string? WriteTest(string folder)
    {
        var probe = Path.Combine(folder, "gitlab-setup-write-test-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");

        try
        {
            tools.Files.WriteAllText(probe, "GitLab Setup checks that it may write here. This file can be deleted.");
            tools.Files.DeleteFile(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private bool OnSameDisk(string folder)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var here = Path.GetPathRoot(Path.GetFullPath(tools.Locations.HomeFolder));
        var there = Path.GetPathRoot(Path.GetFullPath(folder));

        return string.Equals(here, there, StringComparison.OrdinalIgnoreCase);
    }

    private static string Clean(string input) =>
        Path.TrimEndingDirectorySeparator(input.Trim().Trim('"').Trim());
}
