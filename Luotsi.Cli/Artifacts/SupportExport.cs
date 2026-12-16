using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Luotsi.Cli.Errors;

namespace Luotsi.Cli.Artifacts;

internal sealed record SupportSummary(
    int ScreenshotsOmitted, int RecordingsOmitted, int LogsOmitted, int UiHierarchiesOmitted,
    int CredentialsOmitted, int OtherOmitted, int SessionsRedacted, int FailedSessions,
    string? IncludedMedia, string? IncludedMediaSha256);

internal sealed record SupportExport(SupportSummary SenderDeclaration, string SummarySha256, string Integrity)
{
    public string Warning => "Review counts and all approved media including metadata, frames and audio. Raw logs, UI, timelines and step evidence are absent. Full replay and execution checks require the original root. Hashes cannot certify privacy.";
}

internal sealed partial class ArtifactCommandService
{
    private const string SupportFile = "support-summary.json";
    private static readonly JsonSerializerOptions SummaryJson = new(ArtifactPackageJson.Options) { WriteIndented = false };

    private static bool Screenshot(string ext) => IsImage(ext) || ext == ".gif";
    private static bool Recording(string ext) => IsVideo(ext) || ext == ".h264";

    private async Task<ArtifactPackResult> PackSupportAsync(string root, string output, bool force, bool dryRun, string? approval)
    {
        if (force || _fileSystem.FileExists(output) ||
            Path.GetFullPath(output).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UsageException("Support export requires a new output outside the source root. --force is unavailable.");
        }
        if (approval is not null && (approval.Length != 64 || !Sha256Pattern.IsMatch(approval)))
        {
            throw new UsageException("--approve-media-sha256 requires the SHA-256 of one reviewed media file.");
        }

        string? media = null;
        byte[]? approvedBytes = null;
        int images = 0, videos = 0, logs = 0, ui = 0, credentials = 0, other = 0, sessions = 0, failed = 0;
        var reader = new SessionReplaySummaryReader(root, _fileSystem);
        foreach (var path in GetArtifactFiles(root))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var name = Path.GetFileName(path).ToLowerInvariant();
            if (Screenshot(ext) || Recording(ext))
            {
                if (approval is not null && approvedBytes is null &&
                    string.Equals(await ComputeSha256Async(path).ConfigureAwait(false), approval, StringComparison.OrdinalIgnoreCase))
                {
                    // Snapshot only the selected file. Never write unapproved bytes, even transiently.
                    using var input = _fileSystem.OpenRead(path);
                    if (input.Length > 64 * 1024 * 1024)
                        throw new UsageException("Approved support media exceeds 64 MiB.");
                    approvedBytes = new byte[input.Length];
                    await input.ReadExactlyAsync(approvedBytes).ConfigureAwait(false);
                    if (!Convert.ToHexString(SHA256.HashData(approvedBytes)).Equals(approval, StringComparison.OrdinalIgnoreCase))
                        throw new UsageException("Media changed during approval.");
                    media = "approved" + ext;
                }
                else if (Screenshot(ext)) images++;
                else videos++;
            }
            else if (name == "session-replay.json" && reader.TryRead(Path.GetRelativePath(root, path), requireSiblingTimeline: true) is { } session)
            {
                sessions++;
                if (session.HasFailureSignals) failed++;
            }
            else if (ext is ".pem" or ".key" or ".p12" or ".env" or ".jks" || name.Contains("credential") || name.Contains("secret")) credentials++;
            else if (ext == ".xml" || name.Contains("hierarchy")) ui++;
            else if (ext is ".log" or ".txt" or ".jsonl" || name.Contains("logcat")) logs++;
            else other++;
        }
        if (approval is not null && approvedBytes is null)
        {
            throw new UsageException("No reviewed media matched --approve-media-sha256.");
        }

        var summary = new SupportSummary(images, videos, logs, ui, credentials, other, sessions, failed, media, approval?.ToLowerInvariant());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(summary, SummaryJson);
        var disclosure = new SupportExport(summary, Convert.ToHexStringLower(SHA256.HashData(bytes)), dryRun ? "preview" : "written");
        string[] names = media is null ? [SupportFile] : [SupportFile, media];
        var manifest = CreatePackageManifest(root, names.Select(name => Path.Join(root, name)).ToArray(), null)
            with { RunId = "support", RecommendedCommands = [], SupportExport = disclosure };
        string? sha = null;
        if (!dryRun)
        {
            _fileSystem.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            var stream = _fileSystem.OpenWrite(output, overwrite: false);
            try
            {
                using (stream)
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    WritePackageManifest(zip, manifest);
                    using (var entry = zip.CreateEntry(SupportFile).Open()) entry.Write(bytes);
                    if (approvedBytes is not null)
                    {
                        using var entry = zip.CreateEntry(media!, CompressionLevel.NoCompression).Open();
                        await entry.WriteAsync(approvedBytes).ConfigureAwait(false);
                    }
                }
                // Verify the finished payload before reporting success.
                ValidateArtifactPackage(output, ResolveUnpackOutputPath(output, null), true, ref manifest);
                sha = await ComputeSha256Async(output).ConfigureAwait(false);
            }
            catch
            {
                _fileSystem.DeleteFile(output);
                throw;
            }
        }
        return new ArtifactPackResult(root, output, names.Length + 1, dryRun, PackageManifestFileName, manifest, sha,
            dryRun ? [] : [new("verify_artifacts", "Check the support export.", $"luotsi artifacts verify {Quote(output)} --sha256 {sha}")]);
    }

    private static SupportExport? ReadSupportExport(JsonElement root, string[] files, ArtifactPackageRedactionResult? redaction, string runId, int commandCount)
    {
        if (!root.TryGetProperty("support_export", out var element)) return null;
        if (runId != "support" || commandCount != 0 || redaction is not null || element.Deserialize<SupportExport>(SummaryJson) is not { SenderDeclaration: { } summary } support ||
            summary.ScreenshotsOmitted < 0 || summary.RecordingsOmitted < 0 || summary.LogsOmitted < 0 ||
            summary.UiHierarchiesOmitted < 0 || summary.CredentialsOmitted < 0 || summary.OtherOmitted < 0 ||
            summary.FailedSessions < 0 || summary.FailedSessions > summary.SessionsRedacted ||
            (summary.IncludedMedia is null) != (summary.IncludedMediaSha256 is null) ||
            files.Length != (summary.IncludedMedia is null ? 1 : 2) || !files.Contains(SupportFile))
        {
            throw new UsageException("Invalid support export disclosure.");
        }
        if (summary.IncludedMedia is { } name)
        {
            var ext = Path.GetExtension(name);
            if (name != "approved" + ext || !(Screenshot(ext) || Recording(ext)) || !files.Contains(name))
                throw new UsageException("Invalid support media declaration.");
        }
        return support with { Integrity = "unchecked" };
    }

    private static void VerifySupportPayload(ZipArchive zip, SupportExport support)
    {
        var summary = support.SenderDeclaration;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(summary, SummaryJson);
        if (zip.Entries.Count != (summary.IncludedMedia is null ? 2 : 3) ||
            Convert.ToHexStringLower(SHA256.HashData(bytes)) != support.SummarySha256)
            throw new UsageException("Support summary does not match the disclosure.");
        Check(SupportFile, support.SummarySha256);
        if (summary.IncludedMedia is { } media) Check(media, summary.IncludedMediaSha256!);

        void Check(string name, string hash)
        {
            using var stream = zip.GetEntry(name)?.Open() ?? throw new UsageException("Missing support payload.");
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != hash)
                throw new UsageException("Support payload SHA-256 mismatch.");
        }
    }
}
