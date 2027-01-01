using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XTerm.Common;

namespace XTerm.Buffer;

/// <summary>
/// The compact form a history row is kept in once it has gone idle: what
/// <see cref="BufferLine"/> holds instead of its cell array after
/// <see cref="Terminal.CompactScrollback"/>.
/// </summary>
/// <remarks>
/// <para>A row of cells costs 24 bytes a column whatever is on it, so an 80-column line of
/// <c>ls</c> output and an 80-column line of nothing cost the same 1,944 bytes. What is actually
/// on a history row is far smaller: text that stops well short of the edge, one or a few
/// renditions, code points that fit in a byte. This stores exactly that, in one immutable
/// array:</para>
/// <list type="bullet">
/// <item>the trailing cell repeated to the end of the row, once, and how many cells come before
/// it — most rows end in blanks;</item>
/// <item>the code points of those cells at one, two or four bytes each, whichever the widest
/// needs;</item>
/// <item>the renditions as runs of (first column, attributes) rather than per cell;</item>
/// <item>widths only when some cell is not one column wide, and cluster ids only for the cells
/// that have one.</item>
/// </list>
/// <para>No codec, and random access: any cell can be read straight out of the array, so a row
/// can be read in its packed form rather than restored first. That is what lets reads leave a
/// row packed — and what makes reading one from another thread safe, since nothing is written
/// to read it. Everything the line keeps outside its cells (images, links, marks, sized runs,
/// the wrapped flag, the version) is untouched by packing because it never lived in a cell.</para>
/// <para>Layout, little-endian as the machine writes it, and never persisted:</para>
/// <code>
/// [0]     flags: bits 0-1 code point size (0: 1 byte, 1: 2, 2: 4), bit 2 widths present,
///                bit 3 fill is a default space (and so not stored)
/// [1..2]  stored: cells before the trailing fill
/// [3..4]  runs
/// [5..6]  clusters
/// [7..]   fill cell (24 bytes, absent when bit 3 is set)
///         runs      x (ushort column, AttributeData)
///         stored    x code point
///         stored    x width byte (when bit 2 is set)
///         clusters  x (ushort column, int cluster id), in column order
/// </code>
/// </remarks>
internal static class PackedCells
{
    private const int StoredOffset = 1;
    private const int RunCountOffset = 3;
    private const int ClusterCountOffset = 5;
    private const int HeaderSize = 7;

    private const byte CodePointSizeMask = 0b11;
    private const byte HasWidths = 1 << 2;
    private const byte DefaultFill = 1 << 3;

    private static readonly int CellSize = Unsafe.SizeOf<BufferCell>();
    private static readonly int AttributesSize = Unsafe.SizeOf<AttributeData>();
    private static readonly int RunSize = sizeof(ushort) + AttributesSize;
    private const int ClusterEntrySize = sizeof(ushort) + sizeof(int);

    /// <summary>
    /// A blank default row, shared: the form is immutable, so every row that packs to it can hold
    /// the same array, and blank lines are common in output.
    /// </summary>
    private static readonly byte[] BlankRow = [DefaultFill, 0, 0, 0, 0, 0, 0];

    /// <summary>
    /// The packed form of a row of <paramref name="length"/> cells that all hold
    /// <paramref name="fill"/>, built without the cells, or null unless it is the shared blank row.
    /// What <see cref="Pack"/> would give for that row.
    /// </summary>
    public static byte[]? Uniform(BufferCell fill, int length)
        => length is > 0 and <= ushort.MaxValue && fill.Equals(BufferCell.Space) ? BlankRow : null;

