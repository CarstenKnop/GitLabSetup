using GitLabSetup.Core.Backup;
using GitLabSetup.Core.GitLab;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>What the restore steps of both jobs - the real restore and the test - share.</summary>
internal static class RestoreTools
{
    /// <summary>Where a file from the share rests on this computer on its way into a container.</summary>
    public static string Staging(Toolbox tools, BackupSet set) =>
        Path.Combine(tools.Locations.StagingFolder, "restore-" + set.Name);

    /// <summary>
    /// Removes a GitLab from Docker: the container and its three volumes. The data in the
    /// volumes is gone afterwards; callers ask the person first where that matters.
    /// </summary>
    public static async Task RemoveAsync(Toolbox tools, Deployment deployment, CancellationToken cancellationToken)
    {
        if (tools.Files.FileExists(deployment.ComposeFile))
        {
            await tools.Docker.ComposeDownAsync(deployment.ComposeFile, deployment.Project, removeVolumes: true, cancellationToken).ConfigureAwait(false);
        }

        // Whatever Compose did not know about: a container or volume left by an interrupted run.
        if (await tools.Docker.ContainerAsync(deployment.Container, cancellationToken).ConfigureAwait(false) is not null)
        {
            await tools.Docker.RemoveContainerAsync(deployment.Container, cancellationToken).ConfigureAwait(false);
        }

        var volumes = await tools.Docker.VolumesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var volume in deployment.Volumes.Where(volumes.Contains))
        {
            await tools.Docker.RemoveVolumeAsync(volume, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<bool> ExistsAsync(Toolbox tools, Deployment deployment, CancellationToken cancellationToken)
    {
        if (await tools.Docker.ContainerAsync(deployment.Container, cancellationToken).ConfigureAwait(false) is not null)
        {
            return true;
        }

        var volumes = await tools.Docker.VolumesAsync(cancellationToken).ConfigureAwait(false);

        return deployment.Volumes.Any(volumes.Contains);
    }

    /// <summary>
    /// Creates a GitLab around the configuration saved in the backup. The secrets file is
    /// put into the configuration volume before GitLab starts for the first time, so
    /// GitLab never invents secrets of its own that would not fit the data.
    /// </summary>
    public static async Task CreateFromBackupAsync(Toolbox tools, Deployment deployment, InstallOptions options, BackupSet set, IStepReporter report, CancellationToken cancellationToken)
    {
        await StepTools.EnsureImageAsync(tools, options, report, cancellationToken).ConfigureAwait(false);

        var staging = Staging(tools, set);

        try
        {
            report.Working("Fetching the saved configuration and secrets from the share …");
            var config = await tools.Catalog.FetchAsync(set, BackupManifest.ConfigKind, staging, null, cancellationToken).ConfigureAwait(false);

            report.Working("Putting the saved configuration and secrets in place …");
            var extract = await tools.Docker.ExtractIntoVolumeAsync(options.Image, deployment.ConfigVolume, "/etc/gitlab", config, cancellationToken).ConfigureAwait(false);

            if (!extract.Ok)
            {
                throw new GitLabCommandException("The saved configuration could not be put into the Docker volume. The diagnostic log has the details.", extract.Tail(8));
            }
        }
        finally
        {
            // The archive holds the secrets. It does not stay on the local disk.
            tools.Files.DeleteDirectory(staging);
        }

        report.Success("The configuration and the secrets file from the backup are in place.");

        tools.Files.CreateDirectory(deployment.ComposeFolder);
        tools.Files.WriteAllText(deployment.ComposeFile, ComposeFile.Render(options, deployment));

        report.Working("Creating the GitLab container …");

        var up = await tools.Docker.ComposeUpAsync(deployment.ComposeFile, deployment.Project, null, cancellationToken).ConfigureAwait(false);

        if (!up.Ok)
        {
            throw new GitLabCommandException(
                "Docker could not start the GitLab container. The most common cause is a port that another program uses.", up.Tail(8));
        }

        await StepTools.WaitUntilReadyAsync(tools, deployment, report, "GitLab is starting.", cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Puts the data of the chosen backup into the GitLab that the step before created: the
/// real one in a restore, the throw-away copy in a test.
/// </summary>
public sealed class RestoreDataStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.RestoreData;

    public string Title => "Restore the data";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var set = session.RequireBackup();
        var manifest = set.Manifest ?? throw new NeedsYouException("The chosen backup has no readable manifest. Choose another one.");
        var target = tools.Target(session);
        var gitlab = tools.GitLab(target);

        report.Working("Looking at what this GitLab already holds …");

        if (await gitlab.RestoredBackupAsync(cancellationToken).ConfigureAwait(false) == manifest.BackupId)
        {
            return StepResult.Done("This GitLab already holds " + StepTools.Describe(set) + ". Nothing was changed.");
        }

        if (session.AlreadyRestored)
        {
            return StepResult.Done("Nothing to restore.");
        }

        var data = manifest.File(BackupManifest.DataKind)
            ?? throw new NeedsYouException("The chosen backup has no data archive. Choose another one.");

        var staging = RestoreTools.Staging(tools, set);

        try
        {
            report.Working("Fetching the data archive from the share (" + Size.Text(data.Size) + ") …");

            var local = await tools.Catalog.FetchAsync(set, BackupManifest.DataKind, staging,
                done => report.Working("Fetching the data archive from the share: " + Size.Text(done) + " of " + Size.Text(data.Size) + " …"),
                cancellationToken).ConfigureAwait(false);

            report.Success("The data archive arrived and matches the fingerprint noted when the backup was made.");

            report.Working("Copying the data archive into the container …");
            await gitlab.CopyBackupInAsync(local, manifest.BackupId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            tools.Files.DeleteDirectory(staging);
        }

        report.Working("Stopping the parts of GitLab that use the database …");
        await gitlab.StopApplicationAsync(cancellationToken).ConfigureAwait(false);

        report.Working("GitLab is restoring the backup. This takes a while when there is a lot in it …");
        var digest = await gitlab.RestoreBackupAsync(manifest.BackupId, null, cancellationToken).ConfigureAwait(false);

        foreach (var line in digest.Progress)
        {
            report.Detail(line);
        }

        if (digest.ExpectedErrors > 0)
        {
            report.Info("GitLab's restore program printed " + StepTools.Number(digest.ExpectedErrors)
                + " line(s) like \"ERROR: must be owner of extension …\". They are expected: the restore may not alter those parts of the database "
                + "and does not need to. GitLab's documentation says the backup is restored successfully in spite of them.");
        }

        if (digest.OtherErrors.Count > 0)
        {
            report.Warning("GitLab's restore program reported " + StepTools.Number(digest.OtherErrors.Count)
                + " error(s) while it worked; the check in the next step shows whether they matter. The first: " + digest.OtherErrors[0]);

            foreach (var line in digest.OtherErrors)
            {
                report.Detail(line);
            }
        }
        await gitlab.MarkRestoredAsync(manifest.BackupId, cancellationToken).ConfigureAwait(false);

        report.Working("Refreshing the database's statistics …");
        var analyze = await gitlab.AnalyzeDatabaseAsync(cancellationToken).ConfigureAwait(false);

        if (!analyze.Ok)
        {
            report.Detail("The database's statistics could not be refreshed; GitLab does that by itself over time. " + analyze.Tail(2));
        }

        var cleanUp = await gitlab.RemoveBackupAsync(manifest.BackupId, cancellationToken).ConfigureAwait(false);

        if (!cleanUp.Ok)
        {
            report.Detail("The archive could not be removed from the container again: " + cleanUp.Tail(2));
        }

        report.Working("Restarting GitLab …");
        await gitlab.RestartAsync(cancellationToken).ConfigureAwait(false);
        await StepTools.WaitUntilReadyAsync(tools, target, report, "GitLab is starting with the restored data.", cancellationToken).ConfigureAwait(false);

        if (session.Job == JobKind.Restore)
        {
            session.RecordChange(
                "Restored " + StepTools.Describe(set) + " into GitLab on this computer.",
                "A restore cannot be taken back. To return to another state, restore another backup.");
        }

        return StepResult.Done(StepTools.Describe(set)[..1].ToUpperInvariant() + StepTools.Describe(set)[1..] + " was restored.");
    }
}

/// <summary>
/// Checks a restored GitLab: can it read everything it stores encrypted, and does it hold
/// what the backup said it held. This is the difference between "the restore ran" and
/// "the restore worked".
/// </summary>
public sealed class VerifyStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Verify;

    public string Title => "Check the result";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var set = session.RequireBackup();
        var manifest = set.Manifest ?? throw new NeedsYouException("The chosen backup has no readable manifest. Choose another one.");
        var testing = session.Job == JobKind.RestoreTest;
        var gitlab = tools.GitLab(tools.Target(session));
        var problems = new List<string>();

        // A GitLab that was restored on an earlier day has been worked in since. What it
        // holds now is not what the backup recorded, and that is not a fault.
        var earlier = !testing && session.AlreadyRestored;

        report.Working("Asking GitLab whether it can read everything it stores encrypted …");
        var unreadable = await gitlab.UnreadableSecretsAsync(cancellationToken).ConfigureAwait(false);

        if (unreadable > 0)
        {
            problems.Add(StepTools.Number(unreadable) + " encrypted value(s) cannot be read: the secrets file does not belong to this data.");
        }
        else
        {
            report.Success("Every encrypted value - CI variables, two-factor secrets, tokens - can be read.");
        }

        report.Working("Counting what the restored GitLab holds. This takes up to a minute …");
        var found = await gitlab.CountsAsync(cancellationToken).ConfigureAwait(false);
        var expected = earlier ? found : new InstanceCounts(manifest.Projects, manifest.Users, manifest.Variables);

        session.Restore = new RestoreReport(expected, found, unreadable);

        if (earlier)
        {
            report.Info("This GitLab was restored earlier and may have been worked in since, so it is not compared with the backup.");
        }
        else
        {
            Compare("project(s)", expected.Projects, found.Projects, problems, report);
            Compare("user(s)", expected.Users, found.Users, problems, report);
            Compare("CI variable(s)", expected.Variables, found.Variables, problems, report);
        }

        report.Working("Running GitLab's own check …");

        foreach (var line in (await gitlab.SelfCheckAsync(cancellationToken).ConfigureAwait(false)).Take(10))
        {
            report.Warning("GitLab's own check reports: " + line);
        }

        var ok = problems.Count == 0;
        var message = ok
            ? (earlier ? "GitLab holds " : "The backup restores: ") + StepTools.Number(found.Projects) + " project(s), " + StepTools.Number(found.Users)
              + " user(s), and every encrypted value can be read."
            : string.Join(" ", problems);

        if (testing)
        {
            Note(new LastRestoreTest(tools.Timeline.UtcNow, ok, message, set.Name));
        }

        if (ok)
        {
            return StepResult.Done(message);
        }

        return StepResult.Failed(message + (testing && session.TestUrl is not null
            ? " The test copy is still running at " + session.TestUrl + " so you can look. Start the test again to remove it."
            : string.Empty));
    }

    private static void Compare(string what, int expected, int found, List<string> problems, IStepReporter report)
    {
        if (expected < 0)
        {
            report.Info("The backup did not record a number of " + what + "; the restored GitLab has " + StepTools.Number(found) + ".");
        }
        else if (expected != found)
        {
            problems.Add("The backup recorded " + StepTools.Number(expected) + " " + what + "; the restored GitLab has " + StepTools.Number(found) + ".");
        }
        else
        {
            report.Success(StepTools.Number(found) + " " + what + ", as recorded in the backup.");
        }
    }

    private void Note(LastRestoreTest result)
    {
        try
        {
            tools.Files.WriteAllText(tools.Locations.LastRestoreTestFile, result.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The overview page then simply shows no last test.
        }
    }
}
