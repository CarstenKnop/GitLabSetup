using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Wizard.Steps;

/// <summary>
/// Looks at the computer: is it one GitLab can run on at all? Nothing is changed. A
/// computer that is too small is told so here, before anything is downloaded.
/// </summary>
public sealed class MachineStep(Toolbox tools) : ISetupStep
{
    public string Id => StepIds.Machine;

    public string Title => "Check this computer";

    public bool CanSkip => false;

    public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        report.Working("Looking at this computer …");

        var machine = tools.Machine.Read(tools.Locations.HomeFolder);
        var findings = MachineCheck.Evaluate(machine);

        session.Machine = machine;
        session.Findings = findings;

        foreach (var finding in findings)
        {
            if (finding.Level == FindingLevel.Good)
            {
                report.Success(finding.Text);
            }
            else
            {
                report.Warning(finding.Text);
            }
        }

        var blockers = findings.Where(finding => finding.Level == FindingLevel.Blocker).Select(finding => finding.Text).ToList();

        if (blockers.Count > 0)
        {
            return Task.FromResult(StepResult.Failed(
                "GitLab cannot run on this computer as it is. " + string.Join(" ", blockers)));
        }

        var warnings = findings.Count(finding => finding.Level == FindingLevel.Warning);

        return Task.FromResult(StepResult.Done(warnings == 0
            ? "This computer can run GitLab."
            : "This computer can run GitLab, with the reservations listed under \"What happened\"."));
    }
}