    /// <summary>
    /// The packed form of <paramref name="cells"/>, or null when packing would not make it
    /// smaller — a row of distinct renditions and astral code points — or the row is too wide for
    /// the 16-bit column numbers.
    /// </summary>
    public static byte[]? Pack(ReadOnlySpan<BufferCell> cells)
    {
        var length = cells.Length;
        if (length == 0 || length > ushort.MaxValue)
            return null;

        var fill = cells[length - 1];
        var stored = length - 1;
        while (stored > 0 && cells[stored - 1].Equals(fill))
            stored--;

        var defaultFill = fill.Equals(BufferCell.Space);
        if (stored == 0 && defaultFill)
            return BlankRow;

        uint widest = 0;
        var anyWidth = false;
        var runs = 0;
        var clusters = 0;
        for (var i = 0; i < stored; i++)
        {
            ref readonly var cell = ref cells[i];

            // Unsigned, so a negative value -- which nothing should store, but the field is an int --
            // takes the four-byte path and comes back exactly.
            if ((uint)cell.CodePoint > widest)
                widest = (uint)cell.CodePoint;

            if (cell.Width != 1)
            {
                if ((uint)cell.Width > byte.MaxValue)
                    return null;
                anyWidth = true;
            }

            if (cell.ClusterId != ClusterTable.None)
                clusters++;

            if (i == 0 || !cell.Attributes.Equals(cells[i - 1].Attributes))
                runs++;
        }

        var codePointSize = widest <= byte.MaxValue ? 0 : widest <= ushort.MaxValue ? 1 : 2;
        var codePointBytes = 1 << codePointSize;

        var size = HeaderSize
            + (defaultFill ? 0 : CellSize)
            + runs * RunSize
            + stored * codePointBytes
            + (anyWidth ? stored : 0)
            + clusters * ClusterEntrySize;

        if (size >= length * CellSize)
            return null;

        var packed = new byte[size];
        var span = packed.AsSpan();

        span[0] = (byte)(codePointSize | (anyWidth ? HasWidths : 0) | (defaultFill ? DefaultFill : 0));
        Write(span, StoredOffset, (ushort)stored);
        Write(span, RunCountOffset, (ushort)runs);
        Write(span, ClusterCountOffset, (ushort)clusters);

        var offset = HeaderSize;
        if (!defaultFill)
        {
            Write(span, offset, fill);
            offset += CellSize;
        }

        for (var i = 0; i < stored; i++)
        {
            if (i != 0 && cells[i].Attributes.Equals(cells[i - 1].Attributes))
                continue;

            Write(span, offset, (ushort)i);
            Write(span, offset + sizeof(ushort), cells[i].Attributes);
            offset += RunSize;
        }

        for (var i = 0; i < stored; i++)
        {
            var codePoint = cells[i].CodePoint;
            switch (codePointSize)
            {
                case 0: span[offset] = (byte)codePoint; break;
                case 1: Write(span, offset, (ushort)codePoint); break;
                default: Write(span, offset, codePoint); break;
            }
            offset += codePointBytes;
        }

        if (anyWidth)
        {
            for (var i = 0; i < stored; i++)
                span[offset++] = (byte)cells[i].Width;
        }

        for (var i = 0; i < stored && clusters > 0; i++)
        {
            if (cells[i].ClusterId == ClusterTable.None)
                continue;

            Write(span, offset, (ushort)i);
            Write(span, offset + sizeof(ushort), cells[i].ClusterId);
            offset += ClusterEntrySize;
        }

        return packed;
    }

    private static void Write<T>(Span<byte> span, int offset, T value) where T : unmanaged
        => MemoryMarshal.Write(span[offset..], in value);

    private static T Read<T>(ReadOnlySpan<byte> span, int offset) where T : unmanaged
        => MemoryMarshal.Read<T>(span[offset..]);

    /// <summary>
    /// Reads cells out of a packed row. Cheap to make — a handful of reads of the header — so a
    /// single-cell lookup makes one, and a whole-row operation makes one and reuses it.
    /// </summary>
    internal readonly ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _runCount;
        private readonly int _clusterCount;
        private readonly int _codePointSize;
        private readonly bool _hasWidths;
        private readonly bool _defaultFill;
        private readonly int _runsOffset;
        private readonly int _codePointsOffset;
        private readonly int _widthsOffset;
        private readonly int _clustersOffset;

        /// <summary>How many cells are stored before the trailing fill starts.</summary>
        public readonly int Stored;

        public Reader(byte[] packed)
        {
            _data = packed;
            var flags = packed[0];
            Stored = Read<ushort>(_data, StoredOffset);
            _runCount = Read<ushort>(_data, RunCountOffset);
            _clusterCount = Read<ushort>(_data, ClusterCountOffset);
            _codePointSize = flags & CodePointSizeMask;
            _hasWidths = (flags & HasWidths) != 0;
            _defaultFill = (flags & DefaultFill) != 0;

            _runsOffset = HeaderSize + (_defaultFill ? 0 : CellSize);
            _codePointsOffset = _runsOffset + _runCount * RunSize;
            _widthsOffset = _codePointsOffset + (Stored << _codePointSize);
            _clustersOffset = _widthsOffset + (_hasWidths ? Stored : 0);
        }

