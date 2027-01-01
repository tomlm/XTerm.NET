using System.Buffers;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;

namespace XTerm.Buffer;

/// <summary>
/// Represents a single line in the terminal buffer.
/// Contains an array of cells and metadata about the line.
/// </summary>
public partial class BufferLine : IEnumerable<BufferCell>
{
    /// <summary>
    /// The cells, or null while the line is packed — see <see cref="_packed"/>.
    /// </summary>
    /// <remarks>
    /// Writes go through <see cref="Cells"/>, which restores the array first; reads test for null
    /// and read the packed form instead, so reading never changes which form the line is in.
    /// </remarks>
    private BufferCell[]? _cells;

    /// <summary>
    /// The line's cells in compact form (<see cref="PackedCells"/>), or null — which is every line
    /// that has not sat idle in the scrollback.
    /// </summary>
    /// <remarks>
    /// <para>Exactly one of this and <see cref="_cells"/> is set, except for the moment between
    /// the two writes that switch forms. A reader on another thread — a renderer that reads
    /// without the terminal lock — is safe through that moment for two reasons: neither form is
    /// ever changed once it has been replaced, so a form it picked up just before the switch
    /// still holds the same cells, and <see cref="ReadStorage"/> tries again when it finds
    /// neither. Which of the two writes comes first does not matter.</para>
    /// <para>The array is immutable once published, so a clone can share it.</para>
    /// </remarks>
    private byte[]? _packed;

    /// <summary>
    /// The picture runs shown on this line, or null — which is every line, in almost every session.
    /// </summary>
    /// <remarks>
    /// This is where a picture LIVES. Cells carry no image data at all, so nothing about a picture
    /// is destroyed by anything that truncates or overwrites cells, and a resize needs to do nothing
    /// to images whatsoever: the renderer draws as much of each run as the current width allows.
    /// </remarks>
    private List<Graphics.LinePlacement>? _placements;

    /// <summary>
    /// Shell-integration marks on this line, or null — which is every line that is not a prompt.
    /// </summary>
    /// <remarks>
    /// Volatile because <see cref="AddMark"/> publishes a new list rather than appending to this
    /// one, and a reader on another thread must see the list fully built before it sees the
    /// reference. Without the release/acquire pair that is not guaranteed on a weak memory model.
    /// </remarks>
    private volatile List<LineMark>? _marks;

    /// <summary>
    /// OSC 8 link spans on this line, or null — which is nearly every line.
    /// </summary>
    private List<LineHyperlink>? _links;

    /// <summary>
    /// OSC 66 sized runs on this line, or null — which is nearly every line.
    /// </summary>
    private List<LineSizedRun>? _sizedRuns;

    /// <summary>
    /// The images those runs refer to, held strongly so they stay alive exactly as long as this line
    /// does — so a picture scrolled off the end of the scrollback dies with the last line showing it,
    /// with no eviction pass and nothing to keep in step with a buffer that scrolls.
    /// </summary>
    private List<Graphics.TerminalImage>? _images;

    /// <summary>
    /// The Sixel pixels this line shows, or null -- which is every line no Sixel has landed on.
    /// </summary>
    /// <remarks>
    /// Sixel is kept as the pixels it painted rather than as pictures: see
    /// <see cref="Graphics.SixelStrip"/>. Kitty pictures are overlays with identities and z-order and
    /// stay as runs in <see cref="_placements"/>.
    /// </remarks>
    private Graphics.SixelStrip? _sixel;

    /// <summary>
    /// Whether <see cref="_sixel"/> is shared with a copy of this line, so the next write must take a
    /// private copy first. Set on both sides by <see cref="Clone"/> and <see cref="CopyFrom"/>.
    /// </summary>
    private bool _sixelShared;
    private int _length;
    private bool _isWrapped;
    private LineAttribute _lineAttribute;

    public int Length => _length;

    public bool IsWrapped
    {
        get => _isWrapped;
        set => _isWrapped = value;
    }

    /// <summary>
    /// Gets or sets the DEC line attribute (double-width/double-height).
    /// Set via ESC # sequences: ESC # 3 (top), ESC # 4 (bottom), ESC # 5 (normal), ESC # 6 (double-width).
    /// </summary>
    public LineAttribute LineAttribute
    {
        get => _lineAttribute;
        set
        {
            _lineAttribute = value;
            MarkChanged();
        }
    }

    /// <summary>
    /// Returns true if this line has a double-width attribute (DECDWL or DECDHL).
    /// Double-width lines can only display cols/2 characters.
    /// </summary>
    public bool IsDoubleWidth => _lineAttribute.IsDoubleWidth();

    /// <summary>
    /// Cache object - this will be cleared on writes to the bufferline.
    /// </summary>
    public object? Cache { get; set; }

    public BufferLine(int cols, BufferCell? fillCell = null)
    {
        _length = cols;
        _cells = new BufferCell[cols];
        _isWrapped = false;
        _lineAttribute = LineAttribute.Normal;

        var fill = fillCell ?? BufferCell.Space;
        if (fill.Width == 2)
            HasWideCells = true;

        for (int i = 0; i < cols; i++)
        {
            _cells[i] = fill;
        }
        Cache = null;
    }

    /// <summary>A line holding <paramref name="packed"/> as its cells. What cloning a packed line makes.</summary>
    private BufferLine(int length, byte[] packed)
    {
        _length = length;
        _packed = packed;
        _lineAttribute = LineAttribute.Normal;
    }

    /// <summary>
    /// Whether the line's cells are currently held in compact form. Reading a packed line gives
    /// exactly what reading it unpacked would; writing to it restores the full form first.
    /// </summary>
    internal bool IsPacked => _cells is null;

    /// <summary>
    /// The cell array for writing, restored from the packed form first if the line is packed.
    /// Every write to the cells takes the array from here.
    /// </summary>
    private BufferCell[] Cells => _cells ?? Unpack();

