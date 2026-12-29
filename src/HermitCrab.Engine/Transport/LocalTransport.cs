using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Transport;

/// <summary>The machine HermitCrab is running on — the MVP's only target, and "on the box" SSH mode.</summary>
public sealed class LocalTransport : ITransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Probed once, on first ask. The probe itself never throws and is bounded by short per-tool timeouts, so
    // it runs uncancelled: one caller giving up must not leave a cancelled answer cached for everyone else.
    private readonly Lazy<Task<TargetInfo>> _info = new(() => LocalTargetProbe.DescribeAsync(CancellationToken.None));

    /// <inheritdoc/>
    public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => _info.Value.WaitAsync(ct);

    /// <inheritdoc/>
    public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => request.Interactive
        ? CliRunner.RunInteractiveAsync(request.Executable, request.WorkingDirectory, request.Arguments, ct, request.Timeout, request.Environment, request.RemovedEnvironment)
        : CliRunner.RunAsync(
            request.Executable,
            request.WorkingDirectory,
            request.Arguments,
            ct,
            request.Timeout,
            request.Environment,
            request.Stdin,
            request.OnOutputLine,
            request.RemovedEnvironment);

    /// <inheritdoc/>
    public async Task<string?> ReadFileAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task WriteFileAsync(string path, string contents, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Write beside the target, then swap it in: a crash or a cancel mid-write leaves the old file intact
        // rather than a truncated fleet file that Git would then happily commit.
        var temp = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, contents, Utf8NoBom, ct).ConfigureAwait(false);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<T> WithTempDirectoryAsync<T>(Func<string, Task<T>> action)
    {
        var directory = Directory.CreateTempSubdirectory("hermitcrab-");
        try
        {
            return await action(directory.FullName).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // WinGet can still have the files open. Preserve the install result or original exception.
            }
        }
    }

    /// <inheritdoc/>
    public async Task<string?> HashFileAsync(string path, CancellationToken ct = default)
    {
        try
        {
            await using var file = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public Task CopyFileAsync(string from, string to, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(to))!);
        File.Copy(from, to, overwrite: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        File.Delete(path); // already a no-op for a missing file; throws only for a missing directory
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<PathKind> GetPathKindAsync(string path, CancellationToken ct = default) => Task.FromResult(KindOf(path));

    private static PathKind KindOf(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PathKind.None;
        }

        // A link to a folder reports Directory too, so the link is looked for first: lstat on unix, the reparse point on Windows.
        return attributes.HasFlag(FileAttributes.ReparsePoint) || new FileInfo(path).LinkTarget is not null ? PathKind.Link
            : attributes.HasFlag(FileAttributes.Directory) ? PathKind.Directory
            : PathKind.File;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>?> ListDirectoryAsync(string path, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>?>(KindOf(path) == PathKind.Directory
            ? [.. new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Select(e => e.Name)]
            : null);

    /// <inheritdoc/>
    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct = default)
    {
        if (KindOf(path) == PathKind.Directory)
        {
            if (recursive)
            {
                DeleteTree(new DirectoryInfo(path), ct);
            }
            else
            {
                Directory.Delete(path); // the OS refuses a folder with anything in it
            }
        }

        return Task.CompletedTask;
    }

    // Directory.Delete(recursive) stops at a read-only file on Windows (git's objects are), so each entry goes on its own.
    private static void DeleteTree(DirectoryInfo directory, CancellationToken ct)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget is not null)
            {
                entry.Delete(); // the link itself, never what it points to
            }
            else if (entry is DirectoryInfo folder)
            {
                DeleteTree(folder, ct);
            }
            else
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    entry.Attributes &= ~FileAttributes.ReadOnly;
                }

                entry.Delete();
            }
        }

        directory.Delete();
    }
}
