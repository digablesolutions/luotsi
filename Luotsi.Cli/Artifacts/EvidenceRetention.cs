using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.System;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Artifacts;

internal sealed record RetentionItem(string Run, long Bytes, DateTime? LastWriteUtc, string Reason, bool Delete);
internal sealed record RetentionResult(string Status, string Plan, int? Days, long? MaxBytes, long TotalBytes,
    long ProposedBytes, long DeletedBytes, bool BudgetMet, string? Audit, RetentionItem[] Inventory, string[] Pending, bool AuditIncomplete = false);

// Physical filesystem only. Never resolve a run ID, workspace default or --last for deletion.
internal static class EvidenceRetention
{
    private sealed record Snapshot(RetentionItem Item, string Fingerprint, string[] Entries);
    private static readonly Regex RunName = new(@"\A[0-9]{8}-[0-9]{6}-(run|inspect|view|discover)\z", RegexOptions.CultureInvariant);

    internal static string Root(CliOptions options)
    {
        if (options.Arguments.Count != 2 || string.IsNullOrWhiteSpace(options.Arguments[1]))
            throw new UsageException("Use artifacts prune <directory> with an explicit local run directory.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Arguments[1]));
        if (Directory.GetParent(root) is null || !Directory.Exists(root))
            throw new UsageException("Choose an existing evidence directory below the filesystem root.");
        CheckAncestors(root);
        return root;
    }

    private static void CheckAncestors(string path)
    {
        for (DirectoryInfo? dir = new(path); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UsageException("Retention refuses linked directories and reparse points.");
    }

    private static string Digest(object value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static RetentionResult Run(CliOptions options, DateTimeOffset now)
    {
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try { return Execute(options, now, cancellation.Token); }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    internal static RetentionResult Execute(CliOptions options, DateTimeOffset now, CancellationToken cancellation = default)
    {
        var root = Root(options);
        var approval = options.Get("apply-plan");
        if (options.Keys.Any(key => key is not ("days" or "max-bytes" or "apply-plan" or "dry-run" or "json")) ||
            (approval is not null && options.HasFlag("dry-run")))
            throw new UsageException("Use --days and/or --max-bytes, with either --dry-run or --apply-plan <digest>. Output is JSON.");

        int? days = options.HasFlag("days") ? options.Int("days", 0) : null;
        long? limit = null;
        if (options.Get("max-bytes") is { } raw)
        {
            if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
                throw new UsageException("--max-bytes must be a non-negative integer.");
            limit = bytes;
        }
        if (days is < 1 or > 36500 || (days is null && limit is null))
            throw new UsageException("Specify --days (1-36500) and/or --max-bytes. No automatic expiry is enabled.");

        var pending = Directory.EnumerateDirectories(root, ".luotsi-pending-*")
            .Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        if (approval is not null && pending.Length != 0)
            throw new UsageException("Inspect pending cleanup directories before applying another plan.");
        var mounts = Mounts();
        var runs = Directory.EnumerateDirectories(root)
            .Where(path => RunName.IsMatch(Path.GetFileName(path)))
            .Select(path => Scan(path, Path.GetFileName(path), now.UtcDateTime, mounts))
            .OrderBy(x => x.Item.LastWriteUtc).ThenBy(x => x.Item.Run, StringComparer.Ordinal).ToArray();
        long total = runs.Sum(x => x.Item.Bytes), remaining = total;
        // An impossible budget must not evict every other run in a lab.
        var complete = pending.Length == 0 && !runs.Any(x => x.Item.Reason is "unsafe_path" or "active_or_unreadable");
        var feasible = complete && runs.Where(x => x.Item.Reason != "keep").Sum(x => x.Item.Bytes) <= limit;
        var inventory = new List<RetentionItem>();
        foreach (var run in runs)
        {
            var item = run.Item;
            if (item.Reason == "keep")
            {
                if (days.HasValue && item.LastWriteUtc <= now.UtcDateTime.AddDays(-days.Value))
                    item = item with { Reason = "expired", Delete = true };
                else if (feasible && remaining > limit)
                    item = item with { Reason = "budget", Delete = true };
            }
            if (item.Delete) remaining -= item.Bytes;
            inventory.Add(item);
        }

        var plan = Digest(new { root, days, limit, inventory, pending, snapshots = runs.Select(x => x.Fingerprint) });
        var result = new RetentionResult("preview", plan, days, limit, total, total - remaining, 0,
            limit is null || (complete && remaining <= limit), null, inventory.ToArray(), pending);
        if (approval is null) return result;
        if (!string.Equals(approval, plan, StringComparison.Ordinal))
            throw new UsageException("Retention plan changed or invalid. Preview again before applying.");

        CheckAncestors(root);
        var audit = $".luotsi-prune-{Guid.NewGuid():N}.jsonl";
        using var journal = new FileStream(Path.Join(root, audit), FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 1);
        long removed = 0;
        void Record(string status, string? operation = null)
        {
            var entry = new { started = now, plan, days, limit, status, operation, total, proposed = total - remaining, removed };
            journal.Write(JsonSerializer.SerializeToUtf8Bytes(entry));
            journal.WriteByte(10);
            journal.Flush(flushToDisk: true);
        }

        Record("started");
        try
        {
            for (var i = 0; i < runs.Length; i++)
            {
                if (!inventory[i].Delete) continue;
                cancellation.ThrowIfCancellationRequested();
                var run = runs[i];
                var operation = $".luotsi-pending-{run.Item.Run}-{Guid.NewGuid():N}";
                Record("pending", operation);
                Remove(root, run, operation, now.UtcDateTime);
                removed += run.Item.Bytes;
                Record("deleted", operation);
            }
            Record("completed");
            return result with { Status = "completed", DeletedBytes = removed, Audit = audit };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UsageException or OperationCanceledException)
        {
            var auditIncomplete = false;
            try { Record("interrupted"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                auditIncomplete = true;
            }
            return result with
            {
                Status = "interrupted",
                DeletedBytes = removed,
                Audit = audit,
                AuditIncomplete = auditIncomplete,
                BudgetMet = limit is null || (complete && total - removed <= limit),
                Pending = Directory.EnumerateDirectories(root, ".luotsi-pending-*").Select(path => Path.GetFileName(path)).ToArray()
            };
        }
    }

    // A Unix mount can expose another tree without being a symbolic link.
    private static HashSet<string> Mounts() =>
        DriveInfo.GetDrives().Select(d => Path.TrimEndingDirectorySeparator(d.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Snapshot Scan(string path, string name, DateTime now, HashSet<string> mounts)
    {
        long size = 0;
        DateTime? last = null;
        var entries = new List<string>();
        var stamps = new List<(long Size, long Time)>();
        string? protect = null;
        Snapshot Result(string reason) => new(new(name, size, last, reason, false),
            Digest(new { entries, times = stamps.Select(x => new { x.Size, x.Time }) }), entries.ToArray());

        void Visit(DirectoryInfo dir, int depth)
        {
            if (depth > 64 || mounts.Contains(dir.FullName) || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                protect = "unsafe_path";
                return;
            }
            if (last is null || dir.LastWriteTimeUtc > last) last = dir.LastWriteTimeUtc;
            foreach (var child in dir.EnumerateFileSystemInfos().OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                if (mounts.Contains(child.FullName) || (child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    protect = "unsafe_path";
                    continue;
                }
                if (child.Name.Equals(".luotsi-pin", StringComparison.OrdinalIgnoreCase)) protect ??= "pinned";
                if (depth > 0 && child.Name == SessionReplayArtifacts.MetadataFileName) protect ??= "nested_session";
                if (child is DirectoryInfo sub) Visit(sub, depth + 1);
                else
                {
                    var file = (FileInfo)child;
                    size = checked(size + file.Length);
                    if ((file.Attributes & FileAttributes.ReadOnly) != 0) protect ??= "read_only";
                }
                if (child.LastWriteTimeUtc > last) last = child.LastWriteTimeUtc;
                entries.Add(Path.GetRelativePath(path, child.FullName));
                stamps.Add((child is FileInfo info ? info.Length : -1, child.LastWriteTimeUtc.Ticks));
            }
        }

        try
        {
            Visit(new DirectoryInfo(path), 0);
            if (protect is not null) return Result(protect);
            if (!entries.Contains(SessionReplayArtifacts.MetadataFileName) || !entries.Contains(SessionReplayArtifacts.TimelineFileName) ||
                !File.Exists(Path.Join(path, SessionReplayArtifacts.TimelineFileName)))
                return Result("incomplete");
            var metadata = new FileInfo(Path.Join(path, SessionReplayArtifacts.MetadataFileName));
            if (metadata.Length > 1024 * 1024) return Result("incomplete");
            if (last > now.AddHours(-1)) return Result("recent");
            foreach (var entry in entries)
            {
                var file = Path.Join(path, entry);
                if (Directory.Exists(file)) continue;
                using var probe = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            using var input = metadata.OpenRead();
            using var doc = JsonDocument.Parse(input);
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("schema", out var schema) || !schema.ValueEquals(ResultSchemas.SessionReplay) ||
                !data.TryGetProperty("sessionKind", out var kind) || !kind.ValueEquals(name[16..]) ||
                !data.TryGetProperty("timelineFileName", out var timeline) || !timeline.ValueEquals(SessionReplayArtifacts.TimelineFileName) ||
                !data.TryGetProperty("endedAt", out var ended) || !ended.TryGetDateTimeOffset(out var end))
                return Result("incomplete");
            if (end.UtcDateTime > last) last = end.UtcDateTime;
            return Result(last > now.AddHours(-1) ? "recent" : "keep");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result("active_or_unreadable");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Result("incomplete");
        }
    }

    private static void Remove(string root, Snapshot run, string operation, DateTime now)
    {
        var original = Path.Join(root, run.Item.Run);
        var staging = Path.Join(root, operation);
        void Validate(string path)
        {
            CheckAncestors(path);
            var current = Scan(path, run.Item.Run, now, Mounts());
            if (current.Item != run.Item || current.Fingerprint != run.Fingerprint)
                throw new UsageException("Evidence changed during cleanup.");
        }

        // Match OpenWriteShared's Unix reservation across the rename. Windows
        // sharing checks prevent renaming a directory with a live timeline.
        using var lease = OperatingSystem.IsWindows() ? null :
            PhysicalFileSystem.ReserveWriter(Path.Join(original, SessionReplayArtifacts.TimelineFileName));
        Validate(original);
        Directory.Move(original, staging);
        try
        {
            Validate(staging);
        }
        catch
        {
            Directory.Move(staging, original);
            throw;
        }

        // Delete only the reviewed entries, in postorder. Unknown additions stop cleanup.
        foreach (var entry in run.Entries)
        {
            var path = Path.Join(staging, entry);
            CheckAncestors(Path.GetDirectoryName(path)!);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new UsageException("Evidence changed.");
            if ((attributes & FileAttributes.Directory) != 0) Directory.Delete(path);
            else File.Delete(path);
        }
        Directory.Delete(staging);
    }
}
