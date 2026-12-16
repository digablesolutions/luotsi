using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli.Envelope;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Cli.Replay;

internal sealed class ReplayEvidenceGate(IFileSystem files)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Policy(string Target, string Assertion, int MaxAgeSeconds, string TimelineSha256,
        string ScreenState, string? ScreenSha256, string ExpectedText);

    public async Task<ReplayGateResult> EvaluateAsync(string policyPath, RunSummaryCheckResult packet)
    {
        var policy = await ReadPolicyAsync(policyPath).ConfigureAwait(false);
        var result = new ReplayGateResult("inconclusive", "valid", packet.ExecutionEvidence,
            policy.Assertion, SessionReplayArtifacts.TimelineFileName, policy.ScreenState);
        if (packet.SessionCount != 1 || packet.ExecutionEvidence != "observed")
        {
            return result with { Reason = "Expected one executed scenario." };
        }

        try
        {
            var root = packet.ArtifactRoot;
            var summary = new SessionReplaySummaryReader(root, files)
                .TryRead(SessionReplayArtifacts.MetadataFileName, requireSiblingTimeline: true);
            if (summary is not { SessionKind: "run", TimelinePath: SessionReplayArtifacts.TimelineFileName })
            {
                return result with { Reason = "Expected a scenario session at the packet root." };
            }

            var bytes = await files.ReadAllBytesAsync(Path.Join(root, summary.TimelinePath)).ConfigureAwait(false);
            if (!Matches(bytes, policy.TimelineSha256))
            {
                return result with { TimelineIntegrity = "mismatch", Reason = "Timeline digest mismatch." };
            }

            result = result with { TimelineIntegrity = "matched" };
            var events = ReadEvents(bytes);
            if (events.Count < 3 || events.Count != summary.EventCount ||
                Text(events[0], "type") != "scenario_run_started" || Text(events[^1], "type") != "scenario_run_ended" ||
                events.Count(e => Text(e, "type") is "scenario_run_started" or "scenario_run_ended") != 2)
            {
                return result with { Reason = "Incomplete or ambiguous run boundaries." };
            }

            if (summary.Target != policy.Target || Text(events[0], "path") != policy.Target ||
                Text(events[^1], "path") != policy.Target)
            {
                return result with { Target = "mismatch", Reason = "Scenario path differs from policy." };
            }

            result = result with { Target = "matched" };
            var end = events[^1].GetProperty("occurred_at").GetDateTimeOffset();
            var age = packet.CheckedAt - end;
            if (end != summary.EndedAt || age < TimeSpan.Zero || age.TotalSeconds > policy.MaxAgeSeconds)
            {
                return result with { Freshness = "outside_window", Reason = "Run end is stale, inconsistent or in the future." };
            }

            result = result with { Freshness = "current" };
            var assertions = events.Where(e => Text(e, "step") == policy.Assertion && Text(e, "action") == "waitVisible"
                && Text(e, "type") is "scenario_step_passed" or "scenario_step_failed" or "scenario_step_continued_on_error").ToArray();
            if (assertions.Length != 1 || Text(assertions[0], "file") != policy.Target)
            {
                return result with { Reason = "Expected one matching waitVisible result." };
            }

            var assertion = assertions[0];
            if (!assertion.TryGetProperty("evidence", out var evidence) ||
                !Matches(System.Text.Encoding.UTF8.GetBytes(policy.ExpectedText), Text(evidence, "expected_text_sha256") ?? ""))
            {
                return result with { Reason = "The assertion text is unavailable or differs from policy." };
            }
            var observed = assertion.GetProperty("occurred_at").GetDateTimeOffset();
            if (observed > end || observed < events[0].GetProperty("occurred_at").GetDateTimeOffset() ||
                (packet.CheckedAt - observed).TotalSeconds > policy.MaxAgeSeconds)
            {
                return result with { Freshness = "outside_window", Reason = "Assertion timestamp is outside the accepted window." };
            }

            if (Text(assertion, "type") != "scenario_step_passed")
            {
                if (evidence.TryGetProperty("visibility_timeout", out var timeout) && timeout.ValueKind == JsonValueKind.True &&
                    assertion.TryGetProperty("error", out var error) && Text(error, "type") == "System.TimeoutException")
                {
                    return result with { Verdict = "failed", AssertionOutcome = "failed", Reason = "The visibility assertion timed out." };
                }
                return result with { Reason = "The assertion stopped without a witnessed timeout." };
            }

            if (Text(assertion, "status") != "passed" || assertion.TryGetProperty("error", out _))
            {
                return result with { Reason = "Inconsistent assertion outcome." };
            }

            result = result with { AssertionOutcome = "passed" };
            if (packet.FailureCount != 0 || summary.ExitCode != 0 || Text(events[^1], "status") != "passed" ||
                events.Any(e => Text(e, "type") is "scenario_step_failed" or "scenario_step_continued_on_error"))
            {
                return result with { Reason = "The scenario did not finish cleanly." };
            }

            var captures = events.Where(e => Text(e, "type") == "scenario_step_passed" &&
                Text(e, "action") == "captureArtifacts" && Text(e, "file") == policy.Target &&
                e.TryGetProperty("evidence", out var recorded) && Text(recorded, "screen_state") == policy.ScreenState).ToArray();
            if (captures.Length != 1 || events.IndexOf(captures[0]) <= events.IndexOf(assertion) ||
                Text(captures[0], "status") != "passed" || captures[0].TryGetProperty("error", out _))
            {
                return result with { Reason = "Expected one successful matching capture after the assertion." };
            }
            var captured = captures[0].GetProperty("occurred_at").GetDateTimeOffset();
            if (captured < observed || captured > end)
            {
                return result with { Reason = "Capture timestamp is outside the assertion window." };
            }

            if (policy.ScreenSha256 is null)
            {
                return result with { Reason = "Missing trusted screen-state digest." };
            }

            var capture = await files.ReadAllBytesAsync(Path.Join(root, policy.ScreenState)).ConfigureAwait(false);
            if (!Matches(capture, policy.ScreenSha256))
            {
                return result with { ScreenIntegrity = "mismatch", Reason = "Screen-state digest mismatch." };
            }
            result = result with { ScreenIntegrity = "matched" };
            using var stream = new MemoryStream(capture);
            using var state = JsonDocument.Parse(stream);
            if (!state.RootElement.GetProperty("elements").EnumerateArray().Any(e => Text(e, "text") == policy.ExpectedText))
            {
                return result with { RequiredEvidence = "missing_text", Reason = "Expected text absent from screen state." };
            }

            return result with { Verdict = "passed", RequiredEvidence = "confirmed", Reason = "Assertion and captured text confirmed." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            return result with { Reason = "Missing, malformed or unreadable run evidence." };
        }
    }

    private async Task<Policy> ReadPolicyAsync(string path)
    {
        try
        {
            var policy = JsonSerializer.Deserialize<Policy>(await files.ReadAllTextAsync(path).ConfigureAwait(false), AppCommandJson.Options);
            if (policy is not null && !string.IsNullOrWhiteSpace(policy.Target) && !string.IsNullOrWhiteSpace(policy.Assertion) &&
                !string.IsNullOrWhiteSpace(policy.ExpectedText) && policy.MaxAgeSeconds > 0 &&
                policy.ScreenState is { Length: > 0 } name && name.EndsWith("-screen-state.json", StringComparison.Ordinal) &&
                name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && IsHash(policy.TimelineSha256) &&
                (policy.ScreenSha256 is null || IsHash(policy.ScreenSha256)))
            {
                return policy;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or KeyNotFoundException)
        {
            throw new UsageException("Cannot read strict evidence policy. Supply a readable policy JSON file.");
        }
        throw new UsageException("Expected target, assertion, max_age_seconds, timeline_sha256, screen_state, expected_text and optional screen_sha256.");
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool Matches(byte[] bytes, string hash) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) ? value.GetString() : null;

    private static List<JsonElement> ReadEvents(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes));
        var events = new List<JsonElement>();
        while (reader.ReadLine() is { } line)
        {
            events.Add(JsonSerializer.Deserialize<JsonElement>(line));
        }
        return events;
    }
}
