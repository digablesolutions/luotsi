using System.Text.Json;
using Luotsi.Cli.Cli;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class AppTests
{
    [Theory]
    [InlineData("--last")]
    [InlineData("--check")]
    [InlineData("extra")]
    public async Task ReplayDemo_Rejects_Existing_Session_Arguments(string argument)
    {
        var console = new FakeConsole();
        var app = new App(new AppDependencies { Console = console, FileSystem = new FakeFileSystem() });
        Assert.NotEqual(0, await app.RunAsync(["replay", "demo", argument]));
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task ReplayDemo_Creates_Independent_Offline_Examples_Without_Execution_Credit()
    {
        var console = new FakeConsole();
        var files = new FakeFileSystem();
        var app = new App(new AppDependencies { Console = console, FileSystem = files });
        string[] command = ["replay", "demo", "--artifacts", "space in parent"];
        Assert.Equal(0, await app.RunAsync(command));
        using var demo = console.ParseSingleOutputAsJson();
        var root = demo.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var data = demo.RootElement.GetProperty("data");
        Assert.Equal("screen-state", data.GetProperty("failed_action").GetString());
        Assert.Contains("Synthetic pass", data.GetProperty("comparison").GetString());
        Assert.Contains("replay open --dry-run", data.GetProperty("recommended_next_action_command").GetString());
        var png = await files.ReadAllBytesAsync(Path.Join(root, "screen-state-fallback.png"));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        foreach (var source in new[] { "recorded", "synthetic" })
        {
            var log = await files.ReadAllTextAsync(Path.Join(root, source, "command.log"));
            var timeline = await files.ReadAllTextAsync(Path.Join(root, source, "session-timeline.jsonl"));
            var events = timeline.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, events.Length);
            foreach (var line in events)
            {
                using var item = JsonDocument.Parse(line);
                Assert.Equal(source, item.RootElement.GetProperty("source").GetString());
                Assert.Contains(item.RootElement.GetProperty("occurred_at").GetString()!, log);
            }
        }

        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync([.. command, "--human"]));
        Assert.Contains(console.OutputLines, line => line.Contains("Synthetic pass", StringComparison.Ordinal));
        Assert.DoesNotContain(console.OutputLines, line => line.Contains(root, StringComparison.Ordinal));

        Assert.Equal(0, await app.RunAsync(["replay", "open", "--dry-run", "--artifacts", root]));
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root, "--check"]));
        using var check = console.ParseSingleOutputAsJson();
        var result = check.RootElement.GetProperty("data");
        Assert.Equal(2, result.GetProperty("session_count").GetInt32());
        Assert.Equal(1, result.GetProperty("failure_count").GetInt32());
        Assert.Equal("inconclusive", result.GetProperty("execution_evidence").GetString());
        Assert.Contains("Why did screen-state fail?", await files.ReadAllTextAsync(Path.Join(root, "index.html")));
    }
}