    /// <summary>
    /// Fills the whole of a packed line without restoring it first, since every cell is about to be
    /// overwritten. A default blank keeps the line packed, as the shared blank row -- so clearing a
    /// packed history allocates nothing and leaves it packed; any other fill gets a fresh array.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void FillPackedRow(BufferCell fillCell)
    {
        var blank = PackedCells.Uniform(fillCell, _length);
        if (blank is not null)
        {
            Volatile.Write(ref _packed, blank);
            return;
        }

        var cells = new BufferCell[_length];
        Array.Fill(cells, fillCell);
        PublishStorage(_length, cells, null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RestoreThenWrite(int index, ReadOnlySpan<char> text, AttributeData attributes)
    {
        Unpack();
        SetSingleWidthRun(index, text, attributes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RestoreThenWrite(int index, ReadOnlySpan<byte> ascii, AttributeData attributes)
    {
        Unpack();
        SetSingleWidthRun(index, ascii, attributes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private BufferCell[] Unpack()
    {
        // Only a writer gets here, and writes are serialized, so the packed form cannot go away
        // underneath it.
        var cells = new BufferCell[_length];
        new PackedCells.Reader(_packed!).CopyTo(cells);

        // Not a change of content, so neither the version nor the cache moves. See _packed for
        // why a reader racing this switch is safe.
        Volatile.Write(ref _cells, cells);
        Volatile.Write(ref _packed, null);
        return cells;
    }

    /// <summary>
    /// Replaces the cell array with its compact form, when that is smaller.
    /// </summary>
    /// <returns>True if the line was packed by this call.</returns>
    /// <remarks>
    /// <para>Content is unchanged, so <see cref="Version"/> does not move. <see cref="Cache"/> is
    /// dropped: a renderer keeps a line's formatted runs there, which for an idle history row are
    /// often larger than the cells, and the runs are rebuilt the next time the row is drawn.
    /// Clearing it also reads, to a renderer that stamps the cache before reading a row and
    /// checks the stamp after, as a write — so a read that overlapped the switch is retried
    /// rather than cached.</para>
    /// <para>Call it under the same contract as writing to the terminal.</para>
    /// </remarks>
    internal bool Pack()
    {
        var cells = _cells;
        if (cells is null)
            return false;

        var packed = PackedCells.Pack(cells);
        if (packed is null)
            return false;

        Volatile.Write(ref _packed, packed);
        Cache = null;
        Volatile.Write(ref _cells, null);
        return true;
    }

    /// <summary>
    /// Reads whichever form the line is in, for a reader that may be racing a switch between them:
    /// the packed form, or null with the cell array in <paramref name="cells"/>.
    /// </summary>
    private byte[]? ReadStorage(out BufferCell[]? cells)
    {
        while (true)
        {
            var packed = Volatile.Read(ref _packed);
            if (packed is not null)
            {
                cells = null;
                return packed;
            }

            // Null here means the reads fell between the two writes of a switch, which a writer
            // finishes at once, so another pass finds the form it switched to.
            cells = Volatile.Read(ref _cells);
            if (cells is not null)
                return null;
        }
    }

    /// <summary>
    /// Puts new storage and length in place. A reader that does not take the lock checks an index
    /// against <see cref="_length"/> and then reads the storage, so when the row grows the storage
    /// is published first and the longer length after it. (A packed form is safe either way,
    /// since columns past its stored cells read as its fill.) Shrinking has no order that is safe
    /// for such a reader -- one already past the check against the old length can meet the
    /// shorter array whichever is written first -- and is no worse than it always was.
    /// </summary>
    private void PublishStorage(int length, BufferCell[]? cells, byte[]? packed)
    {
        if (cells is not null)
        {
            Volatile.Write(ref _cells, cells);
            Volatile.Write(ref _packed, null);
        }
        else
        {
            Volatile.Write(ref _packed, packed);
            Volatile.Write(ref _cells, null);
        }

        Volatile.Write(ref _length, length);
    }

    /// <summary>The cell at <paramref name="index"/>, which must be inside the line, whichever form it is in.</summary>
    private BufferCell CellAt(int index)
    {
        var cells = _cells;
        return cells is not null ? cells[index] : PackedCellAt(index);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private BufferCell PackedCellAt(int index)
    {
        var packed = ReadStorage(out var cells);
        return packed is null ? cells![index] : new PackedCells.Reader(packed).CellAt(index);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int PackedCodePointAt(int index)
    {
        var packed = ReadStorage(out var cells);
        return packed is null ? cells![index].CodePoint : new PackedCells.Reader(packed).CodePointAt(index);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int PackedWidthAt(int index)
    {
        var packed = ReadStorage(out var cells);
        return packed is null ? cells![index].Width : new PackedCells.Reader(packed).WidthAt(index);
    }

    /// <summary>
    /// Gets or sets a cell at a specific column.
    /// </summary>
    public BufferCell this[int index]
    {
        get
        {
            if (index < 0 || index >= _length)
                return BufferCell.Empty;
            var cells = _cells;
            return cells is not null ? cells[index] : PackedCellAt(index);
        }
        set
        {
            if (index >= 0 && index < _length)
            {
                if (value.Width == 2)
                    HasWideCells = true;

                Cells[index] = value;
                MarkChanged();
            }
        }
    }

    /// <summary>
    /// Whether this line has ever held a two-column character. A latch, not a count: it exists so
    /// the print path can skip its orphan check with one field read, and the only cost of a stale
    /// true is doing a check that finds nothing. Clearing it accurately would mean scanning the
    /// row on every erase, which is the work it was added to avoid.
    /// </summary>
    public bool HasWideCells { get; private set; }

    /// <summary>
    /// Blanks either half of a wide character that the range [start, end) would orphan.
    /// </summary>
    /// <remarks>
    /// Callers on the run path must guard this with <see cref="HasWideCells"/> themselves.
    /// Putting the guard INSIDE SetSingleWidthRun cost scroll-ascii 8%: the extra call pushed that
    /// method past the JIT's inlining budget, so every run paid a real call and lost the
    /// optimizations that come with being inlined. One bool read cannot cost 8%; not being inlined
    /// can.
    /// </remarks>
    internal void RepairAround(int start, int end)
    {
        var cells = Cells;
        if (start > 0 && start < _length && cells[start - 1].Width == 2)
        {
            var orphan = BufferCell.Space;
            orphan.Attributes = cells[start - 1].Attributes;
            cells[start - 1] = orphan;
        }

        if (end < _length && end > 0 && cells[end - 1].Width == 2)
        {
            var orphan = BufferCell.Space;
            orphan.Attributes = cells[end].Attributes;
            cells[end] = orphan;
        }
    }

    /// <summary>
    /// Sets a cell at a specific column.
    /// </summary>
    public void SetCell(int index, ref BufferCell cell)
    {
        if (index >= 0 && index < _length)
        {
            if (cell.Width == 2)
                HasWideCells = true;

            Cells[index] = cell;

            // Printing over a Sixel picture replaces that part of it. With tiles in cells this
            // happened for free; with runs it is explicit. One field test on the overwhelmingly
            // common line, which has no pictures at all.
            if (_placements is not null)
                SplitPlacementsAt(index);

            // And the Sixel pixels in that cell, the same rule.
            if (_sixel is not null)
                ClearSixel(index, 1);

            MarkChanged();
        }
    }

    /// <summary>
    /// Writes a run of single-width, single-codepoint cells starting at <paramref name="index"/>.
    ///
    /// The per-cell SetCell path re-checks bounds and clears Cache for every character. Now that
    /// BufferCell holds no references, a run can be written straight into a span of the backing
    /// array: bounds are checked once, the cache is cleared once, and the writes carry no GC write
    /// barrier. Callers must have established that every char is printable, single-width and needs
    /// no charset translation.
    /// </summary>
    public void SetSingleWidthRun(int index, ReadOnlySpan<char> text, AttributeData attributes)
    {
        if (index < 0 || text.Length == 0 || index + text.Length > _length)
            return;

        // Not through Cells: with the restore's call inline here, scroll-ascii soaked about 6%
        // slower. A packed line leaves by the cold path instead, which restores it and comes back.
        var array = _cells;
        if (array is null)
        {
            RestoreThenWrite(index, text, attributes);
            return;
        }

        var cells = array.AsSpan(index, text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            cells[i].CodePoint = text[i];
            cells[i].Width = 1;
            cells[i].Attributes = attributes;
            cells[i].ClusterId = XTerm.Common.ClusterTable.None;
        }

        // This path writes cells directly rather than through SetCell, so it has to do what SetCell
        // does about pictures: printing over one replaces that part of it. Missing this made text
        // typed over an image leave the image behind, but only when the fast path took the write --
        // which is the sort of difference between two paths that reads as an intermittent fault.
        //
        // One field test on a line with no pictures, which is nearly every line.
        if (_placements is not null)
            SplitPlacementsOver(index, text.Length);
        if (_sixel is not null)
            ClearSixel(index, text.Length);

        MarkChanged();
    }

    /// <summary>
    /// As above, from UTF-8 bytes. Every byte must be printable ASCII, where the byte value and the
    /// codepoint are the same number, so no decoding is needed at all.
    /// </summary>
    public void SetSingleWidthRun(int index, ReadOnlySpan<byte> ascii, AttributeData attributes)
    {
        if (index < 0 || ascii.Length == 0 || index + ascii.Length > _length)
            return;

        var array = _cells;   // as in the char overload
        if (array is null)
        {
            RestoreThenWrite(index, ascii, attributes);
            return;
        }

        var cells = array.AsSpan(index, ascii.Length);
        for (var i = 0; i < ascii.Length; i++)
        {
            cells[i].CodePoint = ascii[i];
            cells[i].Width = 1;
            cells[i].Attributes = attributes;
            cells[i].ClusterId = XTerm.Common.ClusterTable.None;
        }

        // Same as the char overload: this writes cells directly, so it owes pictures the same
        // treatment SetCell gives them.
        if (_placements is not null)
            SplitPlacementsOver(index, ascii.Length);
        if (_sixel is not null)
            ClearSixel(index, ascii.Length);

        MarkChanged();
    }

    /// <summary>
    /// Gets the cell code point at a specific column.
    /// </summary>
    public int GetCodePoint(int index)
    {
        if (index >= 0 && index < _length)
        {
            var cells = _cells;
            return cells is not null ? cells[index].CodePoint : PackedCodePointAt(index);
        }
        return 0;
    }

    /// <summary>
    /// Resizes the line to a new column count.
    /// </summary>
    public void Resize(int cols, BufferCell fillCell)
    {
        if (cols == _length)
            return;

        var oldLength = _length;

        // A packed line stays packed through a resize whenever its form already describes the
        // result, so widening or narrowing the window does not restore the whole scrollback: the
        // columns past the stored cells read as its trailing fill, so narrowing only has to keep
        // the stored cells, and widening only needs that fill to be what the new columns get.
        if (_cells is not null || !PackedSurvivesResize(cols, fillCell))
        {
            var cells = Cells;
            var newCells = new BufferCell[cols];
            if (cols > oldLength)
            {
                Array.Copy(cells, newCells, oldLength);
                for (int i = oldLength; i < cols; i++)
                {
                    newCells[i] = fillCell;
                }
            }
            else
            {
                Array.Copy(cells, newCells, cols);
            }
            PublishStorage(cols, newCells, null);
        }
        else
        {
            Volatile.Write(ref _length, cols);
        }
        MarkChanged();

        // A block cut in half by a narrowing does not survive it: the run says which columns hold
        // which part of a scaled glyph, and the columns past the new width are gone. What is left of
        // such a block becomes spaces rather than a first cell still claiming columns that no longer
        // exist. A block that still fits is untouched -- widening moves no cell, and reflow leaves a
        // group holding a run alone precisely so that stays true.
        if (_sizedRuns is not null && cols < oldLength)
            EraseSizedRunsOver(cols, oldLength - cols, blankAll: true);
    }

    /// <summary>Whether this packed line can take a new width without being restored. See <see cref="Resize"/>.</summary>
    private bool PackedSurvivesResize(int cols, BufferCell fillCell)
    {
        var reader = new PackedCells.Reader(_packed!);
        return reader.Stored <= cols && (cols < _length || reader.Fill.Equals(fillCell));
    }

    /// <summary>
    /// Fills a range of cells with a specific cell.
    /// </summary>
    public void Fill(BufferCell fillCell, int startCol = 0, int endCol = -1)
    {
        if (endCol == -1)
            endCol = _length;

        // A wide character straddles two columns, so a range that cuts through one leaves the
        // other half behind: a width-2 cell whose second column is now a space, or a spacer with
        // nothing in front of it. The renderer then draws a two-column glyph into one column and
        // the rest of the row shifts. ReplaceCells has carried this repair all along and only
        // reflow ever reached it; erasing needs it just as much, and widening the range here also
        // gives the link, image and sized-run bookkeeping below the true span that was cleared.
        if (HasWideCells)
        {
            if (startCol > 0 && startCol < _length && GetWidth(startCol - 1) == 2)
                startCol--;

            if (endCol < _length && endCol > 0 && GetWidth(endCol - 1) == 2)
                endCol++;
        }

        if (_cells is null && startCol == 0 && endCol >= _length)
        {
            FillPackedRow(fillCell);
        }
        else
        {
            var cells = Cells;
            for (int i = startCol; i < endCol && i < _length; i++)
            {
                cells[i] = fillCell;
            }
        }

        // Erasing takes any picture in the span with it -- overlays included, unlike printing.
        if (_placements is not null)
            SplitPlacementsOver(startCol, Math.Max(0, Math.Min(endCol, _length) - startCol),
                                includeOverlays: true);
        if (_sixel is not null)
            ClearSixel(startCol, Math.Max(0, Math.Min(endCol, _length) - startCol));

        // And a LINK, unlike a mark. A mark records a position in the history and survives the
        // shell redrawing its prompt; a link is a property of its text, and text that has been
        // erased cannot be the thing a URL was attached to -- leaving it would keep an invisible
        // span of the screen clickable.
        if (_links is not null)
            SplitLinksOver(startCol, Math.Max(0, Math.Min(endCol, _length) - startCol));

        // And a sized run, for the same reason and then some: the cells it described are now blank,
        // so a run left behind would have a renderer drawing scaled text over an erased span.
        if (_sizedRuns is not null)
            EraseSizedRunsOver(startCol, Math.Max(0, Math.Min(endCol, _length) - startCol));

        MarkChanged();
    }

    /// <summary>
    /// Copies cells from another line.
    /// </summary>
    public void CopyCellsFrom(BufferLine src, int srcCol, int destCol, int length, bool applyInReverse)
    {
        // Memmove semantics, decided HERE rather than trusted to the caller: copying within one
        // line with the destination ahead of the source re-reads cells it has already written
        // when it walks forward, and the shifted region degenerates into the first cell repeated
        // -- which is exactly what a mid-line insert looked like on screen (type into the middle
        // of a bash command line and the tail becomes one letter, over and over). Every caller
        // that shifts right within a line is safe now whatever it passes.
        if (ReferenceEquals(src, this) && destCol > srcCol && destCol < srcCol + length)
            applyInReverse = true;

        // Inherit the source's latch rather than inspecting what was copied. It is a latch, so
        // over-approximating costs one repair check that finds nothing, while UNDER-approximating
        // costs the invariant: margin scrolling and reflow copy cells straight into _cells, and a
        // wide character arriving that way into a line whose latch stayed false would have every
        // later repair skip it -- reintroducing exactly the orphan this PR exists to prevent.
        HasWideCells |= src.HasWideCells;

        // The source is restored as well as the destination. It is on the writer's thread like
        // everything here, and the callers that copy out of history -- reflow -- write the same
        // wrapped group they read from, so it would be restored a moment later anyway.
        var cells = Cells;
        var srcCells = src.Cells;

        if (applyInReverse)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                if (destCol + i < _length && srcCol + i < src._length)
                {
                    cells[destCol + i] = srcCells[srcCol + i];
                }
            }
        }
        else
        {
            for (int i = 0; i < length; i++)
            {
                if (destCol + i < _length && srcCol + i < src._length)
                {
                    cells[destCol + i] = srcCells[srcCol + i];
                }
            }
        }

        // The Sixel pixels follow their cells: an insert, a delete or a margin scroll that moved the
        // text moved the picture it sits in. Kitty runs are anchored overlays and stay put.
        if (src._sixel is not null || _sixel is not null)
            CopySixelCells(src, srcCol, destCol, length);

        MarkChanged();
    }

    private void CopySixelCells(BufferLine src, int srcCol, int destCol, int length)
    {
        var count = Math.Min(length, Math.Min(_length - destCol, src._length - srcCol));
        if (count <= 0 || destCol < 0 || srcCol < 0)
            return;

        // Blanks onto a line with no pixels there: nothing to do, and nothing to allocate.
        if (src._sixel is null && !SixelPaintedIn(destCol, count))
            return;

        var strip = WritableSixel(src._sixel);
        var source = ReferenceEquals(src, this) ? strip : src._sixel;
        strip.CopyCells(source, srcCol, destCol, count);

        if (strip.IsEmpty)
            DropSixel();
    }

    /// <summary>
    /// Translates the line to a string.
    /// </summary>
    public string TranslateToString(bool trimRight = false, int startCol = 0, int endCol = -1)
    {
        if (endCol == -1)
            endCol = _length;

        var sb = new StringBuilder();
        var packed = ReadStorage(out var cells);
        var reader = packed is null ? default : new PackedCells.Reader(packed);
        for (int i = startCol; i < endCol && i < _length; i++)
        {
            sb.Append(cells is not null ? cells[i].Content : reader.ContentAt(i));
        }

        if (trimRight)
        {
            return sb.ToString().TrimEnd();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Gets the width of the cell at the given column.
    /// </summary>
    public int GetWidth(int index)
    {
        if (index < 0 || index >= _length)
            return 1;
        var cells = _cells;
        return cells is not null ? cells[index].Width : PackedWidthAt(index);
    }

    /// <summary>
    /// Returns whether the cell at the given column has content.
    /// </summary>
    public bool HasContent(int index)
    {
        if (index < 0 || index >= _length)
            return false;

        // IsSpace and IsEmpty read only the code point, which a packed line gives without
        // assembling the rest of the cell.
        var codePoint = GetCodePoint(index);
        return codePoint != BufferCell.Space.CodePoint && codePoint != BufferCell.Empty.CodePoint;
    }

    /// <summary>
    /// Replaces cells in the range [startCol, endCol) with the fill cell.
    /// </summary>
    public void ReplaceCells(int startCol, int endCol, BufferCell fillCell)
    {
        var cells = Cells;
        if (startCol > 0 && GetWidth(startCol - 1) == 2)
        {
            cells[startCol - 1] = fillCell;
        }
        if (endCol < _length && GetWidth(endCol - 1) == 2)
        {
            cells[endCol] = fillCell;
        }
        while (startCol < endCol && startCol < _length)
        {
            cells[startCol++] = fillCell;
        }
        MarkChanged();
    }

    /// <summary>
    /// Drops any image pieces on this line, leaving the cells blank but otherwise untouched.
    /// </summary>
    /// <returns>True if the line held any, which is also the signal that it needs repainting.</returns>
    public bool ClearImages()
    {
        if (_placements is null && _images is null && _sixel is null)
            return false;

        // Nothing to clean up in the cells — they never held anything. Releasing the strong
        // references is what actually frees the pixels.
        _placements = null;
        _images = null;
        _sixel = null;
        _sixelShared = false;
        MarkChanged();
        return true;
    }

    /// <summary>
    /// Whether this line shows any part of a picture -- a Kitty run or Sixel pixels. One field test
    /// each, so a renderer can ask per row.
    /// </summary>
    public bool HasImages => _placements is { Count: > 0 } || _sixel is not null;

    /// <summary>The Sixel pixels this line shows, or null. See <see cref="Graphics.SixelStrip"/>.</summary>
    public Graphics.SixelStrip? Sixel => _sixel;

    /// <summary>
    /// Paints one cell-row of a Sixel (or an inline image) into this line, from
    /// <paramref name="column"/> on. The band of the picture painted starts at pixel row
    /// <paramref name="sourceY"/>.
    /// </summary>
    internal void PaintSixel(Graphics.TerminalImage image, int sourceY, int column)
    {
        var strip = WritableSixel(null, image.CellWidth, image.CellHeight);
        strip.Paint(image, sourceY, column);
        MarkChanged();
    }

    /// <summary>Drops this line's Sixel pixels altogether. What the image budget reclaims through.</summary>
    /// <returns>The bytes released, or zero when there were none.</returns>
    internal long DropSixel()
    {
        if (_sixel is null)
            return 0;

        var bytes = _sixel.ByteCount;
        _sixel = null;
        _sixelShared = false;
        MarkChanged();
        return bytes;
    }

    /// <summary>Clears the Sixel pixels in a span of cells: something printed or erased there replaced them.</summary>
    private void ClearSixel(int column, int count)
    {
        if (_sixel is null || count <= 0 || !SixelPaintedIn(column, count))
            return;

        var strip = WritableSixel(null);
        strip.Clear(column, count);
        if (strip.IsEmpty)
            DropSixel();
    }

    private bool SixelPaintedIn(int column, int count)
    {
        if (_sixel is null)
            return false;

        var end = Math.Min(_sixel.Columns, column + count);
        for (var c = Math.Max(0, column); c < end; c++)
        {
            if (_sixel.HasPixelsAt(c))
                return true;
        }

        return false;
    }

    /// <summary>
    /// This line's strip, made private if it was shared and created if there was none -- at the cell
    /// size of <paramref name="like"/>, or the one given.
    /// </summary>
    private Graphics.SixelStrip WritableSixel(Graphics.SixelStrip? like, int cellWidth = 0, int cellHeight = 0)
    {
        if (_sixel is null)
        {
            _sixel = Graphics.SixelStrip.Create(
                like?.CellWidth ?? cellWidth, like?.CellHeight ?? cellHeight, _length);
            _sixelShared = false;
        }
        else if (_sixelShared)
        {
            _sixel = _sixel.Copy();
            _sixelShared = false;
        }

        return _sixel;
    }

    /// <summary>Whether this line carries any shell-integration mark.</summary>
    public bool HasMarks => _marks is { Count: > 0 };

    /// <summary>
    /// The shell-integration marks on this line, in the order they were emitted.
    /// </summary>
    /// <remarks>
    /// A snapshot: the list handed back is never mutated afterwards, because <see cref="AddMark"/>
    /// publishes a new one instead of appending to it. That is what makes this readable from a
    /// thread other than the one writing to the terminal, which is what shell integration actually
    /// does — a host asks where the prompt is while the parser is still emitting marks, and
    /// enumerating a live <see cref="List{T}"/> across an append throws.
    /// </remarks>
    public IReadOnlyList<LineMark> Marks
        => (IReadOnlyList<LineMark>?)_marks ?? Array.Empty<LineMark>();

    /// <summary>
    /// Records a mark at a column.
    /// </summary>
    /// <remarks>
    /// A line collects several: a prompt emits A and then B, and a command that produces no output
    /// finishes on the same line it started on.
    ///
    /// <para>Costs one small allocation per mark, which the snapshot in <see cref="Marks"/> is
    /// worth: marks arrive a handful of times per command, not per cell, so this is nowhere near
    /// the print path.</para>
    /// </remarks>
    internal void AddMark(LineMark mark)
    {
        // Copy on write, not Add — see Marks. Whoever already holds the published list keeps
        // enumerating it unharmed; the reference swap is atomic, so a reader sees the old list or
        // the new one and never a half-built one. Sized for the result so the Add below cannot
        // reallocate on top of the copy.
        var current = _marks;
        List<LineMark> next;
        if (current is null)
        {
            next = new List<LineMark>(1);
        }
        else
        {
            next = new List<LineMark>(current.Count + 1);
            next.AddRange(current);
        }

        next.Add(mark);
        _marks = next;
    }

    /// <summary>
    /// Drops every mark. Two things do this: line reuse, see <see cref="ResetInPlace"/>, and a
    /// whole-screen clear -- ED, DECCOLM, the alternate screen blanked on the way out -- erasing
    /// the line in full. Reflow drops and re-anchors them too, but that is a move, not a loss.
    /// </summary>
    internal void ClearMarks() => _marks = null;

    /// <summary>Whether this line carries any OSC 8 link span.</summary>
    public bool HasLinks => _links is { Count: > 0 };

    /// <summary>The link spans on this line, left to right.</summary>
    public IReadOnlyList<LineHyperlink> Links
        => (IReadOnlyList<LineHyperlink>?)_links ?? Array.Empty<LineHyperlink>();

    /// <summary>
    /// The link covering <paramref name="column"/>, if any. What hit-testing a click asks.
    /// </summary>
    public bool TryGetLinkAt(int column, out LineHyperlink link)
    {
        if (_links is not null)
        {
            for (int i = 0; i < _links.Count; i++)
            {
                if (_links[i].Covers(column))
                {
                    link = _links[i];
                    return true;
                }
            }
        }

        link = default;
        return false;
    }

    /// <summary>Drops every link span for line reuse or reflow reconstruction.</summary>
    internal void ClearLinks() => _links = null;

    /// <summary>Adds an already-normalized link span, joining a contiguous piece of the same link.</summary>
    internal void AddLink(LineHyperlink link)
    {
        if (_links is { Count: > 0 })
        {
            var previous = _links[^1];
            if (previous.EndColumn == link.Column && previous.SameLinkAs(link.Url, link.Id))
            {
                _links[^1] = new LineHyperlink(
                    previous.Column, previous.Cols + link.Cols, previous.Url, previous.Id);
                return;
            }
        }

        _links ??= new List<LineHyperlink>(1);
        _links.Add(link);
    }

    /// <summary>
    /// Records what a write of <paramref name="count"/> columns at <paramref name="column"/> did to
    /// this line's links: extended one, started one, or took those columns out of one.
    /// </summary>
    /// <remarks>
    /// <para>Called from the print paths rather than from <c>SetCell</c>, because only the printer
    /// knows whether a link was in force for the text it just wrote — the cell itself carries
    /// nothing about it, which is the point.</para>
    /// <para>Guard the call, not just the body: callers test
    /// <c>url is not null || line.HasLinks</c> first, so a line with no links being written without
    /// one costs a field read rather than a call. That method is too big to inline, and the same
    /// mistake cost the alt-redraw corpus 12% earlier in this project's history.</para>
    /// </remarks>
    internal void NoteLinkRun(int column, int count, string? url, string? id)
    {
        if (count <= 0)
            return;

        if (url is null)
        {
            SplitLinksOver(column, count);
            return;
        }

        // Join a span that continues the one before it, so a link reads as one run rather than one
        // per character. Only the last is worth testing: printing moves left to right.
        if (_links is { Count: > 0 })
        {
            var last = _links[^1];
            if (last.EndColumn == column && last.SameLinkAs(url, id))
            {
                _links[^1] = new LineHyperlink(last.Column, last.Cols + count, url, id);
                return;
            }
        }

        // Anything already claiming these columns loses them -- text written over a link is not
        // part of it, even when a different link is being written.
        SplitLinksOver(column, count);

        _links ??= new List<LineHyperlink>(1);
        _links.Add(new LineHyperlink(column, count, url, id));
    }

    /// <summary>
    /// Takes a written span out of any link covering it, splitting one that was written through.
    /// </summary>
    private void SplitLinksOver(int column, int count)
    {
        if (_links is null)
            return;

        var end = column + count;

        for (int i = _links.Count - 1; i >= 0; i--)
        {
            var link = _links[i];
            if (link.Column >= end || link.EndColumn <= column)
                continue;

            _links.RemoveAt(i);

            var at = i;
            if (link.Column < column)
                _links.Insert(at++, new LineHyperlink(link.Column, column - link.Column, link.Url, link.Id));

            // Inserted in place, NOT appended. Links is documented left to right, and NoteLinkRun's
            // join-the-last-span optimisation relies on the last entry being the rightmost -- an
            // appended fragment from a split in the middle would break both.
            if (link.EndColumn > end)
                _links.Insert(at, new LineHyperlink(end, link.EndColumn - end, link.Url, link.Id));
        }

        if (_links.Count == 0)
            _links = null;
    }

    /// <summary>Whether this line carries any OSC 66 sized run.</summary>
    public bool HasSizedRuns => _sizedRuns is { Count: > 0 };

    /// <summary>The sized runs on this line, left to right.</summary>
    public IReadOnlyList<LineSizedRun> SizedRuns
        => (IReadOnlyList<LineSizedRun>?)_sizedRuns ?? Array.Empty<LineSizedRun>();

    /// <summary>
    /// The sized run covering <paramref name="column"/>, if any. What a renderer asks per cell.
    /// </summary>
    public bool TryGetSizedRunAt(int column, out LineSizedRun run)
    {
        if (_sizedRuns is not null)
        {
            for (int i = 0; i < _sizedRuns.Count; i++)
            {
                if (_sizedRuns[i].Covers(column))
                {
                    run = _sizedRuns[i];
                    return true;
                }
            }
        }

        run = default;
        return false;
    }

    /// <summary>Drops every sized run. Only line reuse does this.</summary>
    internal void ClearSizedRuns() => _sizedRuns = null;

    /// <summary>
    /// Records what a write of <paramref name="count"/> columns at <paramref name="column"/> did to
    /// this line's sized runs, and records the run itself when <paramref name="sizing"/> asks for one.
    /// </summary>
    /// <remarks>
    /// <para>Called from the print paths, as <see cref="NoteLinkRun"/> is, and for the same reason:
    /// only the printer knows what sizing was in force for the text it just wrote.</para>
    /// <para>Adjacent columns with identical sizing are joined into one span. Where one scaled block
    /// ends and the next begins is recoverable from the cells — the first cell of a block carries its
    /// full width and the rest are zero-width — so the span does not have to say it twice. Erasing
    /// reads those edges back, so overwriting one block of a span erases that block alone.</para>
    /// </remarks>
    internal void NoteSizedRun(int column, int count, Common.TextSizing sizing)
    {
        if (count <= 0)
            return;

        // Anything already claiming these columns is destroyed, not trimmed: overwriting any part of
        // a multicell character erases the whole of it, which is what the protocol requires and what
        // keeps the cells consistent -- a partly overwritten block would leave a first cell still
        // claiming columns that now hold something else.
        EraseSizedRunsOver(column, count);

        if (sizing.IsDefault)
            return;

        // Join a span that continues the one before it. Only the last is worth testing: printing
        // moves left to right.
        if (_sizedRuns is { Count: > 0 })
        {
            var last = _sizedRuns[^1];
            if (last.EndColumn == column && last.Sizing == sizing)
            {
                _sizedRuns[^1] = new LineSizedRun(last.Column, last.Cols + count, sizing);
                return;
            }
        }

        _sizedRuns ??= new List<LineSizedRun>(1);
        _sizedRuns.Add(new LineSizedRun(column, count, sizing));
    }

    /// <summary>
    /// Erases every sized run from <paramref name="column"/> to the end of the line, blanking all of
    /// their cells. What the controls that SHIFT cells owe a multicell: a block cannot survive being
    /// moved out from under the run that describes where it is.
    /// </summary>
    internal void EraseSizedRunsFrom(int column)
        => EraseSizedRunsOver(column, Math.Max(0, _length - column), blankAll: true);

    /// <summary>
    /// Erases every sized run on this line that both touches the given columns and is tall enough to
    /// reach <paramref name="rowsBelow"/> rows down, blanking all of their cells.
    /// </summary>
    /// <remarks>
    /// What a line further down owes the blocks hanging over it. The protocol's erase rule is about
    /// the REGION of the screen erased rather than about a line, so a block whose lower rows are
    /// inside that region dies with it even though its own line was never touched.
    /// </remarks>
    /// <param name="rowsBelow">How far below this line the erased row is; 1 is the next line down.</param>
    internal void EraseSizedRunsReaching(int column, int count, int rowsBelow)
        => EraseSizedRunsOver(column, count, blankAll: true, reachingRows: rowsBelow);

    /// <summary>
    /// Erases every sized run touching the given columns, blanking the cells of theirs that the
    /// caller is not about to write itself.
    /// </summary>
    /// <param name="blankAll">
    /// Whether to blank the whole of each erased run, rather than leaving the columns the caller is
    /// about to write itself. Callers that only overwrite part of the range -- a shift, a delete --
    /// pass true, so no orphaned continuation cell is left behind.
    /// </param>
    /// <param name="reachingRows">
    /// When above zero, only runs drawn over MORE than this many rows are erased -- the caller is a
    /// row below this line, and a run that does not reach it is none of its business.
    /// </param>
    private void EraseSizedRunsOver(int column, int count, bool blankAll = false, int reachingRows = 0)
    {
        if (_sizedRuns is null)
            return;

        var end = column + count;

        for (int i = _sizedRuns.Count - 1; i >= 0; i--)
        {
            var run = _sizedRuns[i];
            if (run.Column >= end || run.EndColumn <= column)
                continue;

            if (run.Rows <= reachingRows)
                continue;

            // The span may hold several blocks that only share a sizing, and only the ones the range
            // touches are erased. Their edges come from the cells, which the caller may already have
            // overwritten inside the range -- so each edge is found from the outside of it.
            var eraseStart = BlockStartAt(run, column);
            var eraseEnd = BlockEndAt(run, end);

            _sizedRuns.RemoveAt(i);

            // Back in place, so the list stays left to right.
            if (eraseEnd < run.EndColumn)
                _sizedRuns.Insert(i, new LineSizedRun(eraseEnd, run.EndColumn - eraseEnd, run.Sizing));
            if (eraseStart > run.Column)
                _sizedRuns.Insert(i, new LineSizedRun(run.Column, eraseStart - run.Column, run.Sizing));

            // What is left of the block becomes spaces. Its own attributes are kept, so a run erased
            // out of a coloured background does not punch a hole in it.
            var cells = Cells;
            for (int c = Math.Max(0, eraseStart); c < eraseEnd && c < _length; c++)
            {
                if (!blankAll && c >= column && c < end)
                    continue;

                var blank = BufferCell.Space;
                blank.Attributes = cells[c].Attributes;
                cells[c] = blank;
            }

            MarkChanged();
        }

        if (_sizedRuns.Count == 0)
            _sizedRuns = null;
    }

    /// <summary>
    /// The first column of the block in <paramref name="run"/> that covers <paramref name="column"/>,
    /// or <paramref name="column"/> itself when it begins one.
    /// </summary>
    /// <remarks>
    /// <para>With an explicit <c>w</c> every block in the span is <c>s * w</c> columns, since they
    /// share a sizing, so the edge is arithmetic. With <c>w=0</c> each grapheme is its own block of
    /// <c>s</c> times its width, and the edge is read from the cells LEFT of the range: the block's
    /// first cell carries its full width and the rest are zero-width continuations.</para>
    /// <para>The cells are read past one that is not a multiple of <c>s</c> wide, because the print
    /// path's wide-cell repair has already turned the other half of a two-column cell into a
    /// one-column space by the time this runs. At <c>s=1</c> that space cannot be told from a block,
    /// and stays in the span as one -- a blank either way.</para>
    /// </remarks>
    private int BlockStartAt(LineSizedRun run, int column)
    {
        if (column <= run.Column)
            return run.Column;

        var sizing = run.Sizing;
        if (sizing.Width > 0)
        {
            var cols = sizing.Scale * sizing.Width;
            return column - (column - run.Column) % cols;
        }

        for (int c = Math.Min(column, _length) - 1; c >= run.Column; c--)
        {
            var width = GetWidth(c);
            // A block ending short of the column means the cells between hold no first cell of
            // their own: they are the block whose first cell the repair took, and it starts where
            // this one ends.
            if (width > 0 && width % sizing.Scale == 0)
                return c + width > column ? c : c + width;
        }

        return run.Column;
    }

    /// <summary>
    /// One past the last column of the block in <paramref name="run"/> that covers
    /// <c><paramref name="end"/> - 1</c>. The mirror of <see cref="BlockStartAt"/>, reading the cells
    /// from <paramref name="end"/> on: what is there before the next block's first cell belongs to a
    /// block that started inside the range.
    /// </summary>
    private int BlockEndAt(LineSizedRun run, int end)
    {
        if (end >= run.EndColumn)
            return run.EndColumn;

        var sizing = run.Sizing;
        if (sizing.Width > 0)
        {
            var cols = sizing.Scale * sizing.Width;
            var into = (end - run.Column) % cols;
            return into == 0 ? end : end + cols - into;
        }

        var c = end;
        while (c < run.EndColumn && c < _length
               && (GetWidth(c) == 0 || GetWidth(c) % sizing.Scale != 0))
            c++;

        return c < _length ? c : run.EndColumn;
    }

    /// <summary>
    /// The distinct images this line shows.
    /// </summary>
    /// <remarks>
    /// The list to walk when the question is "which pictures are on this line" — asking column by
    /// column both costs more and answers wrongly, because a column covered by two overlapping runs
    /// reports only the first, and an image seen through no other column would be missed entirely.
    /// </remarks>
    public IReadOnlyList<Graphics.TerminalImage> Images
        => (IReadOnlyList<Graphics.TerminalImage>?)_images ?? Array.Empty<Graphics.TerminalImage>();

    /// <summary>The picture runs on this line, in the order they were placed.</summary>
    public IReadOnlyList<Graphics.LinePlacement> Placements
        => (IReadOnlyList<Graphics.LinePlacement>?)_placements ?? Array.Empty<Graphics.LinePlacement>();

    /// <summary>
    /// The run covering <paramref name="column"/>, if any.
    /// </summary>
    /// <remarks>
    /// This is what replaces asking a CELL about its image. A cell is a struct with no idea which
    /// line or column it came from, so it cannot answer for a run anchored to both — the question
    /// can only be asked here. Linear over the runs, of which a line has one or a handful.
    /// </remarks>
    public bool TryGetPlacementAt(int column, out Graphics.LinePlacement placement)
    {
        if (_placements is not null)
        {
            for (int i = 0; i < _placements.Count; i++)
            {
                if (_placements[i].Covers(column))
                {
                    placement = _placements[i];
                    return true;
                }
            }
        }

        placement = default;
        return false;
    }

    /// <summary>
    /// The image shown at <paramref name="column"/>, if any.
    /// </summary>
    /// <remarks>
    /// Resolved from the line's own strong references, so a caller gets the picture without knowing
    /// that ids exist and without touching a weak table it might race.
    /// </remarks>
    public bool TryGetImageAt(int column, out Graphics.TerminalImage image)
    {
        if (TryGetPlacementAt(column, out var placement) && _images is not null)
        {
            foreach (var held in _images)
            {
                if (held.Id == placement.ImageId)
                {
                    image = held;
                    return true;
                }
            }
        }

        image = null!;
        return false;
    }

    /// <summary>
    /// Drops the strong reference to any image this line no longer shows.
    /// </summary>
    /// <remarks>
    /// <para>Ownership is derived from the runs, not tracked alongside them, so anything that
    /// removes a run has to rebuild it. Otherwise a line keeps a picture alive that nothing on it
    /// displays any more — and worse, the budget sweep walks runs to decide what is live, so such a
    /// picture is invisible to it and can never be reclaimed.</para>
    /// <para>Linear in runs times images, both of which are one or a handful.</para>
    /// </remarks>
    private void PruneImages()
    {
        if (_images is null)
            return;

        for (int i = _images.Count - 1; i >= 0; i--)
        {
            var id = _images[i].Id;
            var stillShown = false;

            if (_placements is not null)
            {
                foreach (var placement in _placements)
                {
                    if (placement.ImageId == id)
                    {
                        stillShown = true;
                        break;
                    }
                }
            }

            if (!stillShown)
                _images.RemoveAt(i);
        }

        if (_images.Count == 0)
            _images = null;
    }

    /// <summary>
    /// Removes every run showing one of <paramref name="doomed"/>, leaving the rest alone.
    /// </summary>
    /// <returns>True if anything was removed, which is also the signal to repaint.</returns>
    /// <remarks>
    /// Selective on purpose. Clearing the whole line because one of its pictures was doomed would
    /// take the others with it, which is more destructive than the per-cell code this replaced.
    /// </remarks>
    internal bool RemoveImages(HashSet<Graphics.TerminalImage> doomed)
    {
        if (_placements is null || _images is null)
            return false;

        var doomedIds = new HashSet<int>();
        foreach (var image in _images)
        {
            if (doomed.Contains(image))
                doomedIds.Add(image.Id);
        }

        if (doomedIds.Count == 0)
            return false;

        var removed = _placements.RemoveAll(p => doomedIds.Contains(p.ImageId)) > 0;
        if (!removed)
            return false;

        if (_placements.Count == 0)
            _placements = null;

        PruneImages();
        MarkChanged();
        return true;
    }

    /// <summary>Adds a run to this line and takes ownership of the image it shows.</summary>
    internal void AddPlacement(Graphics.LinePlacement placement, Graphics.TerminalImage image)
    {
        if (placement.Cols <= 0)
            return;

        _placements ??= new List<Graphics.LinePlacement>(1);
        _placements.Add(placement);

        _images ??= new List<Graphics.TerminalImage>(1);
        foreach (var held in _images)
        {
            if (ReferenceEquals(held, image))
            {
                MarkChanged();
                return;
            }
        }

        _images.Add(image);
        MarkChanged();
    }

    /// <summary>
    /// Removes every run matching a test, and releases any image no longer shown by this line.
    /// </summary>
    /// <remarks>
    /// What Kitty's delete matrix removes things through. Deleting by image goes through
    /// <see cref="RemoveImages"/> instead, which is the same operation stated the other way round;
    /// this one answers "which RUNS", which is what selecting by placement id, z-index or position
    /// needs.
    /// </remarks>
    /// <returns>True if anything went, which is also the signal that the line needs repainting.</returns>
    internal bool RemovePlacements(Func<Graphics.LinePlacement, bool> predicate)
    {
        if (_placements is null)
            return false;

        if (_placements.RemoveAll(p => predicate(p)) == 0)
            return false;

        if (_placements.Count == 0)
            _placements = null;

        PruneImages();
        MarkChanged();
        return true;
    }

    /// <summary>
    /// Splits any Sixel run covering <paramref name="column"/> around the text just written there.
    /// </summary>
    /// <remarks>
    /// <para>Content semantics: printing replaces that part of the picture. With tiles in cells this
    /// happened for free, because the write overwrote the cell; with runs it has to be done on
    /// purpose. The run becomes the fragments either side, each with its source rectangle narrowed
    /// to match, so the rest of the picture survives a character landing in the middle of it. Sixel
    /// is content, and so is a placeholder tile — it exists because its cell holds the placeholder
    /// character, and overwriting the cell is the only way the protocol offers to remove it.</para>
    /// <para>Classic Kitty runs are left alone — there the z-index decides what is on top, and text
    /// never modifies a placement.</para>
    /// <para>Guarded on a null field at every call site, so a line without pictures — which is
    /// nearly every line — pays a single test.</para>
    /// </remarks>
    internal void SplitPlacementsAt(int column, bool includeOverlays = false)
    {
        if (_placements is null)
            return;

        for (int i = _placements.Count - 1; i >= 0; i--)
        {
            var placement = _placements[i];
            if (!placement.Covers(column))
                continue;

            // Printing splits content — Sixel, and placeholder tiles — and leaves classic Kitty
            // overlays alone. ERASING splits all of them: a cleared cell is blank, and a picture
            // still showing through one would be a leak whichever protocol put it there.
            if (!includeOverlays && placement.Kind == Graphics.PlacementKind.Kitty)
                continue;

            _placements.RemoveAt(i);

            var before = placement.TruncatedBefore(column);
            if (before.Cols > 0)
                _placements.Insert(i, before);

            var after = placement.TruncatedAfter(column);
            if (after.Cols > 0)
                _placements.Insert(before.Cols > 0 ? i + 1 : i, after);
        }

        if (_placements.Count == 0)
            _placements = null;

        // A split can remove the last run for ONE image while runs for others remain, so this
        // cannot wait for the list to empty.
        PruneImages();
    }

    /// <summary>Splits runs across a whole written span.</summary>
    internal void SplitPlacementsOver(int column, int count, bool includeOverlays = false)
    {
        if (_placements is null)
            return;

        for (int i = 0; i < count; i++)
            SplitPlacementsAt(column + i, includeOverlays);
    }

    /// <summary>
    /// Gets the last non-whitespace cell index.
    /// </summary>
    public int GetTrimmedLength()
    {
        var packed = ReadStorage(out var cells);
        if (packed is not null)
            return new PackedCells.Reader(packed).TrimmedLength(_length);

        for (int i = _length - 1; i >= 0; i--)
        {
            if (!cells![i].IsSpace() && !cells[i].IsEmpty())
                return i + Math.Max(cells[i].Width, 1);
        }
        return 0;
    }

    /// <summary>
    /// Whether a viewport exit snapshot would carry text, rendition or line metadata.
    /// Unlike text trimming, styled blanks and metadata-only rows must survive deactivation.
    /// </summary>
    internal bool HasSnapshotContent()
    {
        var packed = ReadStorage(out var cells);
        if (packed is null)
            return HasSnapshotContent(cells!);

        var decoded = ArrayPool<BufferCell>.Shared.Rent(_length);
        try
        {
            new PackedCells.Reader(packed).CopyTo(decoded.AsSpan(0, _length));
            return HasSnapshotContent(decoded);
        }
        finally
        {
            ArrayPool<BufferCell>.Shared.Return(decoded);
        }
    }

    private bool HasSnapshotContent(BufferCell[] cells)
    {
        var defaultAttributes = AttributeData.Default;
        for (var i = _length - 1; i >= 0; i--)
        {
            ref var cell = ref cells[i];
            if ((!cell.IsSpace() && !cell.IsEmpty())
                || cell.Attributes != defaultAttributes || cell.Width > 1)
                return true;

            // IsSpace/IsEmpty only inspect the base codepoint. A combining mark on a space
            // still carries text; resolve clusters only for otherwise ordinary blank cells.
            if (cell.ClusterId != Common.ClusterTable.None)
            {
                foreach (var character in Common.ClusterTable.Get(cell.ClusterId))
                {
                    if (character != ' ' && character != '\0')
                        return true;
                }
            }
        }

        // Cache and HasWideCells describe rendering/history, not the current contents.
        return IsWrapped || LineAttribute != LineAttribute.Normal
            || HasImages || HasMarks || HasLinks || HasSizedRuns;
    }

    /// <summary>
    /// Refills this line in place, as if it had just been constructed with <paramref name="fillCell"/>.
    ///
    /// The cell array is reused rather than reallocated, which is the entire point: scrolling a full
    /// buffer discards the oldest line and builds a fresh one for the bottom, and at 240 columns that
    /// is several kilobytes of garbage per scrolled line.
    ///
    /// Cache is cleared. The renderer stores per-line formatted runs there and keys them on the line
    /// object, so a recycled line that kept its cache would draw the previous occupant's text.
    /// </summary>
    public void ResetInPlace(BufferCell fillCell, bool isWrapped = false)
    {
        var cells = _cells;
        if (cells is not null)
        {
            Array.Fill(cells, fillCell);
        }
        else
        {
            // A packed line has no array to reuse, and its old content is not wanted, so this
            // allocates a fresh one rather than restoring the packed cells only to overwrite them.
            cells = new BufferCell[_length];
            Array.Fill(cells, fillCell);
            Volatile.Write(ref _cells, cells);
            Volatile.Write(ref _packed, null);
        }
        _isWrapped = isWrapped;
        _lineAttribute = LineAttribute.Normal;

        // A recycled line keeps nothing, pictures included. The line is what holds an image alive,
        // so reusing the object without dropping its runs would keep a picture that scrolled off the
        // end of the scrollback from ever being collected — the one thing line ownership exists to
        // guarantee.
        ClearImages();

        ClearLinks();

        ClearSizedRuns();

        // And the marks. A recycled line is a NEW line -- the ring hands back the object it is about
        // to drop, so anything left on it would reappear as history that never happened, a prompt
        // marked in the middle of a program's output.
        ClearMarks();

        MarkChanged();
    }

    /// <summary>
    /// Clones the line.
    /// </summary>
    public BufferLine Clone()
    {
        // A packed line's clone shares its packed form, which is never written in place.
        var packed = ReadStorage(out var cells);
        var newLine = packed is not null ? new BufferLine(_length, packed) : new BufferLine(_length);
        newLine._isWrapped = _isWrapped;
        newLine._lineAttribute = _lineAttribute;

        // The runs are the picture, so a clone that skipped them would silently lose it.
        if (_placements is not null)
        {
            newLine._placements = new List<Graphics.LinePlacement>(_placements);
            newLine._images = _images is null ? null : new List<Graphics.TerminalImage>(_images);
        }

        // Shared, not copied: whichever of the two writes first takes its own copy.
        if (_sixel is not null)
        {
            newLine._sixel = _sixel;
            newLine._sixelShared = true;
            _sixelShared = true;
        }
        if (cells is not null)
        {
            for (int i = 0; i < _length; i++)
            {
                newLine._cells![i] = cells[i];
            }
        }
        newLine.HasWideCells = HasWideCells;
        newLine.Cache = this.Cache;
        return newLine;
    }

    /// <summary>
    /// Copies the line into another line.
    /// </summary>
    public void CopyFrom(BufferLine line)
    {
        // The new storage is complete before it is published, and PublishStorage puts a longer
        // length in place only after the storage: a renderer reading without the lock checks a
        // column against the length first, so a length ahead of its array would throw there.
        var packed = line.ReadStorage(out var source);
        var length = line._length;
        var cells = _cells;

        if (packed is not null && (cells is null || cells.Length != length))
        {
            // No array of the right size to decode into: share the packed form instead.
            PublishStorage(length, null, packed);
        }
        else
        {
            // Filled before it is published when it is new, so a reader sees the old row or the
            // copy, never a blank one in between. Copying into the line's own array is the one
            // case a reader can see half done, as it always could.
            if (cells is null || cells.Length != length)
                cells = new BufferCell[length];

            if (packed is not null)
            {
                new PackedCells.Reader(packed).CopyTo(cells);
            }
            else
            {
                for (int i = 0; i < length; i++)
                {
                    cells[i] = source![i];
                }
            }

            PublishStorage(length, cells, null);
        }
        _isWrapped = line._isWrapped;
        _lineAttribute = line._lineAttribute;

        // The runs are the picture, exactly as in Clone above -- a copy that skipped them would
        // silently lose it. Replaced rather than merged, like every field here: a recycled line
        // that once held a picture must not keep showing it. The lists are copied but the images
        // they name are shared; a stored picture is never mutated in place (a retransmission
        // builds a new one), so a reader holding this copy is safe against later writes.
        _placements = line._placements is null
            ? null
            : new List<Graphics.LinePlacement>(line._placements);
        _images = line._images is null
            ? null
            : new List<Graphics.TerminalImage>(line._images);

        // Shared with the source until one of them writes, as in Clone.
        _sixel = line._sixel;
        _sixelShared = _sixel is not null;
        if (_sixel is not null)
            line._sixelShared = true;

        // Assigned, not OR-ed: this REPLACES the line's contents rather than adding to them, so
        // the latch belongs to the incoming cells. A recycled scrollback line that once held a
        // wide character would otherwise carry that latch forever.
        HasWideCells = line.HasWideCells;
        this.Cache = line.Cache;
        _version++;
    }

    public IEnumerator<BufferCell> GetEnumerator()
    {
        // By column rather than over the array, which a packed line does not have.
        for (int i = 0; i < _length; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
