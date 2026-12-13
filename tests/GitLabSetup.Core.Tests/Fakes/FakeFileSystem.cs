using System.Security.Cryptography;
using System.Text;
using GitLabSetup.Core.Local;

namespace GitLabSetup.Core.Tests.Fakes;

/// <summary>
/// Files and folders kept in memory: the local disk and the share alike. A folder can be
/// made unreachable or read-only, and a copy can be cut short, the way a full share does it.
/// </summary>
public sealed class FakeFileSystem : IFileSystem
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nothing below these folders can be seen or written, as when the NAS is off.</summary>
    public HashSet<string> Unreachable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Below these folders everything can be read and nothing written.</summary>
    public HashSet<string> ReadOnly { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A copy to a file of this name stops after so many bytes, without an error.</summary>
    public Dictionary<string, long> CutShort { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Free bytes reported for a folder and everything below it.</summary>
    public Dictionary<string, long> Room { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Called before every copy, with the target; a test throws from here to break one.</summary>
    public Action<string>? BeforeCopy { get; set; }

    /// <summary>How many times a file was written, copied to, moved or deleted.</summary>
    public int Changes { get; private set; }

    public DateTimeOffset Now { get; set; } = FakeTimeline.Start;

    // ----- for the tests themselves ----------------------------------------------

    public FakeFileSystem Put(string path, string text)
    {
        Store(path, Encoding.UTF8.GetBytes(text));
        return this;
    }

    public FakeFileSystem Folder(string path)
    {
        lock (_gate)
        {
            AddFolder(Norm(path));
        }

        return this;
    }

    public string Text(string path)
    {
        lock (_gate)
        {
            return Encoding.UTF8.GetString(_files[Norm(path)]);
        }
    }

    /// <summary>Every file below a folder, as full paths in a fixed order.</summary>
    public IReadOnlyList<string> Below(string folder)
    {
        lock (_gate)
        {
            return [.. _files.Keys.Where(path => IsBelow(path, Norm(folder))).Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>One line per file with a fingerprint of its content: two equal snapshots mean nothing changed.</summary>
    public string Snapshot(string? folder = null)
    {
        lock (_gate)
        {
            var lines = _files
                .Where(entry => folder is null || IsBelow(entry.Key, Norm(folder)))
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry.Key + " " + Convert.ToHexStringLower(SHA256.HashData(entry.Value))[..12]);

            return string.Join("\n", lines);
        }
    }

    /// <summary>The text of every file below a folder, for looking for something that must not be there.</summary>
    public string AllText(string folder)
    {
        lock (_gate)
        {
            return string.Join("\n", _files
                .Where(entry => IsBelow(entry.Key, Norm(folder)))
                .Select(entry => Encoding.UTF8.GetString(entry.Value)));
        }
    }

    /// <summary>Copies a folder from another file system, as when a second computer opens the same share.</summary>
    public FakeFileSystem Mirror(FakeFileSystem other, string folder)
    {
        foreach (var path in other.Below(folder))
        {
            Store(path, Encoding.UTF8.GetBytes(other.Text(path)));
        }

        return Folder(folder);
    }

    // ----- IFileSystem -----------------------------------------------------------

    public bool DirectoryExists(string path)
    {
        lock (_gate)
        {
            return !IsUnreachable(path) && _folders.Contains(Norm(path));
        }
    }

    public bool FileExists(string path)
    {
        lock (_gate)
        {
            return !IsUnreachable(path) && _files.ContainsKey(Norm(path));
        }
    }

    public void CreateDirectory(string path)
    {
        lock (_gate)
        {
            RequireWritable(path);
            AddFolder(Norm(path));
        }
    }

    public IReadOnlyList<string> Directories(string path)
    {
        lock (_gate)
        {
            var parent = Norm(path);

            return IsUnreachable(path)
                ? []
                : [.. _folders.Where(folder => string.Equals(Path.GetDirectoryName(folder), parent, StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    public IReadOnlyList<FileEntry> Files(string path)
    {
        lock (_gate)
        {
            var parent = Norm(path);

            return IsUnreachable(path)
                ? []
                : [.. _files.Where(entry => string.Equals(Path.GetDirectoryName(entry.Key), parent, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(entry => new FileEntry(Path.GetFileName(entry.Key), entry.Key, entry.Value.Length, Now))];
        }
    }

    public long FileSize(string path) => Bytes(path).Length;

    public string ReadAllText(string path) => Encoding.UTF8.GetString(Bytes(path));

    public void WriteAllText(string path, string text)
    {
        lock (_gate)
        {
            RequireWritable(path);
        }

        Store(path, Encoding.UTF8.GetBytes(text));
    }

    public Task CopyFileAsync(string source, string target, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeforeCopy?.Invoke(target);

        var bytes = Bytes(source);

        lock (_gate)
        {
            RequireWritable(target);
        }

        if (CutShort.TryGetValue(Path.GetFileName(target), out var limit) && limit < bytes.Length)
        {
            bytes = bytes[..(int)limit];
        }

        Store(target, bytes);
        onBytes?.Invoke(bytes.Length);

        return Task.CompletedTask;
    }

    public Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(Convert.ToHexStringLower(SHA256.HashData(Bytes(path))));
    }

    public void DeleteFile(string path)
    {
        lock (_gate)
        {
            if (_files.ContainsKey(Norm(path)))
            {
                RequireWritable(path);
                _files.Remove(Norm(path));
                Changes++;
            }
        }
    }

    public void MoveFile(string source, string target)
    {
        var bytes = Bytes(source);

        lock (_gate)
        {
            RequireWritable(target);
            _files.Remove(Norm(source));
        }

        Store(target, bytes);
    }

    public void DeleteDirectory(string path)
    {
        lock (_gate)
        {
            var folder = Norm(path);

            if (!_folders.Contains(folder))
            {
                return;
            }

            RequireWritable(path);

            foreach (var file in _files.Keys.Where(file => IsBelow(file, folder)).ToList())
            {
                _files.Remove(file);
            }

            _folders.RemoveWhere(other => other.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsBelow(other, folder));
            Changes++;
        }
    }

    public long? FreeSpace(string path)
    {
        var folder = Norm(path);

        foreach (var entry in Room)
        {
            if (folder.Equals(Norm(entry.Key), StringComparison.OrdinalIgnoreCase) || IsBelow(folder, Norm(entry.Key)))
            {
                return entry.Value;
            }
        }

        return null;
    }

    // ----- inside ----------------------------------------------------------------

    private static string Norm(string path) => Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));

    private static bool IsBelow(string path, string folder) =>
        path.Length > folder.Length
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path[folder.Length] == '\\';

    private bool IsUnreachable(string path)
    {
        var full = Norm(path);

        return Unreachable.Any(root => full.Equals(Norm(root), StringComparison.OrdinalIgnoreCase) || IsBelow(full, Norm(root)));
    }

    private void RequireWritable(string path)
    {
        var full = Norm(path);

        if (IsUnreachable(path))
        {
            throw new IOException("The network path was not found.");
        }

        if (ReadOnly.Any(root => full.Equals(Norm(root), StringComparison.OrdinalIgnoreCase) || IsBelow(full, Norm(root))))
        {
            throw new UnauthorizedAccessException("Access to the path is denied.");
        }
    }

    private byte[] Bytes(string path)
    {
        lock (_gate)
        {
            if (IsUnreachable(path))
            {
                throw new IOException("The network path was not found.");
            }

            return _files.TryGetValue(Norm(path), out var bytes)
                ? bytes
                : throw new FileNotFoundException("Could not find file '" + path + "'.");
        }
    }

    private void Store(string path, byte[] bytes)
    {
        lock (_gate)
        {
            var full = Norm(path);

            _files[full] = bytes;
            Changes++;

            if (Path.GetDirectoryName(full) is { Length: > 0 } parent)
            {
                AddFolder(parent);
            }
        }
    }

    private void AddFolder(string folder)
    {
        for (var current = folder; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            _folders.Add(current);
        }
    }
}
