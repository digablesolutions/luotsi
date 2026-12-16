using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Luotsi.Cli.Cli;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class AppTests
{
    [Fact]
    public async Task SupportExport_Removes_Unverified_Output_And_Preserves_Source()
    {
        const string zip = "/tmp/partial.zip";
        var files = new FakeFileSystem { FailReadPath = zip };
        var source = Path.Join("/tmp/raw", "private.bin");
        files.AddFile(source, "private");
        var app = new App(new AppDependencies { FileSystem = files, Console = new FakeConsole() });
        Assert.NotEqual(0, await app.RunAsync(["artifacts", "pack", "/tmp/raw", "--output", zip, "--redact", "support"]));
        Assert.Contains(zip, files.DeletedFiles);
        Assert.False(files.FileExists(zip));
        Assert.Equal("private", await files.ReadAllTextAsync(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupportExport_Previews_And_Reopens_Only_Approved_Bytes(bool approve)
    {
        const string root = "/tmp/private-run";
        const string zip = "/tmp/export.zip";
        var files = new FakeFileSystem();
        foreach (var name in new[] { "private.png", "video.mp4", "logcat.txt", "tree.xml", "credentials.json", "raw.bin", "page.html", "session-timeline.jsonl" })
            files.AddFile(Path.Join(root, name), "private-" + name);
        files.AddFile(Path.Join(root, "session-timeline.jsonl"), """{"type":"private"}""");
        files.AddFile(Path.Join(root, "session-replay.json"), """
            {"schema":"luotsi-session-replay.v1","sessionKind":"private","sessionId":"private","startedAt":"2026-01-01T00:00:00Z","endedAt":"2026-01-01T00:00:01Z","reason":"private","exitCode":1,"timelineFileName":"session-timeline.jsonl","eventCount":1,"eventTypes":["private"]}
            """);
        var hash = Convert.ToHexString(SHA256.HashData("private-private.png"u8));
        var console = new FakeConsole();
        var app = new App(new AppDependencies { FileSystem = files, Console = console });
        string[] pack = ["artifacts", "pack", root, "--output", zip, "--redact", "support"];
        Assert.NotEqual(0, await app.RunAsync([.. pack, "--approve-media-sha256", new string('0', 64)]));
        Assert.False(files.FileExists(zip));
        if (approve) pack = [.. pack, "--approve-media-sha256", hash];
        foreach (string[] args in new string[][] { [.. pack, "--dry-run"], pack, ["artifacts", "verify", zip], ["artifacts", "intake", zip, "--output", "/tmp/restored"] })
        {
            console.OutputLines.Clear();
            Assert.Equal(0, await app.RunAsync(args));
            using var json = console.ParseSingleOutputAsJson();
            var export = json.RootElement.GetProperty("data").GetProperty("manifest").GetProperty("support_export");
            var summary = export.GetProperty("sender_declaration");
            Assert.Equal(1, summary.GetProperty("failed_sessions").GetInt32());
            Assert.Equal(approve ? 0 : 1, summary.GetProperty("screenshots_omitted").GetInt32());
            Assert.Equal(1, summary.GetProperty("recordings_omitted").GetInt32());
            Assert.Equal(2, summary.GetProperty("other_omitted").GetInt32());
            Assert.Contains("Full replay", export.GetProperty("warning").GetString());
            if (args.Contains("--dry-run")) Assert.False(files.FileExists(zip));
            if (args[1] == "intake") Assert.Equal("terminal", json.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
            if (args[1] != "pack") Assert.Equal("payload_hashes_verified", export.GetProperty("integrity").GetString());
        }
        Assert.Equal("private-tree.xml", await files.ReadAllTextAsync(Path.Join(root, "tree.xml")));
        using (var archive = new ZipArchive(files.OpenRead(zip)))
        {
            Assert.Equal(approve ? 3 : 2, archive.Entries.Count);
            foreach (var entry in archive.Entries)
            {
                Assert.DoesNotContain("private", entry.FullName);
                using var reader = new StreamReader(entry.Open());
                if (entry.Name == "approved.png") Assert.Equal("private-private.png", await reader.ReadToEndAsync());
                else Assert.DoesNotContain("private", await reader.ReadToEndAsync());
            }
        }

        using (var buffer = new MemoryStream())
        {
            await buffer.WriteAsync(await files.ReadAllBytesAsync(zip));
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Update, true))
            {
                using var entry = archive.GetEntry(approve ? "approved.png" : "support-summary.json")!.Open();
                entry.WriteByte(0);
            }
            using var output = files.OpenWrite(zip);
            buffer.WriteTo(output);
        }
        Assert.NotEqual(0, await app.RunAsync(["artifacts", "intake", zip, "--output", "/tmp/rejected"]));
        Assert.False(files.DirectoryExists("/tmp/rejected"));
    }
}