        /// <summary>The cell every column from <see cref="Stored"/> to the end of the row holds.</summary>
        public BufferCell Fill => _defaultFill ? BufferCell.Space : Read<BufferCell>(_data, HeaderSize);

        /// <summary>The whole cell at <paramref name="index"/>, which must be inside the row.</summary>
        public BufferCell CellAt(int index)
        {
            if (index >= Stored)
                return Fill;

            return new BufferCell
            {
                Width = WidthAt(index),
                Attributes = AttributesAt(index),
                CodePoint = CodePointAt(index),
                ClusterId = ClusterAt(index),
            };
        }

        /// <summary>The code point at <paramref name="index"/>, which must be inside the row.</summary>
        public int CodePointAt(int index)
        {
            if (index >= Stored)
                return Fill.CodePoint;

            var at = _codePointsOffset + (index << _codePointSize);
            return _codePointSize switch
            {
                0 => _data[at],
                1 => Read<ushort>(_data, at),
                _ => Read<int>(_data, at),
            };
        }

        /// <summary>The width at <paramref name="index"/>, which must be inside the row.</summary>
        public int WidthAt(int index)
        {
            if (index >= Stored)
                return Fill.Width;

            return _hasWidths ? _data[_widthsOffset + index] : 1;
        }

        /// <summary>The cluster id at <paramref name="index"/>, which must be inside the row.</summary>
        public int ClusterAt(int index)
        {
            if (index >= Stored)
                return Fill.ClusterId;

            var lo = 0;
            var hi = _clusterCount - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                var at = _clustersOffset + mid * ClusterEntrySize;
                var column = Read<ushort>(_data, at);
                if (column == index)
                    return Read<int>(_data, at + sizeof(ushort));
                if (column < index)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            return ClusterTable.None;
        }

        /// <summary>The text of the cell at <paramref name="index"/>, as <see cref="BufferCell.Content"/> gives it.</summary>
        public string ContentAt(int index)
        {
            var cell = new BufferCell { CodePoint = CodePointAt(index), ClusterId = ClusterAt(index) };
            return cell.Content;
        }

        private AttributeData AttributesAt(int index)
        {
            // The last run starting at or before the column.
            var lo = 0;
            var hi = _runCount - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >>> 1;
                if (Read<ushort>(_data, _runsOffset + mid * RunSize) <= index)
                    lo = mid;
                else
                    hi = mid - 1;
            }

            return Read<AttributeData>(_data, _runsOffset + lo * RunSize + sizeof(ushort));
        }

        /// <summary>Writes the whole row into <paramref name="cells"/>, whose length is the row's.</summary>
        public void CopyTo(Span<BufferCell> cells)
        {
            cells[Stored..].Fill(Fill);

            for (var run = 0; run < _runCount; run++)
            {
                var at = _runsOffset + run * RunSize;
                var start = Read<ushort>(_data, at);
                var end = run + 1 < _runCount ? Read<ushort>(_data, at + RunSize) : Stored;
                var attributes = Read<AttributeData>(_data, at + sizeof(ushort));

                for (int i = start; i < end; i++)
                {
                    cells[i] = new BufferCell
                    {
                        Width = _hasWidths ? _data[_widthsOffset + i] : 1,
                        Attributes = attributes,
                        CodePoint = CodePointAt(i),
                        ClusterId = ClusterTable.None,
                    };
                }
            }

            for (var c = 0; c < _clusterCount; c++)
            {
                var at = _clustersOffset + c * ClusterEntrySize;
                cells[Read<ushort>(_data, at)].ClusterId = Read<int>(_data, at + sizeof(ushort));
            }
        }

        /// <summary>What <see cref="BufferLine.GetTrimmedLength"/> answers for a row this long.</summary>
        public int TrimmedLength(int length)
        {
            if (Stored < length)
            {
                var fill = Fill;
                if (fill.CodePoint != 0x20 && fill.CodePoint != 0)
                    return length - 1 + Math.Max(fill.Width, 1);
            }

            for (var i = Stored - 1; i >= 0; i--)
            {
                var codePoint = CodePointAt(i);
                if (codePoint != 0x20 && codePoint != 0)
                    return i + Math.Max(WidthAt(i), 1);
            }

            return 0;
        }
    }
}
