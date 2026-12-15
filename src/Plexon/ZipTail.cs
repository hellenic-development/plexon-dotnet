using System.Buffers.Binary;

namespace Plexon;

/// <summary>
/// Keeps the last bytes of a zip archive as it goes by, which is where a zip says whether it is
/// whole: its directory and its end record are written last, so an archive that stopped on the way
/// has no end record of its own.
/// <para>
/// The end record is 22 bytes and then a comment of the length its last two bytes name. An archive
/// too large for the record's 32-bit fields writes them full, keeps the real numbers in a 64-bit
/// end record, and puts a 20-byte locator that names where that one starts right before the end
/// record.
/// </para>
/// </summary>
internal sealed class ZipTail
{
    private const int EndSize = 22;
    private const uint EndSignature = 0x06054b50;
    private const int LocatorSize = 20;
    private const uint LocatorSignature = 0x07064b50;
    private const uint End64Signature = 0x06064b50;

    /// <summary>How much of an archive's end holds all of that.</summary>
    internal const int Size = EndSize + 0xFFFF + LocatorSize;

    // Twice the tail, so a run of small pieces is moved down once per tail's worth of bytes and
    // not once per piece.
    private readonly byte[] _kept = new byte[2 * Size];
    private int _held;
    private long _total;

    /// <summary>Takes the next piece of the archive, after it was written where it goes.</summary>
    internal void Add(ReadOnlySpan<byte> piece)
    {
        _total += piece.Length;
        if (piece.Length >= Size)
        {
            piece[^Size..].CopyTo(_kept);
            _held = Size;
            return;
        }
        if (_held + piece.Length > _kept.Length)
        {
            _kept.AsSpan(_held - Size, Size).CopyTo(_kept);
            _held = Size;
        }
        piece.CopyTo(_kept.AsSpan(_held));
        _held += piece.Length;
    }

    /// <summary>
    /// Whether what went by ends as a whole zip does: with the archive's own end record, and
    /// nothing after it but the comment that record announces.
    /// <para>
    /// The record must be the archive's own. A Word file or a workbook is a zip itself, and one
    /// stored as it is ends with its own end record, so an archive that stopped right after such a
    /// file ends like a zip too. What tells them apart is where the record points: an archive's
    /// directory ends exactly where its end record starts, and a file inside the archive counts
    /// from its own first byte.
    /// </para>
    /// </summary>
    internal bool Whole
    {
        get
        {
            var length = Math.Min(_held, Size);
            ReadOnlySpan<byte> t = _kept.AsSpan(_held - length, length);
            var start = _total - length; // where the tail starts in the archive
            for (var at = t.Length - EndSize; at >= 0; at--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(t[at..]) != EndSignature
                    || at + EndSize + BinaryPrimitives.ReadUInt16LittleEndian(t[(at + 20)..]) != t.Length)
                {
                    continue;
                }
                var records = BinaryPrimitives.ReadUInt16LittleEndian(t[(at + 10)..]);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(t[(at + 12)..]);
                var offset = BinaryPrimitives.ReadUInt32LittleEndian(t[(at + 16)..]);
                if (records != 0xFFFF && size != 0xFFFFFFFF && offset != 0xFFFFFFFF)
                {
                    if ((long)offset + size == start + at)
                    {
                        return true;
                    }
                    continue;
                }
                var locator = at - LocatorSize;
                if (locator < 0 || BinaryPrimitives.ReadUInt32LittleEndian(t[locator..]) != LocatorSignature)
                {
                    continue;
                }
                // The 64-bit record sits right before its locator, so it is in the kept tail. A
                // locator that names a place before the tail belongs to a zip stored inside the
                // archive, which counts from its own first byte.
                var end64 = BinaryPrimitives.ReadInt64LittleEndian(t[(locator + 8)..]) - start;
                if (end64 >= 0 && end64 + 4 <= locator && BinaryPrimitives.ReadUInt32LittleEndian(t[(int)end64..]) == End64Signature)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
