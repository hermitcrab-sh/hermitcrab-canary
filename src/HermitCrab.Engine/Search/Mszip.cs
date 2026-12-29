using System.Buffers.Binary;
using System.IO.Compression;

namespace HermitCrab.Engine.Search;

/// <summary>
/// The MSZIP files WinGet's source keeps each package's versions in (<c>versionData.mszyml</c>): a 24-byte header
/// (a magic number, the whole file's size unpacked, the most a block unpacks to), then blocks, each its packed size,
/// <c>CK</c> and raw deflate. A block may refer back into the one before it, which deflate calls a preset dictionary and
/// .NET's <see cref="DeflateStream"/> has no way to take, so each block is inflated behind a stored (uncompressed)
/// deflate block holding the last 32 KB already unpacked, and those bytes are dropped from what comes out. Untrusted
/// input: anything malformed, or bigger than allowed, is null.
/// </summary>
internal static class Mszip
{
    private const uint Magic = 0xC0E5510A;    // 0a 51 e5 c0
    private const int HeaderSize = 24;
    private const int Window = 32 * 1024;

    public static byte[]? Decode(ReadOnlySpan<byte> file, int maxUnpacked)
    {
        if (file.Length < HeaderSize + 6 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic)
        {
            return null;
        }

        var total = BinaryPrimitives.ReadUInt64LittleEndian(file[8..]);
        var blockMax = BinaryPrimitives.ReadUInt64LittleEndian(file[16..]);
        if (total > (ulong)maxUnpacked || blockMax == 0 || blockMax > Window)
        {
            return null;
        }

        var output = new byte[(int)total];
        var written = 0;
        var position = HeaderSize;
        while (written < output.Length)
        {
            if (position + 4 > file.Length)
            {
                return null;
            }

            var packed = BinaryPrimitives.ReadUInt32LittleEndian(file[position..]);
            position += 4;
            if (packed < 3 || packed > (uint)(file.Length - position) || file[position] != 'C' || file[position + 1] != 'K')
            {
                return null;
            }

            var block = file.Slice(position + 2, (int)packed - 2);
            position += (int)packed;
            var history = Math.Min(written, Window);
            var room = Math.Min((int)blockMax, output.Length - written);
            var unpacked = Inflate(output.AsSpan(written - history, history), block, output.AsSpan(written, room));
            if (unpacked <= 0)
            {
                return null;
            }

            written += unpacked;
        }

        return output;
    }

    // Inflates one block into destination, with history as what it may refer back to; the count written, or -1 when the
    // block is malformed or unpacks to more than destination holds.
    private static int Inflate(ReadOnlySpan<byte> history, ReadOnlySpan<byte> block, Span<byte> destination)
    {
        // A stored block that isn't the last: header bits 000 padded to a byte, then LEN and its complement.
        var input = new byte[history.Length == 0 ? block.Length : 5 + history.Length + block.Length];
        var at = 0;
        if (history.Length > 0)
        {
            input[0] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(1), (ushort)history.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(3), (ushort)~history.Length);
            history.CopyTo(input.AsSpan(5));
            at = 5 + history.Length;
        }

        block.CopyTo(input.AsSpan(at));
        try
        {
            using var inflate = new DeflateStream(new MemoryStream(input), CompressionMode.Decompress);
            var skip = history.Length;
            var scratch = new byte[Window];
            while (skip > 0)
            {
                var read = inflate.Read(scratch, 0, Math.Min(skip, scratch.Length));
                if (read == 0)
                {
                    return -1;
                }

                skip -= read;
            }

            var count = 0;
            while (true)
            {
                var read = inflate.Read(destination[count..]);
                if (read == 0)
                {
                    break;
                }

                count += read;
                if (count == destination.Length)
                {
                    // Full: anything more would overflow what the header promised.
                    return inflate.Read(scratch, 0, 1) == 0 ? count : -1;
                }
            }

            return count;
        }
        catch (InvalidDataException)
        {
            return -1;
        }
    }
}
