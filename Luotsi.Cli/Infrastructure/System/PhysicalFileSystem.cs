using System.Security.Cryptography;
using System.Text;
using Luotsi.Cli.Infrastructure.Contracts;

namespace Luotsi.Cli.Infrastructure.System;

public sealed class PhysicalFileSystem : IFileSystem
{
    private const int DefaultBufferSize = 16 * 1024;

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> GetFiles(string path, string searchPattern, SearchOption searchOption) =>
        Directory.EnumerateFiles(path, searchPattern, searchOption).ToArray();

    public Task WriteAllTextAsync(string path, string text, Encoding encoding, CancellationToken cancellationToken = default) =>
        File.WriteAllTextAsync(path, text, encoding, cancellationToken);

    // Reads share Read+Write so they work while a session is still appending to a
    // file opened with OpenWriteShared. Files opened with OpenWrite (FileShare.None)
    // still refuse them, so exclusive writers keep their guarantee.
    public async Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = OpenRead(path);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = OpenRead(path);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    public Stream OpenRead(string path) =>
        new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite,
            BufferSize = DefaultBufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        });

    public Stream OpenWrite(string path, bool overwrite = true) =>
        new FileStream(path, new FileStreamOptions
        {
            Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = DefaultBufferSize,
            Options = FileOptions.Asynchronous
        });

    public Stream OpenWriteShared(string path, bool overwrite = true)
    {
        var options = new FileStreamOptions
        {
            Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            BufferSize = DefaultBufferSize,
            Options = FileOptions.Asynchronous
        };
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, options);
        }

        // Unix FileShare.Read allows a second writer. Reserve the name before
        // FileMode.Create can truncate the timeline. Only handle lifetime matters,
        // so disposal after an await can happen on a different thread.
        var fullPath = Path.GetFullPath(path);
        var lease = ReserveWriter(fullPath);
        try
        {
            return new LiveFileStream(fullPath, options, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static Mutex ReserveWriter(string fullPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath)));
        var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };
        var lease = new Mutex(false, $"luotsi-writer-{key}", scope, out var created);
        if (created) return lease;
        lease.Dispose();
        throw new IOException($"Another Luotsi writer has '{fullPath}' open.");
    }

    private sealed class LiveFileStream(string path, FileStreamOptions options, Mutex lease) : FileStream(path, options)
    {
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing)
                {
                    lease.Dispose();
                }
            }
        }

        public override async ValueTask DisposeAsync()
        {
            try
            {
                await base.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                lease.Dispose();
            }
        }
    }

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    public void CopyFile(string sourcePath, string destinationPath, bool overwrite) =>
        File.Copy(sourcePath, destinationPath, overwrite);

    public string GetTempPath() => Path.GetTempPath();
}
