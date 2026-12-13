using System.Security.Cryptography;

namespace GitLabSetup.Core.Local;

public sealed record FileEntry(string Name, string FullPath, long Size, DateTimeOffset ModifiedUtc);

/// <summary>
/// Files and folders as the steps see them - on this computer and on the share alike. A
/// test replaces it with one that lives in memory, so a backup of several gigabytes and a
/// share that is full are both exercised in a millisecond.
/// </summary>
public interface IFileSystem
{
    bool DirectoryExists(string path);

    bool FileExists(string path);

    void CreateDirectory(string path);

    /// <summary>Full paths of the folders directly inside <paramref name="path"/>; empty when it does not exist.</summary>
    IReadOnlyList<string> Directories(string path);

    /// <summary>The files directly inside <paramref name="path"/>; empty when it does not exist.</summary>
    IReadOnlyList<FileEntry> Files(string path);

    long FileSize(string path);

    string ReadAllText(string path);

    void WriteAllText(string path, string text);

    Task CopyFileAsync(string source, string target, Action<long>? onBytes, CancellationToken cancellationToken);

    Task<string> Sha256Async(string path, CancellationToken cancellationToken);

    void DeleteFile(string path);

    /// <summary>Puts a file in another place on the same disk, replacing what is there.</summary>
    void MoveFile(string source, string target);

    /// <summary>Removes the folder and everything in it. Does nothing when it is not there.</summary>
    void DeleteDirectory(string path);

    /// <summary>Free bytes on the volume or share that holds <paramref name="path"/>; null when it cannot be told.</summary>
    long? FreeSpace(string path);
}

public sealed class RealFileSystem : IFileSystem
{
    private const int BufferSize = 1024 * 1024;

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool FileExists(string path) => File.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public IReadOnlyList<string> Directories(string path) =>
        Directory.Exists(path) ? Directory.GetDirectories(path) : [];

    public IReadOnlyList<FileEntry> Files(string path)
    {
        if (!Directory.Exists(path))
        {
            return [];
        }

        return [.. new DirectoryInfo(path).GetFiles()
            .Select(file => new FileEntry(file.Name, file.FullName, file.Length, file.LastWriteTimeUtc))];
    }

    public long FileSize(string path) => new FileInfo(path).Length;

    public string ReadAllText(string path) => File.ReadAllText(path);

    public void WriteAllText(string path, string text)
    {
        var folder = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(path, text);
    }

    public async Task CopyFileAsync(string source, string target, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(target);

        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        try
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

            var buffer = new byte[BufferSize];
            long total = 0;
            int read;

            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
                onBytes?.Invoke(total);
            }
        }
        catch (OperationCanceledException)
        {
            // Half a file with the right name is worse than no file.
            TryDelete(target);
            throw;
        }
    }

    public async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);

        return Convert.ToHexStringLower(hash);
    }

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void MoveFile(string source, string target) => File.Move(source, target, overwrite: true);

    public void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public long? FreeSpace(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);

            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // A share has no drive letter; DriveInfo cannot be asked about it.
                return null;
            }

            var root = Path.GetPathRoot(full);

            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing more to be done here; the caller reports the cancellation.
        }
    }
}

public static class FileSystemExtensions
{
    /// <summary>Copies a folder and everything below it.</summary>
    public static async Task CopyDirectoryAsync(this IFileSystem files, string source, string target, CancellationToken cancellationToken)
    {
        files.CreateDirectory(target);

        foreach (var file in files.Files(source))
        {
            await files.CopyFileAsync(file.FullPath, Path.Combine(target, file.Name), null, cancellationToken).ConfigureAwait(false);
        }

        foreach (var folder in files.Directories(source))
        {
            await files.CopyDirectoryAsync(folder, Path.Combine(target, Path.GetFileName(folder)), cancellationToken).ConfigureAwait(false);
        }
    }
}
