using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Models;
using Luotsi.Cli.Scenarios;

namespace Luotsi.Cli.Cli.Envelope;

// Construct argv from typed results only. Display commands and restored packet hints are untrusted text.
internal sealed record CommandContinuation(
    string Outcome, string Reason, string[] SideEffects, string[] Prerequisites,
    string? Executable = null, string[]? Arguments = null)
{
    internal static CommandContinuation? Select(CommandEnvelope envelope) => envelope.Data switch
    {
        ActionPolicyDenialResult denial => ForPolicyDenial(denial),
        _ when !envelope.Ok && string.Equals(envelope.Error?.Category, "policy_denied", StringComparison.OrdinalIgnoreCase) =>
            ForPolicyDenial(ExtractFailurePolicyDenialReason(envelope)),
        ScenarioRunBatchResult { Governance.Kind: "policy_denied" } batch =>
            ForPolicyDenial(ExtractBatchPolicyDenialReason(batch)),
        ScenarioRunFailureData { Governance.Kind: "policy_denied" } failure =>
            ForPolicyDenial(ExtractScenarioFailurePolicyDenialReason(failure, envelope.Error?.Message)),
        DoctorResult doctor => doctor.Ready ? Done("Device checks passed.") : Input(doctor.ReadinessPlan.Summary),
        ScenarioRunFailureData or ScenarioRunResult => Packet(envelope.Artifacts.ArtifactRoot),
        RunSummaryResult packet => Runnable("Validate the written packet.", [], ["Readable run summary"],
            ["replay", "packet", "--artifacts", packet.ArtifactRoot, "--check"], packet.ArtifactRoot),
        RunSummaryCheckResult when !envelope.Ok => Input("Review the failed or inconclusive evidence gate."),
        RunSummaryCheckResult => Done("Packet check finished. Inspect the verdict and execution evidence."),
        RetentionResult { Status: "completed", BudgetMet: true } => Done("Reviewed retention plan completed."),
        RetentionResult => Input("Review the inventory, protected evidence and any pending cleanup before proceeding."),
        ArtifactVerifyResult { Status: "valid" } verified => Runnable(
            "Preview intake against these exact package bytes.", [], ["Same package and working directory", "Unused destination"],
            ["artifacts", "intake", verified.Package, "--output", verified.SuggestedOutputDirectory,
                "--sha256", verified.Sha256, "--dry-run", .. verified.LabSafeRequired ? new[] { "--require-lab-safe" } : Array.Empty<string>()],
            verified.Package, verified.SuggestedOutputDirectory),
        ArtifactVerifyResult => Input("Resolve the package verification blockers before intake."),
        ArtifactIntakeResult { DryRun: true } => Input("Review the destination and disclosure before authorizing extraction."),
        ArtifactIntakeResult { Status: not "restored" } => Input("Resolve intake blockers before replay."),
        ArtifactIntakeResult { Manifest.SupportExport: not null } => Done("Review support-summary.json. Full replay requires the original root."),
        ArtifactIntakeResult intake => Packet(intake.OutputDirectory),
        _ when !envelope.Ok && envelope.Command is "run" && envelope.Error?.Category != "usage_error" => Packet(envelope.Artifacts.ArtifactRoot),
        _ when !envelope.Ok => Input("Resolve the reported error before retrying."),
        _ => null
    };

    internal static CommandContinuation Doctor(DoctorDeviceGuidanceResult guidance, string? package)
    {
        if (guidance.Status != "ready_to_select") return Input(guidance.Summary);
        var serial = guidance.Devices.Single(d => string.Equals(d.Status, "device", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(d.Serial)).Serial!;
        string[] optional = string.IsNullOrWhiteSpace(package) ? [] : ["--package", package];
        return Runnable("Check the only online device.", ["Query ADB and device readiness"], ["Authorized device", "Same ADB environment"],
            ["doctor", "--device", serial, .. optional], [serial, .. optional.Skip(1)]);
    }

    internal static CommandContinuation Packet(string root, bool inspect = false) =>
        Runnable("Build a local evidence packet.", ["Write run-summary.json and run-summary.md"],
            ["Readable evidence and writable artifact root", "Same working directory",
                .. inspect ? new[] { "Wait for inspect to exit" } : Array.Empty<string>()],
            ["replay", "packet", "--artifacts", root], root);

    private static CommandContinuation Runnable(string reason, string[] effects, string[] prerequisites, string[] args, params string[] values) =>
        values.Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith('-') ||
            value.IndexOfAny(['<', '>', '{', '}', '\0', '\r', '\n']) >= 0)
            ? Input("Supply concrete option values and paths before continuing.")
            : new("runnable", reason, effects, prerequisites, "luotsi", args);

    internal static CommandContinuation ForPolicyDenial(ActionPolicyDenialResult denial)
    {
        ArgumentNullException.ThrowIfNull(denial);
        return new(
            "needs_input",
            denial.Reason,
            [],
            denial.Prerequisites.Count > 0 ? denial.Prerequisites.ToArray() : ["Operator policy decision"]);
    }

    internal static CommandContinuation ForPolicyDenial(string? reason) =>
        new(
            "needs_input",
            string.IsNullOrWhiteSpace(reason) ? "Action blocked by active permission policy." : reason,
            [],
            BuildPolicyDenialPrerequisites(reason));

    private static string? ExtractFailurePolicyDenialReason(CommandEnvelope envelope) =>
        envelope.Data is ScenarioRunFailureData failure
            ? ExtractScenarioFailurePolicyDenialReason(failure, envelope.Error?.Message)
            : envelope.Error?.Message;

    private static string? ExtractBatchPolicyDenialReason(ScenarioRunBatchResult batch)
    {
        var reasons = new List<string>();
        foreach (var scenario in batch.Scenarios)
        {
            if (!string.Equals(scenario.Status, "failed", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var reason = scenario.Data is not null
                ? ExtractScenarioFailurePolicyDenialReason(scenario.Data, scenario.Error?.Message)
                : string.Equals(scenario.Error?.Category, "policy_denied", StringComparison.OrdinalIgnoreCase)
                    ? scenario.Error?.Message
                    : null;

            if (!string.IsNullOrWhiteSpace(reason) && !reasons.Contains(reason, StringComparer.Ordinal))
            {
                reasons.Add(reason);
            }
        }

        if (reasons.Count > 0)
        {
            return string.Join("; ", reasons);
        }

        return batch.Governance?.Summary;
    }

    private static string? ExtractScenarioFailurePolicyDenialReason(ScenarioRunFailureData failure, string? fallback)
    {
        var failedStepIndex = failure.FailedStep.Index - 1;
        if (failedStepIndex >= 0 &&
            failedStepIndex < failure.Steps.Count &&
            failure.Steps[failedStepIndex].Error is { } stepError &&
            string.Equals(stepError.Category, "policy_denied", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(stepError.Message))
        {
            return stepError.Message;
        }

        return !string.IsNullOrWhiteSpace(fallback) ? fallback : failure.Governance?.Summary;
    }

    private static string[] BuildPolicyDenialPrerequisites(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ["Provide explicit policy consent such as --allow-high-impact, --allow-actions, or --allow-packages before retrying."];
        }

        var prerequisites = new List<string>();
        if (reason.Contains("--allow-high-impact", StringComparison.Ordinal))
        {
            prerequisites.Add("Operator consent or policy update: --allow-high-impact");
        }

        if (reason.Contains("--allow-actions", StringComparison.Ordinal))
        {
            prerequisites.Add("Operator consent or policy update: --allow-actions");
        }

        if (reason.Contains("--allow-packages", StringComparison.Ordinal) ||
            reason.Contains("foreground package", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("target package", StringComparison.OrdinalIgnoreCase))
        {
            prerequisites.Add("Ensure target package matches --allow-packages and foreground app before retrying.");
        }

        if (reason.Contains("--deny-actions", StringComparison.Ordinal))
        {
            prerequisites.Add("Remove the blocked action from --deny-actions if intended.");
        }

        if (reason.Contains("--max-policy-actions", StringComparison.Ordinal))
        {
            prerequisites.Add("Increase --max-policy-actions or reduce mutating steps.");
        }

        if (reason.Contains("--max-policy-duration-sec", StringComparison.Ordinal))
        {
            prerequisites.Add("Increase --max-policy-duration-sec before retrying.");
        }

        if (prerequisites.Count == 0)
        {
            prerequisites.Add("Provide explicit policy consent such as --allow-high-impact, --allow-actions, or --allow-packages before retrying.");
        }

        return prerequisites.ToArray();
    }

    private static CommandContinuation Input(string reason) => new("needs_input", reason, [], ["Operator decision"]);
    private static CommandContinuation Done(string reason) => new("terminal", reason, [], []);
}
