using System.Text.Json;

namespace Cabinet.Probes;

internal static class Asar
{
    public static int Extract(string archive, string destination)
    {
        using var stream = File.OpenRead(archive);
        using var reader = new BinaryReader(stream);
        reader.ReadUInt32();
        var headerSize = reader.ReadUInt32();
        reader.ReadUInt32();
        var jsonSize = reader.ReadUInt32();
        using var header = JsonDocument.Parse(reader.ReadBytes((int)jsonSize));
        var root = Path.GetFullPath(destination);
        var unpacked = Path.GetFullPath(archive + ".unpacked");
        var (written, links) = Write(stream, 8 + headerSize, header.RootElement, root, root, unpacked);
        Console.WriteLine($"{written} files written to {root}; {links} links skipped");
        return 0;
    }

    private static (int Written, int Links) Write(
        Stream stream, long contentStart, JsonElement directory, string path, string root, string unpacked)
    {
        var written = 0;
        var links = 0;
        foreach (var entry in directory.GetProperty("files").EnumerateObject())
        {
            var target = Path.GetFullPath(Path.Combine(path, entry.Name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"{entry.Name} would land outside {root}");
            }

            if (entry.Value.TryGetProperty("files", out _))
            {
                var (nestedWritten, nestedLinks) = Write(stream, contentStart, entry.Value, target, root, unpacked);
                written += nestedWritten;
                links += nestedLinks;
            }
            else if (entry.Value.TryGetProperty("link", out _))
            {
                links++;
            }
            else if (entry.Value.TryGetProperty("unpacked", out var isUnpacked) && isUnpacked.GetBoolean())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(unpacked, Path.GetRelativePath(root, target)), target, overwrite: true);
                written++;
            }
            else if (entry.Value.TryGetProperty("offset", out var offset))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                stream.Position = contentStart + long.Parse(offset.GetString()!);
                using var file = File.Create(target);
                CopyBytes(stream, file, entry.Value.GetProperty("size").GetInt64());
                written++;
            }
        }

        return (written, links);
    }

    private static void CopyBytes(Stream source, Stream target, long count)
    {
        var buffer = new byte[81920];
        while (count > 0)
        {
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0)
            {
                throw new EndOfStreamException("the archive ends inside a file");
            }

            target.Write(buffer, 0, read);
            count -= read;
        }
    }
}
