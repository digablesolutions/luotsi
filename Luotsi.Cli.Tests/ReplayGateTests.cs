using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Luotsi.Cli.Cli;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class AppTests
{
    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"target":"test","screen_state":"../other-screen-state.json"}""")]
    public async Task StrictPacket_Requires_A_Valid_Policy_And_Check(string input)
    {
        var console = new FakeConsole();
        var files = new FakeFileSystem();
        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        var root = Path.GetFullPath("gate input");
        files.CreateDirectory(root);
        files.AddFile("policy.json", input);
        string[] packet = ["replay", "packet", "--artifacts", root];
        Assert.Equal(0, await app.RunAsync(packet));
        Assert.Equal(2, await app.RunAsync([.. packet, "--strict", "policy.json"]));
        Assert.Equal(2, await app.RunAsync([.. packet, "--check", "--strict"]));
        Assert.Equal(2, await app.RunAsync([.. packet, "--check", "--strict", "policy.json"]));
    }

    [Theory]
    [InlineData("passed", 0)]
    [InlineData("timeout", 1)]
    [InlineData("empty", 3)]
    [InlineData("plan", 3)]
    [InlineData("missing-step", 3)]
    [InlineData("wrong-target", 3)]
    [InlineData("stale", 3)]
    [InlineData("future", 3)]
    [InlineData("partial", 3)]
    [InlineData("corrupt", 3)]
    [InlineData("missing-capture", 3)]
    [InlineData("wrong-text", 3)]
    [InlineData("bad-timeline-hash", 3)]
    [InlineData("bad-screen-hash", 3)]
    [InlineData("ambiguous", 3)]
    [InlineData("action-only", 3)]
    [InlineData("transport", 3)]
    [InlineData("transport-timeout", 3)]
    [InlineData("wrong-assertion-text", 3)]
    [InlineData("before", 3)]
    [InlineData("missing-digest", 3)]
    [InlineData("continued", 1)]
    [InlineData("later-failure", 3)]
    public async Task StrictPacket_Checks_Assertion_And_Independent_Evidence(string testCase, int exit)
    {
        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        var console = new FakeConsole();
        var files = new FakeFileSystem();
        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        var root = Path.GetFullPath("gate case");
        const string target = "example.json";
        const string capture = "proof-screen-state.json";
        var endedAt = DateTimeOffset.UtcNow.AddMinutes(testCase switch { "stale" => -30, "future" => 30, _ => -1 });
        var startedAt = endedAt.AddSeconds(-5);
        var failed = testCase is "timeout" or "transport" or "transport-timeout" or "continued";
        var evidence = new { expected_text_sha256 = Hash(testCase == "wrong-assertion-text" ? "Loading" : "READY"), visibility_timeout = testCase is "timeout" or "continued" };
        var step = failed
            ? JsonSerializer.Serialize(new
            {
                type = testCase == "continued" ? "scenario_step_continued_on_error" : "scenario_step_failed", evidence, action = "waitVisible", step = "confirm", file = target,
                occurred_at = startedAt, status = "failed",
                error = new { type = testCase == "transport" ? "System.IO.IOException" : "System.TimeoutException" }
            })
            : JsonSerializer.Serialize(new
            {
                type = "scenario_step_passed", evidence, action = testCase == "action-only" ? "tap" : "waitVisible",
                step = "confirm", file = target, occurred_at = startedAt, status = "passed"
            });
        var events = new List<string>
        {
            JsonSerializer.Serialize(new { type = "scenario_run_started", path = target, occurred_at = startedAt }),
            step
        };
        if (!failed)
        {
            events.Insert(testCase == "before" ? 1 : 2, JsonSerializer.Serialize(new
            {
                type = "scenario_step_passed", action = "captureArtifacts", file = target, status = "passed",
                occurred_at = startedAt, evidence = new { screen_state = capture }
            }));
        }
        if (testCase == "later-failure") events.Add("""{"type":"scenario_step_failed","action":"tap"}""");
        if (testCase == "ambiguous") events.Add(step);
        if (testCase != "partial")
        {
            events.Add(JsonSerializer.Serialize(new
            {
                type = "scenario_run_ended", path = target, occurred_at = endedAt, status = failed ? "failed" : "passed"
            }));
        }
        var timeline = string.Join("\n", events);
        var state = testCase == "corrupt" ? "broken json" : """{"elements":[{"text":"READY"}]}""";
        if (testCase == "wrong-text") state = state.Replace("READY", "CLOSED", StringComparison.Ordinal);
        files.CreateDirectory(root);
        if (testCase == "plan") files.AddFile(Path.Join(root, "plan.json"), "{}");
        if (testCase is not ("empty" or "plan"))
        {
            files.AddFile(Path.Join(root, "session-timeline.jsonl"), timeline);
            files.AddFile(Path.Join(root, "session-replay.json"), JsonSerializer.Serialize(new
            {
                schema = "luotsi-session-replay.v1", sessionKind = "run", sessionId = "one", startedAt, endedAt,
                target, reason = failed ? "error" : "passed", exitCode = failed ? 1 : 0,
                timelineFileName = "session-timeline.jsonl", eventCount = events.Count
            }));
            if (testCase != "missing-capture" && !failed) files.AddFile(Path.Join(root, capture), state);
        }
        files.AddFile("policy.json", JsonSerializer.Serialize(new
        {
            target = testCase == "wrong-target" ? "different.json" : target,
            assertion = testCase == "missing-step" ? "missing" : "confirm", max_age_seconds = 300,
            timeline_sha256 = Hash(testCase == "bad-timeline-hash" ? "wrong" : timeline),
            screen_state = capture, screen_sha256 = testCase == "missing-digest" ? null : Hash(testCase == "bad-screen-hash" ? "wrong" : state),
            expected_text = "READY"
        }));
        string[] packet = ["replay", "packet", "--artifacts", root];
        Assert.Equal(0, await app.RunAsync(packet));
        Assert.Equal(0, await app.RunAsync([.. packet, "--check"]));
        console.OutputLines.Clear();
        string[] strict = [.. packet, "--check", "--strict", "policy.json"];
        var actual = await app.RunAsync(strict);
        using var output = console.ParseSingleOutputAsJson();
        Assert.True(exit == actual, output.RootElement.ToString());
        Assert.Equal(exit == 0, output.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(exit == 0 ? "terminal" : "needs_input",
            output.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
        var gate = output.RootElement.GetProperty("data").GetProperty("evidence_gate");
        var verdict = exit switch { 0 => "passed", 1 => "failed", _ => "inconclusive" };
        Assert.Equal(verdict, gate.GetProperty("verdict").GetString());
        Assert.Equal("valid", gate.GetProperty("structure").GetString());
        console.OutputLines.Clear();
        Assert.Equal(exit, await app.RunAsync([.. strict, "--human"]));
        Assert.Contains("  verdict: " + verdict, console.OutputLines);
    }
}
