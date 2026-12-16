using System.Text;
using System.Text.Json;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;

namespace Luotsi.Cli.Artifacts;

internal static class ReplayDemo
{
    internal const string Schema = "luotsi-replay-demo.v1";
    internal const string Screenshot = "screen-state-fallback.png";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private const string Failure = "UI hierarchy dump was empty or invalid XML.";
    private const string Comparison = "Synthetic pass: screen-state returned a readable hierarchy. No device fix was verified.";

    public static bool Matches(CliOptions options) =>
        string.Equals(options.Command, "replay", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(options.Arguments.FirstOrDefault(), "demo", StringComparison.OrdinalIgnoreCase);

    public static ArtifactSession Create(CliOptions options, IFileSystem files)
    {
        if (options.Arguments.Count != 1 || options.HasFlag("last") || options.HasFlag("check"))
        {
            throw new UsageException("Use luotsi replay demo [--artifacts <directory>] [--human].");
        }

        var root = Path.Join(Path.GetFullPath(options.Get("artifacts") ?? "luotsi-demo"), Guid.NewGuid().ToString("N"));
        files.CreateDirectory(root);
        return ArtifactSession.AttachExisting(root, files);
    }

    public static async Task<object> WriteAsync(ArtifactSession artifacts, IFileSystem files)
    {
        // Only the reviewed PNG and selected public command fields are shipped.
        await using (var source = typeof(ReplayDemo).Assembly.GetManifestResourceStream(Screenshot)
            ?? throw new InvalidOperationException("The bundled replay screenshot is missing."))
        await using (var output = artifacts.OpenArtifactWrite(Screenshot, overwrite: false))
        {
            await source.CopyToAsync(output).ConfigureAwait(false);
        }

        await WriteSessionAsync(files, artifacts.Root, "recorded", "2026-05-20T17:44:05.6664049Z",
            "2026-05-20T17:44:19.2403594Z", Failure, false).ConfigureAwait(false);
        await WriteSessionAsync(files, artifacts.Root, "synthetic", "2026-05-20T17:45:00Z",
            "2026-05-20T17:45:01Z", Comparison, true).ConfigureAwait(false);
        await artifacts.RefreshIndexAsync().ConfigureAwait(false);

        return new
        {
            schema = Schema,
            failed_action = "screen-state",
            recorded_failure = Failure,
            screenshot = Screenshot,
            screenshot_context = "Recorded fallback showing Commands. Separate capture, exact time unknown.",
            comparison = Comparison,
            provenance = "Log and timeline reconstructed from recorded timestamps and an error excerpt.",
            recorded_log = "recorded/command.log",
            recorded_timeline = "recorded/session-timeline.jsonl",
            synthetic_log = "synthetic/command.log",
            synthetic_timeline = "synthetic/session-timeline.jsonl",
            index_html_path = Path.Join(artifacts.Root, ArtifactSession.ArtifactHtmlIndexFileName),
            execution_evidence = "inconclusive",
            recommended_next_action_command = $"luotsi replay open --dry-run --artifacts {ArtifactIndexPaths.Quote(artifacts.Root)}"
        };
    }

    private static async Task WriteSessionAsync(IFileSystem files, string root, string source,
        string startedAt, string endedAt, string message, bool passed)
    {
        var directory = Path.Join(root, source);
        files.CreateDirectory(directory);
        var outcome = passed ? "passed" : "failed";
        var type = "demo_" + outcome;
        var timeline = JsonSerializer.Serialize(new { type = "demo_started", source, occurred_at = startedAt, action = "screen-state" })
            + "\n" + JsonSerializer.Serialize(new { type, source, occurred_at = endedAt, action = "screen-state", status = outcome, message }) + "\n";
        var log = $"{startedAt} [{source}] screen-state started\n{endedAt} [{source}] {outcome} {message}\n";
        var metadata = JsonSerializer.Serialize(new
        {
            schema = "luotsi-session-replay.v1", sessionKind = "demo", sessionId = source + "-screen-state",
            startedAt, endedAt, reason = outcome, exitCode = passed ? 0 : 1, eventCount = 2,
            timelineFileName = "session-timeline.jsonl", eventTypes = new[] { "demo_started", type }
        });
        await files.WriteAllTextAsync(Path.Join(directory, "command.log"), log, Utf8).ConfigureAwait(false);
        await files.WriteAllTextAsync(Path.Join(directory, "session-timeline.jsonl"), timeline, Utf8).ConfigureAwait(false);
        await files.WriteAllTextAsync(Path.Join(directory, "session-replay.json"), metadata, Utf8).ConfigureAwait(false);
    }
}
