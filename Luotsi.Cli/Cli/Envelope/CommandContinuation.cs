using Luotsi.Cli.Artifacts;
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

    private static CommandContinuation Input(string reason) => new("needs_input", reason, [], ["Operator decision"]);
    private static CommandContinuation Done(string reason) => new("terminal", reason, [], []);
}
