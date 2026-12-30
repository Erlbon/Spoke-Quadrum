using System.Text.Json;

namespace Quadrum.Core.Protocol;

/// <param name="Path">Below the folder it is pasted in.</param>
public sealed record CopiedFile(string Path, bool Folder, long Size, DateTime Modified);

/// <summary>Files on the clipboard (card 4442B). Only what somebody copied can be read, and only by its place in the list.</summary>
public static class CopiedFiles
{
    private const int MaxFiles = 100_000;
    private const int MaxPathLength = 259; // what the clipboard of Windows has room for

    /// <param name="asUser">Reads with the rights of the user who copied them.</param>
    public static ClipboardContent Offer(string[] paths, Func<Func<byte[]>, byte[]> asUser)
    {
        var found = new Lazy<(List<string> Sources, byte[] List)>(() =>
        {
            var sources = new List<string>();
            var files = new List<CopiedFile>();
            foreach (string path in paths) Add(path.TrimEnd('\\'), Path.GetFileName(path.TrimEnd('\\')), sources, files);
            return (sources, JsonSerializer.SerializeToUtf8Bytes(files));
        });
        return new ClipboardContent(ClipboardContent.Files, Guid.NewGuid().ToByteArray(), Secret: false)
        {
            ReadFile = (file, offset, count) => Task.Run(() => asUser(() => // the first one looks through all the folders
            {
                if (file == -1) return found.Value.List.Skip((int)offset).Take(count).ToArray();
                using var source = File.OpenHandle(found.Value.Sources[file], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                byte[] data = new byte[count];
                int read = 0;
                for (int n; read < count && (n = RandomAccess.Read(source, data.AsSpan(read), offset + read)) > 0;) read += n;
                return data[..read];
            })),
        };
    }

    private static void Add(string source, string name, List<string> sources, List<CopiedFile> files)
    {
        if (files.Count == MaxFiles) throw new IOException($"More than {MaxFiles} files.");
        if (name.Length is 0 or > MaxPathLength) throw new PathTooLongException(source);
        var folder = new DirectoryInfo(source);
        var file = new FileInfo(source);
        sources.Add(source);
        files.Add(new CopiedFile(name, folder.Exists, file.Exists ? file.Length : 0, file.LastWriteTimeUtc));
        if (!folder.Exists || folder.LinkTarget != null) return; // a link can lead back to where it is
        foreach (var inside in folder.EnumerateFileSystemInfos()) Add(inside.FullName, Path.Combine(name, inside.Name), sources, files);
    }

    /// <summary>The other computer makes the list, so a path that leads out of the folder it is pasted in stops it all.</summary>
    public static async Task<CopiedFile[]> ListAsync(ReadCopiedFile read)
    {
        using var list = new MemoryStream();
        for (byte[] piece = []; list.Length == 0 || piece.Length == ClipboardLane.MaxReadBytes;)
        {
            piece = await read(-1, list.Length, ClipboardLane.MaxReadBytes).ConfigureAwait(false);
            list.Write(piece);
            if (piece.Length == 0 || list.Length > ClipboardContent.MaxBytes) break;
        }
        var files = JsonSerializer.Deserialize<CopiedFile[]>(list.ToArray()) ?? [];
        if (files.Length > MaxFiles || !files.All(f => IsBelow(f.Path))) throw new InvalidDataException("The list of files is not right.");
        return files;
    }

    private static bool IsBelow(string path) =>
        path.Length is > 0 and <= MaxPathLength
        && path.Split('\\').All(part => part.Trim(' ', '.').Length > 0 && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
}
