using XTerm.Buffer;
using XTerm.Common;

namespace XTerm.Tests.Buffer;

/// <summary>
/// Packing a line into its compact form and reading it back, cell by cell, for every shape of row
/// the encoding has a separate path for.
/// </summary>
/// <remarks>
/// The oracle is always the same line left unpacked: each test builds two identical lines, packs
/// one, and requires the two to agree through every read and after every operation. Comparing
/// against the twin rather than against written-down values means a mistake in the expected data
/// cannot hide a mistake in the code.
/// </remarks>
public class PackedLineTests
{
    private const int Cols = 40;

    private static readonly AttributeData Plain = AttributeData.Default;
    private static AttributeData Colour(int fg, int bg = 257, int extended = 0) => new(fg, bg, extended);

    private static void Put(BufferLine line, ref int col, string text, AttributeData attributes, int width = 1)
    {
        line[col] = new BufferCell(text, width, attributes);
        col++;
        for (var extra = 1; extra < width; extra++)
            line[col++] = new BufferCell(0, 0, attributes);
    }

    private static void PutText(BufferLine line, ref int col, string text, AttributeData attributes)
    {
        foreach (var ch in text)
            Put(line, ref col, ch.ToString(), attributes);
    }

    /// <summary>Every kind of row, by name, so a failure says which.</summary>
    private static readonly Dictionary<string, Func<BufferLine>> Rows = new()
    {
        ["plain text"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            PutText(line, ref col, "drwxr-xr-x  5 user staff 160 src", Plain);
            return line;
        },

        ["coloured build output"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            PutText(line, ref col, "[", Plain);
            PutText(line, ref col, "ok", Colour(2, 257, 1));            // green, bold
            PutText(line, ref col, "] ", Plain);
            PutText(line, ref col, "warn", Colour(3));                  // yellow
            PutText(line, ref col, " src/a.cs(12): ", Colour(0x1FF8040 | (1 << 25)));
            PutText(line, ref col, "CS0168", Colour(1, 257, 1 << 3));  // red, underlined
            return line;
        },

        ["CJK, emoji and clusters"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            Put(line, ref col, "世", Plain, width: 2);
            Put(line, ref col, "界", Plain, width: 2);
            Put(line, ref col, " ", Plain);
            Put(line, ref col, "\U0001F600", Plain, width: 2);                                     // astral
            Put(line, ref col, "e\u0301", Plain);                                                  // combining mark
            Put(line, ref col, "\U0001F468\u200D\U0001F469\u200D\U0001F467", Colour(5), width: 2); // ZWJ family
            Put(line, ref col, "\U0001F1EF\U0001F1F5", Plain, width: 2);                           // flag
            PutText(line, ref col, " ok", Plain);
            return line;
        },

        ["full-width styled"] = () =>
        {
            // A status bar: text on a background that runs to the right edge, so the trailing fill
            // is a coloured space rather than the default one.
            var bar = Colour(0, 4);
            var fill = BufferCell.Space;
            fill.Attributes = bar;
            var line = new BufferLine(Cols, fill);
            var col = 0;
            PutText(line, ref col, " NORMAL  main.cs ", Colour(7, 4, 1));
            PutText(line, ref col, " utf-8 ", bar);
            return line;
        },

        ["repeated non-blank fill"] = () =>
        {
            var line = new BufferLine(Cols, new BufferCell("─", 1, Colour(8)));
            var col = 0;
            PutText(line, ref col, "┌ title ", Colour(8));
            return line;
        },

        ["blank"] = () => new BufferLine(Cols),

        ["text to the last column"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            PutText(line, ref col, new string('x', Cols - 1) + "y", Plain);
            return line;
        },

        ["empty cells"] = () =>
        {
            var line = new BufferLine(Cols, BufferCell.Empty);
            var col = 3;
            PutText(line, ref col, "gap", Plain);
            return line;
        },

        ["coloured blanks before default ones"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            PutText(line, ref col, "ERR", Colour(1));
            var highlighted = BufferCell.Space;
            highlighted.Attributes = Colour(256, 1);
            for (var i = 0; i < 6; i++)
                line[col++] = highlighted;
            return line;
        },

        ["two-byte code points"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            PutText(line, ref col, "αβγ → ╔═╗ Ωmega", Plain);
            return line;
        },

        ["lone surrogate"] = () =>
        {
            var line = new BufferLine(Cols);
            var col = 0;
            Put(line, ref col, "\uD800", Plain);
            PutText(line, ref col, "tail", Plain);
            return line;
        },

        ["width outside the usual range"] = () =>
        {
            // OSC 66 puts a block's full width in its first cell: s=3,w=2 is six columns.
            var line = new BufferLine(Cols);
            var col = 0;
            Put(line, ref col, "A", Plain, width: 6);
            PutText(line, ref col, "b", Plain);
            return line;
        },
    };

    public static TheoryData<string> Kinds()
    {
        var data = new TheoryData<string>();
        foreach (var kind in Rows.Keys)
            data.Add(kind);
        return data;
    }

