using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.System;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed class EvidenceRetentionTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateDirectory(
        Path.Join(Path.GetFullPath("."), ".luotsi-retention-" + Guid.NewGuid().ToString("N")));
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private string Root => _temp.CreateSubdirectory("runs").FullName;

    public void Dispose() => _temp.Delete(recursive: true);

    private string Seed(int id, int age)
    {
        var path = Directory.CreateDirectory(Path.Join(Root, $"20260101-0101{id:D2}-run")).FullName;
        var stamp = _now.UtcDateTime.AddDays(-age);
        File.WriteAllText(Path.Join(path, "session-replay.json"), $$"""
            {"schema":"luotsi-session-replay.v1","sessionKind":"run","endedAt":"{{stamp:O}}","timelineFileName":"session-timeline.jsonl"}
            """);
        File.WriteAllText(Path.Join(path, "session-timeline.jsonl"), "private");
        foreach (var file in Directory.GetFiles(path)) File.SetLastWriteTimeUtc(file, stamp);
        Directory.SetLastWriteTimeUtc(path, stamp);
        return path;
    }

    private CliOptions Options(params string[] args) => CliOptions.Parse(["artifacts", "prune", Root, .. args]);

    [Fact]
    public async Task Prune_DefaultPreview_ThenApply_ProtectsBaseline_AndAuditsWithoutContent()
    {
        var old = Seed(1, 20);
        var baseline = Seed(2, 30);
        File.WriteAllText(Path.Join(baseline, ".luotsi-pin"), "private baseline");
        var fresh = Seed(3, 0);
        var console = new FakeConsole();
        var app = new App(new AppDependencies { Console = console, FileSystem = new PhysicalFileSystem() });
        string[] command = ["artifacts", "prune", Root, "--days", "7", "--max-bytes", "0"];
        Assert.Equal(0, await app.RunAsync(command));
        using var preview = console.ParseSingleOutputAsJson();
        var data = preview.RootElement.GetProperty("data");
        Assert.Equal("needs_input", preview.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
        Assert.Equal("preview", data.GetProperty("status").GetString());
        Assert.False(data.GetProperty("budget_met").GetBoolean());
        Assert.Equal(3, Directory.GetFileSystemEntries(Root).Length);
        var plan = data.GetProperty("plan").GetString()!;
        console.OutputLines.Clear();
        Assert.Equal(0, await app.RunAsync([.. command, "--apply-plan", plan]));
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(baseline));
        Assert.True(Directory.Exists(fresh));
        var audit = File.ReadAllText(Assert.Single(Directory.GetFiles(Root, "*.jsonl")));
        Assert.Contains("completed", audit);
        Assert.DoesNotContain("private", audit);
        Assert.DoesNotContain(Root, audit);
        Assert.DoesNotContain("session-timeline.jsonl", audit);
    }

    [Fact]
    public void Prune_BudgetOldestFirst_RejectsStalePlans_AndLiveWriters()
    {
        var old = Seed(1, 20);
        var next = Seed(2, 10);
        var bytes = Directory.GetFiles(next).Sum(path => new FileInfo(path).Length);
        string[] policy = ["--max-bytes", bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        var plan = EvidenceRetention.Execute(Options(policy), _now);
        Assert.Equal(Path.GetFileName(old), Assert.Single(plan.Inventory, x => x.Delete).Run);
        Assert.Equal("budget", plan.Inventory[0].Reason);
        using var stream = new PhysicalFileSystem().OpenWriteShared(Path.Join(old, "session-timeline.jsonl"));
        var live = EvidenceRetention.Execute(Options(policy), _now.AddDays(1));
        Assert.Contains(live.Inventory, x => x.Run == Path.GetFileName(old) && !x.Delete && x.Reason == "active_or_unreadable");
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(Options([.. policy, "--apply-plan", plan.Plan]), _now));
        Assert.True(Directory.Exists(old));
        Assert.True(Directory.Exists(next));
        var impossible = EvidenceRetention.Execute(Options("--max-bytes", "0"), _now.AddDays(1));
        Assert.False(impossible.BudgetMet);
        Assert.DoesNotContain(impossible.Inventory, x => x.Delete);
    }

    [Fact]
    public void Prune_BudgetRemovesOnlyOldest_AndLeavesUnrelatedFiles()
    {
        var old = Seed(1, 21);
        var retained = Seed(2, 10);
        var loose = Path.Join(Root, "junit.xml");
        File.WriteAllText(loose, "private");
        var budget = Directory.GetFiles(retained).Sum(path => new FileInfo(path).Length)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var preview = EvidenceRetention.Execute(Options("--max-bytes", budget), _now);
        var result = EvidenceRetention.Execute(Options("--max-bytes", budget, "--apply-plan", preview.Plan), _now);
        Assert.Equal("completed", result.Status);
        Assert.True(result.BudgetMet);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(retained));
        Assert.True(File.Exists(loose));
    }

    [Fact]
    public void Prune_ProtectsLinks_AndRefusesLinkedRoot()
    {
        if (OperatingSystem.IsWindows()) return; // Windows CI may lack symlink privileges.
        var old = Seed(1, 20);
        var outside = _temp.CreateSubdirectory("outside").FullName;
        var sentinel = Path.Join(outside, "private.txt");
        File.WriteAllText(sentinel, "private");
        Directory.CreateSymbolicLink(Path.Join(old, "nested"), outside);
        Directory.CreateSymbolicLink(Path.Join(Root, "20260101-010102-run"), outside);
        var linked = Directory.CreateSymbolicLink(Path.Join(_temp.FullName, "alias"), Root);
        var preview = EvidenceRetention.Execute(Options("--days", "1"), _now);
        Assert.Equal(2, preview.Inventory.Length);
        Assert.All(preview.Inventory, item => Assert.Equal("unsafe_path", item.Reason));
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(
            CliOptions.Parse(["artifacts", "prune", linked.FullName, "--days", "1"]), _now));
        EvidenceRetention.Execute(Options("--days", "1", "--apply-plan", preview.Plan), _now);
        Assert.Equal("private", File.ReadAllText(sentinel));
    }

    [Fact]
    public void Prune_InterruptsWithDurableJournal_AndCanReplan()
    {
        var old = Seed(1, 10);
        var plan = EvidenceRetention.Execute(Options("--days", "1"), _now);
        var apply = Options("--days", "1", "--apply-plan", plan.Plan);
        var result = EvidenceRetention.Execute(apply, _now, new CancellationToken(true));
        Assert.True(Directory.Exists(old));
        Assert.Equal("interrupted", result.Status);
        Assert.Contains("interrupted", File.ReadAllText(Path.Join(Root, result.Audit!)));
        Assert.Equal("completed", EvidenceRetention.Execute(apply, _now).Status);
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void Prune_ReportsHardInterruption_WithoutSilentlyDeletingOrReusingStaging()
    {
        var old = Seed(1, 10);
        var pending = Path.Join(Root, ".luotsi-pending-20260101-010100-run-example");
        Directory.CreateDirectory(pending);
        var preview = EvidenceRetention.Execute(Options("--days", "1"), _now);
        Assert.Equal(Path.GetFileName(pending), Assert.Single(preview.Pending));
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(
            Options("--days", "1", "--apply-plan", preview.Plan), _now));
        Assert.True(Directory.Exists(old));
        Assert.True(Directory.Exists(pending));
    }

    [Fact]
    public void Prune_RejectsImplicitPolicy_ConflictingOptions_AndNewPin()
    {
        var old = Seed(1, 30);
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(Options(), _now));
        var plan = EvidenceRetention.Execute(Options("--days", "7"), _now);
        string[] args = ["--days", "7", "--apply-plan", plan.Plan];
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(Options([.. args, "--dry-run"]), _now));
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(Options([.. args, "--force"]), _now));
        File.WriteAllText(Path.Join(old, ".luotsi-pin"), "");
        Assert.Throws<UsageException>(() => EvidenceRetention.Execute(Options(args), _now));
        Assert.True(Directory.Exists(old));
    }
}
