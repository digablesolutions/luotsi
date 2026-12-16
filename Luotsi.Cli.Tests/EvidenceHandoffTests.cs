using System.IO.Compression;
using System.Text.Json;
using Luotsi.Cli.Cli;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class AppTests
{
    [Theory]
    [InlineData("<artifact-root>")]
    [InlineData("dir/{run}")]
    [InlineData("--last")]
    [InlineData("dir\nname")]
    public void PacketContinuation_RequiresConcreteRoot(string root)
    {
        var action = Luotsi.Cli.Cli.Envelope.CommandContinuation.Packet(root);
        Assert.Equal("needs_input", action.Outcome);
        Assert.Null(action.Executable);
        Assert.Null(action.Arguments);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RunAsync_Artifacts_Report_Text_Only_Coverage_Throughout_Handoff(bool media, bool other)
    {
        const string root = "/tmp/coverage";
        const string zip = "/tmp/coverage.zip";
        var console = new FakeConsole();
        var files = new FakeFileSystem();
        files.CreateDirectory(root);
        files.AddFile(Path.Join(root, "log.txt"), "password=private-value");
        if (media)
        {
            files.AddFile(Path.Join(root, "screen.PNG"), "private-image");
            files.AddFile(Path.Join(root, "recording.mp4"), "private-video");
            files.AddFile(Path.Join(root, "animation.gif"), "private-image");
            files.AddFile(Path.Join(root, "raw.h264"), "private-video");
        }
        if (other)
        {
            files.AddFile(Path.Join(root, "unknown.bin"), "private-binary");
        }

        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        string[] pack = ["artifacts", "pack", root, "--output", zip, "--redact", "lab-safe"];
        string[] verify = ["artifacts", "verify", zip, "--require-lab-safe"];
        string[][] steps = [[.. pack, "--dry-run"], pack, verify,
            ["artifacts", "intake", zip, "--require-lab-safe", "--output", "/tmp/restored", "--write-readme"]];
        foreach (var step in steps)
        {
            console.OutputLines.Clear();
            Assert.Equal(0, await app.RunAsync(step));
            using var envelope = console.ParseSingleOutputAsJson();
            var policy = envelope.RootElement.GetProperty("data").GetProperty("manifest").GetProperty("redaction");
            Assert.Equal("text_only", policy.GetProperty("scope").GetString());
            Assert.Equal("counted", policy.GetProperty("coverage").GetString());
            Assert.Equal(media ? 4 : 0, policy.GetProperty("unreviewed_media_count").GetInt32());
            Assert.Equal(other ? 1 : 0, policy.GetProperty("other_uninspected_count").GetInt32());
            Assert.Equal(media || other, policy.TryGetProperty("warning", out _));
            Assert.DoesNotContain("private-", policy.GetRawText(), StringComparison.Ordinal);
        }

        Assert.Equal("password=private-value", await files.ReadAllTextAsync(Path.Join(root, "log.txt")));
        var readme = await files.ReadAllTextAsync(Path.Join("/tmp/restored", "artifact-intake.md"));
        Assert.Equal(media || other, readme.Contains("Review before sharing", StringComparison.Ordinal));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync([.. verify, "--human"]));
        Assert.Contains("  scope: text_only", console.OutputLines);
        Assert.Equal(media || other, console.OutputLines.Any(line => line.Contains("Review before sharing", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task RunAsync_ArtifactsVerify_Distinguishes_Legacy_Coverage_From_Claimed_Zero(bool claimsZero, int textCount)
    {
        const string zip = "/tmp/older.zip";
        var files = new FakeFileSystem();
        var console = new FakeConsole();
        var counts = claimsZero ? ""","unreviewed_media_count":0,"other_uninspected_count":0""" : "";
        await using (var stream = files.OpenWrite(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            archive.CreateEntry("capture.png");
            using var writer = new StreamWriter(archive.CreateEntry("luotsi-artifact-package.json").Open());
            writer.Write($$"""
                {
                  "schema":"luotsi-artifact-package.v1","run_id":"old","created_at":"2026-01-01T00:00:00Z",
                  "source_file_count":1,"category_counts":{},"recommended_commands":[],"files":["capture.png"],
                  "redaction":{"mode":"lab-safe","redacted_file_count":0,"text_file_count":{{textCount}}{{counts}}}
                }
                """);
        }

        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        Assert.Equal(0, await app.RunAsync(["artifacts", "verify", zip, "--require-lab-safe"]));
        using var envelope = console.ParseSingleOutputAsJson();
        var policy = envelope.RootElement.GetProperty("data").GetProperty("manifest").GetProperty("redaction");
        var counted = claimsZero && textCount == 0;
        Assert.Equal(counted ? "counted" : "unknown", policy.GetProperty("coverage").GetString());
        Assert.Equal(counted, policy.TryGetProperty("unreviewed_media_count", out var media));
        if (counted)
        {
            Assert.Equal(1, media.GetInt32());
        }
        Assert.Contains("Review", policy.GetProperty("warning").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("session-timeline.jsonl")]
    [InlineData("failure-capsule.json")]
    public async Task RunAsync_ReplayPacket_Check_Rejects_Empty_Referenced_Evidence(string evidenceName)
    {
        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        var processRunner = new FakeProcessRunner();
        var root = SeedReplayCapsuleArtifacts(fileSystem);
        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem, ProcessRunner = processRunner });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        var originalSummary = await fileSystem.ReadAllTextAsync(Path.Join(root, "run-summary.json"));
        fileSystem.AddFile(Path.Join(root, evidenceName), "");
        console.OutputLines.Clear();

        Assert.Equal(2, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Contains("empty evidence file", envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(evidenceName, envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(originalSummary, await fileSystem.ReadAllTextAsync(Path.Join(root, "run-summary.json")));
        Assert.Empty(processRunner.Calls);
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData("/tmp/outside.json")]
    [InlineData("../../outside.json")]
    public async Task RunAsync_ReplayPacket_Check_Rejects_Evidence_Outside_Artifact_Root(string evidencePath)
    {
        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        var root = SeedReplayCapsuleArtifacts(fileSystem);
        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));

        var summaryPath = Path.Join(root, "run-summary.json");
        var summary = (await fileSystem.ReadAllTextAsync(summaryPath)).Replace("session-timeline.jsonl", evidencePath, StringComparison.Ordinal);
        fileSystem.AddFile(summaryPath, summary);
        fileSystem.AddFile("/tmp/outside.json", "outside artifact root");
        console.OutputLines.Clear();

        Assert.Equal(2, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Contains("must", envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("inside artifact root", envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("relative-replay-root")]
    [InlineData("/tmp/replay-root")]
    public async Task RunAsync_ReplayPacket_Check_Preserves_Artifact_Root_Path_Spelling(string root)
    {
        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        SeedReplayCapsuleArtifacts(fileSystem, root);
        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        console.OutputLines.Clear();

        Assert.True(await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]) == 0,
            string.Join(Environment.NewLine, console.OutputLines));
    }

    [Fact]
    public async Task RunAsync_ReplayPacket_Check_Rejects_Case_Distinct_Sibling_On_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows path comparison is case-insensitive.
        }

        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        const string root = "/tmp/replay-root";
        SeedReplayCapsuleArtifacts(fileSystem, root);
        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        var summaryPath = Path.Join(root, "run-summary.json");
        var summary = (await fileSystem.ReadAllTextAsync(summaryPath)).Replace(
            "session-timeline.jsonl", "../REPLAY-ROOT/session-timeline.jsonl", StringComparison.Ordinal);
        fileSystem.AddFile(summaryPath, summary);
        fileSystem.AddFile("/tmp/REPLAY-ROOT/session-timeline.jsonl", "outside evidence");
        console.OutputLines.Clear();

        Assert.Equal(2, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Contains("must stay inside artifact root",
            envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/tmp/received")]
    [InlineData("/tmp/received with spaces")]
    [InlineData("/tmp/ää 'one' 代")]
    public async Task RunAsync_ArtifactsIntake_Offers_Regeneration_Before_Relocated_Packet_Check(string restoredRoot)
    {
        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        var processRunner = new FakeProcessRunner();
        var root = SeedReplayCapsuleArtifacts(fileSystem);
        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem, ProcessRunner = processRunner });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        var originalSummary = await fileSystem.ReadAllTextAsync(Path.Join(root, "run-summary.json"));
        const string zip = "/tmp/handoff.zip";
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["artifacts", "pack", root, "--output", zip, "--redact", "lab-safe"]));
        using var packed = console.ParseSingleOutputAsJson();
        var digest = packed.RootElement.GetProperty("data").GetProperty("sha256").GetString()!;
        AssertPreparationBeforeCheck(packed.RootElement.GetProperty("data").GetProperty("manifest").GetProperty("recommended_commands"));
        var originalZip = await fileSystem.ReadAllBytesAsync(zip);
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["artifacts", "verify", zip, "--output", restoredRoot, "--sha256", digest, "--require-lab-safe"]));
        using var verified = console.ParseSingleOutputAsJson();
        Assert.Equal(["artifacts", "intake", zip, "--output", restoredRoot, "--sha256", digest, "--dry-run", "--require-lab-safe"],
            verified.RootElement.GetProperty("continuation").GetProperty("arguments").EnumerateArray().Select(x => x.GetString()));
        AssertPreparationBeforeCheck(verified.RootElement.GetProperty("data").GetProperty("recommended_commands"));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["artifacts", "intake", zip, "--output", restoredRoot, "--sha256", digest, "--require-lab-safe", "--write-readme"]));
        using var intake = console.ParseSingleOutputAsJson();
        Assert.Equal(restoredRoot, intake.RootElement.GetProperty("continuation").GetProperty("arguments")[3].GetString());
        var hints = intake.RootElement.GetProperty("data").GetProperty("recommended_commands").EnumerateArray().ToArray();
        var prepareIndex = Array.FindIndex(hints, x => x.GetProperty("kind").GetString() == "replay_packet");
        var checkIndex = Array.FindIndex(hints, x => x.GetProperty("kind").GetString() == "replay_packet_check");
        Assert.True(prepareIndex >= 0 && checkIndex > prepareIndex);
        var quotedRoot = restoredRoot.Contains(' ') ? $"\"{restoredRoot}\"" : restoredRoot;
        Assert.Equal($"luotsi replay packet --artifacts {quotedRoot}", hints[prepareIndex].GetProperty("command").GetString());
        Assert.Contains("local navigation", hints[prepareIndex].GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Contains("original ZIP", await fileSystem.ReadAllTextAsync(Path.Join(restoredRoot, "artifact-intake.md")), StringComparison.Ordinal);

        // Explicit caller steps, never execution of commands read from the package.
        console.OutputLines.Clear();
        Assert.Equal(2, await app.RunAsync(["replay", "packet", "--artifacts", restoredRoot, "--check"]));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", restoredRoot]));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", restoredRoot, "--check"]));
        Assert.Equal(originalZip, await fileSystem.ReadAllBytesAsync(zip));
        Assert.Equal(originalSummary, await fileSystem.ReadAllTextAsync(Path.Join(root, "run-summary.json")));
        Assert.Empty(processRunner.Calls);
    }

    private static void AssertPreparationBeforeCheck(JsonElement commands)
    {
        var hints = commands.EnumerateArray().ToArray();
        var prepareIndex = Array.FindIndex(hints, x => x.GetProperty("kind").GetString() == "replay_packet");
        var checkIndex = Array.FindIndex(hints, x => x.GetProperty("kind").GetString() == "replay_packet_check");
        Assert.True(prepareIndex >= 0 && checkIndex > prepareIndex);
    }

    [Theory]
    [InlineData("view", "{\"type\":\"view_stats\",\"stats\":{\"decoded_frames\":0}}", "inconclusive")]
    [InlineData("view", "{\"type\":\"view_stats\",\"stats\":{\"decoded_frames\":1}}", "observed")]
    [InlineData("inspect", "{\"type\":\"command_result\",\"ok\":false}", "inconclusive")]
    [InlineData("inspect", "{\"type\":\"screen_snapshot\"}", "observed")]
    [InlineData("discover", "{\"type\":\"command_result\",\"ok\":true}", "observed")]
    public async Task RunAsync_ReplayPacket_Check_Uses_Session_Events(string kind, string line, string expected)
    {
        const string root = "/tmp/events";
        var console = new FakeConsole();
        var files = new FakeFileSystem();
        files.CreateDirectory(root);
        files.AddFile(Path.Join(root, "session-replay.json"), $$"""
            {
              "schema":"luotsi-session-replay.v1","sessionKind":"{{kind}}","sessionId":"test",
              "startedAt":"2026-01-01T10:00:00Z","endedAt":"2026-01-01T10:01:00Z",
              "reason":"completed","exitCode":0,"timelineFileName":"session-timeline.jsonl","eventCount":1
            }
            """);
        files.AddFile(Path.Join(root, "session-timeline.jsonl"), line);
        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal(expected, envelope.RootElement.GetProperty("data").GetProperty("execution_evidence").GetString());
    }

    [Theory]
    [InlineData("empty", "inconclusive", 0)]
    [InlineData("plan", "inconclusive", 0)]
    [InlineData("started", "inconclusive", 0)]
    [InlineData("passed", "observed", 0)]
    [InlineData("failed", "observed", 1)]
    [InlineData("stale", "inconclusive", 0)]
    [InlineData("malformed", "inconclusive", 0)]
    [InlineData("escape", "inconclusive", 0)]
    public async Task RunAsync_ReplayPacket_Check_Allows_No_Evidence_Sessions(string input, string expected, int failures)
    {
        var console = new FakeConsole();
        var fileSystem = new FakeFileSystem();
        const string root = "/tmp/evidence-run";
        fileSystem.CreateDirectory(root);
        var timeline = Path.Join(root, "session-timeline.jsonl");
        if (input == "plan")
        {
            fileSystem.AddFile(Path.Join(root, "plan.json"), """{"steps":[{"action":"tap"}]}""");
        }
        else if (input == "failed")
        {
            SeedReplayCapsuleArtifacts(fileSystem, root);
        }
        else if (input != "empty")
        {
            fileSystem.AddFile(Path.Join(root, "session-replay.json"), """
                {
                  "schema":"luotsi-session-replay.v1","sessionKind":"run","sessionId":"test",
                  "startedAt":"2026-01-01T10:00:00Z","endedAt":"2026-01-01T10:01:00Z",
                  "reason":"completed","exitCode":0,"timelineFileName":"session-timeline.jsonl",
                  "eventCount":2,"eventTypes":["scenario_run_started","scenario_step_passed"]
                }
                """);
            fileSystem.AddFile(timeline, """
                {"type":"scenario_run_started"}
                """ + (input == "started" ? "" : "\n" + """{"type":"scenario_step_passed","action":"tap"}"""));
        }

        var app = new App(new AppDependencies { Console = console, FileSystem = fileSystem });
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        if (input == "malformed")
        {
            fileSystem.AddFile(Path.Join(root, "session-replay.json"), "{");
        }
        else if (input == "escape")
        {
            var metadata = Path.Join(root, "session-replay.json");
            fileSystem.AddFile(metadata, (await fileSystem.ReadAllTextAsync(metadata))
                .Replace("session-timeline.jsonl", "../session-timeline.jsonl", StringComparison.Ordinal));
        }
        else if (input == "stale")
        {
            fileSystem.AddFile(timeline, """{"type":"scenario_step_failed","action":"tap"}""");
        }

        console.OutputLines.Clear();
        string[] check = ["replay", "packet", "--artifacts", root, "--check"];
        Assert.Equal(0, await app.RunAsync(check));
        using var envelope = console.ParseSingleOutputAsJson();
        var data = envelope.RootElement.GetProperty("data");
        Assert.Equal("valid", data.GetProperty("status").GetString());
        Assert.Equal(expected, data.GetProperty("execution_evidence").GetString());
        Assert.Equal(failures, data.GetProperty("failure_count").GetInt32());
        var reason = data.GetProperty("execution_evidence_reason").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync([.. check, "--human"]));
        Assert.Contains($"  execution_evidence: {expected}", console.OutputLines);
        Assert.Contains($"  execution_evidence_reason: {reason}", console.OutputLines);
    }
}