    /// <summary>The same content twice: one to pack, one to hold as the oracle.</summary>
    private static (BufferLine Packed, BufferLine Oracle) Pair(string kind)
    {
        var packed = Rows[kind]();
        var oracle = Rows[kind]();
        Assert.True(packed.Pack(), $"{kind}: expected the row to pack");
        Assert.True(packed.IsPacked);
        return (packed, oracle);
    }

    private static void AssertSameRow(BufferLine expected, BufferLine actual, string because)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(expected[i] == actual[i],
                $"{because}: column {i} is '{actual[i].Content}' w{actual[i].Width} {actual[i].Attributes}, " +
                $"expected '{expected[i].Content}' w{expected[i].Width} {expected[i].Attributes}");
            Assert.Equal(expected[i].Content, actual[i].Content);
            Assert.Equal(expected.GetWidth(i), actual.GetWidth(i));
            Assert.Equal(expected.GetCodePoint(i), actual.GetCodePoint(i));
            Assert.Equal(expected.HasContent(i), actual.HasContent(i));
        }

        // Out of range reads too: the packed form must not widen what the line admits to.
        Assert.Equal(expected[-1], actual[-1]);
        Assert.Equal(expected[expected.Length], actual[expected.Length]);
        Assert.Equal(expected.GetWidth(expected.Length), actual.GetWidth(expected.Length));

        Assert.Equal(expected.TranslateToString(), actual.TranslateToString());
        Assert.Equal(expected.TranslateToString(trimRight: true), actual.TranslateToString(trimRight: true));
        Assert.Equal(expected.TranslateToString(false, 3, 11), actual.TranslateToString(false, 3, 11));
        Assert.Equal(expected.GetTrimmedLength(), actual.GetTrimmedLength());
        Assert.Equal(expected.HasSnapshotContent(), actual.HasSnapshotContent());
        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.Equal(expected.HasWideCells, actual.HasWideCells);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_read_of_a_packed_row_matches_the_row_it_was(string kind)
    {
        var (packed, oracle) = Pair(kind);

        AssertSameRow(oracle, packed, kind);
        Assert.True(packed.IsPacked, "reading must not restore the row");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_write_restores_the_row_and_changes_only_what_it_wrote(string kind)
    {
        var (packed, oracle) = Pair(kind);

        var cell = new BufferCell("Z", 1, Colour(6));
        packed.SetCell(Cols / 2, ref cell);
        oracle.SetCell(Cols / 2, ref cell);

        Assert.False(packed.IsPacked);
        AssertSameRow(oracle, packed, kind);
    }

    /// <summary>
    /// Every operation that changes cells, applied to a packed line and to its unpacked twin. Each
    /// must restore the line (or keep it packed, for a resize that allows it) and leave the two
    /// identical.
    /// </summary>
    public static TheoryData<string, string> KindsAndOperations()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in Rows.Keys)
        {
            foreach (var operation in Operations.Keys)
                data.Add(kind, operation);
        }
        return data;
    }

    private static readonly BufferCell Red = new("r", 1, Colour(1));

    private static readonly Dictionary<string, Action<BufferLine>> Operations = new()
    {
        ["indexer"] = line => line[5] = Red,
        ["fill"] = line => line.Fill(Red, 4, 9),
        ["fill to end"] = line => line.Fill(Red, 30),
        ["fill whole row"] = line => line.Fill(Red),
        ["blank whole row"] = line => line.Fill(BufferCell.Space),
        ["replace cells"] = line => line.ReplaceCells(1, 6, Red),
        ["insert shift"] = line => line.CopyCellsFrom(line, 2, 5, Cols - 5, false),
        ["delete shift"] = line => line.CopyCellsFrom(line, 7, 2, Cols - 7, false),
        ["ascii run"] = line => line.SetSingleWidthRun(3, "run"u8, Colour(4)),
        ["char run"] = line => line.SetSingleWidthRun(3, "run".AsSpan(), Colour(4)),
        ["repair around"] = line => line.RepairAround(1, 3),
        ["narrow"] = line => line.Resize(Cols / 2, BufferCell.Space),
        ["narrow below the text"] = line => line.Resize(3, BufferCell.Space),
        ["widen"] = line => line.Resize(Cols + 17, BufferCell.Space),
        ["widen with colour"] = line =>
        {
            var fill = BufferCell.Space;
            fill.Attributes = Colour(256, 2);
            line.Resize(Cols + 9, fill);
        },
        ["reset in place"] = line => line.ResetInPlace(Red, isWrapped: true),
        ["copy from a plain line"] = line => line.CopyFrom(new BufferLine(Cols, Red)),
        ["copy from a narrower line"] = line => line.CopyFrom(new BufferLine(7, Red)),
    };

    [Theory]
    [MemberData(nameof(KindsAndOperations))]
    public void Operations_on_a_packed_row_match_the_same_on_an_unpacked_one(string kind, string operation)
    {
        var (packed, oracle) = Pair(kind);

        Operations[operation](packed);
        Operations[operation](oracle);

        AssertSameRow(oracle, packed, $"{kind} after {operation}");
        Assert.Equal(oracle.IsWrapped, packed.IsWrapped);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_packed_row_copied_out_reads_the_same(string kind)
    {
        var (packed, oracle) = Pair(kind);

        // Into a line with an array of the right size, which decodes into it...
        var intoArray = new BufferLine(Cols);
        intoArray.CopyFrom(packed);
        Assert.False(intoArray.IsPacked);
        AssertSameRow(oracle, intoArray, $"{kind} copied into a line");

        // ...into one of another width, which shares the packed form...
        var intoOther = new BufferLine(3);
        intoOther.CopyFrom(packed);
        AssertSameRow(oracle, intoOther, $"{kind} copied into a narrower line");

        // ...and cells copied across into a plain line.
        var target = new BufferLine(Cols);
        var reference = new BufferLine(Cols);
        target.CopyCellsFrom(packed, 0, 0, Cols, false);
        reference.CopyCellsFrom(oracle, 0, 0, Cols, false);
        AssertSameRow(reference, target, $"{kind} cells copied from");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_clone_of_a_packed_row_is_independent_of_it(string kind)
    {
        var (packed, oracle) = Pair(kind);

        var clone = packed.Clone();
        Assert.True(clone.IsPacked, "a clone shares the packed form rather than restoring it");
        AssertSameRow(oracle, clone, $"{kind} clone");

        clone[0] = Red;
        AssertSameRow(oracle, packed, $"{kind} after its clone was written");
        Assert.Equal(Red, clone[0]);
    }

    [Fact]
    public void Packing_moves_no_version_and_drops_the_cache()
    {
        var line = Rows["coloured build output"]();
        line.Cache = new object();
        var version = line.Version;

        Assert.True(line.Pack());
        Assert.Null(line.Cache);
        Assert.Equal(version, line.Version);

        // Reading does not move it either, and a cache set on the packed line stays.
        line.Cache = "runs";
        _ = line.TranslateToString();
        _ = line[3];
        Assert.Equal(version, line.Version);
        Assert.Equal("runs", line.Cache);

        // A write moves it and clears the cache, as on any line.
        line[3] = Red;
        Assert.NotEqual(version, line.Version);
        Assert.Null(line.Cache);
    }

    [Fact]
    public void A_row_that_would_not_shrink_is_left_as_it_is()
    {
        // Distinct attributes, astral code points, two-column widths and a cluster id in every cell:
        // the packed form of that is no smaller than the cells, so it is not worth making.
        var line = new BufferLine(8);
        for (var i = 0; i < 8; i++)
            line[i] = new BufferCell("\U0001F600\uFE0F", 2, Colour(i + 1));

        var before = line.ToArray();
        Assert.False(line.Pack());
        Assert.False(line.IsPacked);
        Assert.Equal(before, line.ToArray());
    }

    [Fact]
    public void A_packed_row_resized_within_its_form_stays_packed()
    {
        var line = Rows["plain text"]();
        Assert.True(line.Pack());

        line.Resize(Cols + 20, BufferCell.Space);
        Assert.True(line.IsPacked, "widening with the fill it already ends in needs nothing restored");

        line.Resize(Cols - 5, BufferCell.Space);
        Assert.True(line.IsPacked, "narrowing that keeps every stored cell needs nothing restored");

        var fill = BufferCell.Space;
        fill.Attributes = Colour(256, 3);
        line.Resize(Cols, fill);
        Assert.False(line.IsPacked, "new columns that differ from the fill have to be written");
    }

    [Fact]
    public void Marks_links_and_sized_runs_survive_packing_and_restoring()
    {
        var line = Rows["plain text"]();
        line.IsWrapped = true;
        line.LineAttribute = LineAttribute.DoubleWidth;
        line.AddMark(new LineMark(0, ShellIntegrationMark.PromptStart, null));
        line.AddLink(new LineHyperlink(2, 4, "https://example.com", "id"));
        line.NoteSizedRun(10, 4, new TextSizing(2, 0, 0, 0, default, default));

        var marks = line.Marks.ToArray();
        var links = line.Links.ToArray();
        var runs = line.SizedRuns.ToArray();

        Assert.True(line.Pack());
        AssertMetadata();

        line[30] = Red;
        Assert.False(line.IsPacked);
        AssertMetadata();

        void AssertMetadata()
        {
            Assert.True(line.IsWrapped);
            Assert.Equal(LineAttribute.DoubleWidth, line.LineAttribute);
            Assert.Equal(marks, line.Marks.ToArray());
            Assert.Equal(links, line.Links.ToArray());
            Assert.Equal(runs, line.SizedRuns.ToArray());
        }
    }

    [Fact]
    public void Blank_rows_share_one_packed_form()
    {
        var a = new BufferLine(Cols);
        var b = new BufferLine(Cols * 2);
        Assert.True(a.Pack());
        Assert.True(b.Pack());

        // The form is immutable, so sharing it is safe: writing one restores only that one.
        a[0] = Red;
        Assert.Equal(Red, a[0]);
        Assert.Equal(BufferCell.Space, b[0]);
        Assert.Equal(Cols * 2, b.Length);
        Assert.True(b.IsPacked);
    }
}
