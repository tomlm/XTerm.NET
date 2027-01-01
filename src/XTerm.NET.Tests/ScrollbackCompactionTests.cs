using System.Text;
using XTerm.Buffer;
using XTerm.Options;
using XTerm.Search;
using XTerm.Tests.Graphics;

namespace XTerm.Tests;

/// <summary>
/// Compacting the scrollback, seen from outside: whatever the terminal holds and whatever is done
/// to it afterwards, a terminal whose history is packed answers exactly as one whose history is not.
/// </summary>
/// <remarks>
/// Every test runs two terminals over the same input, one with
/// <see cref="TerminalOptions.CompactScrollback"/> and one without, packs the first, and compares
/// the two row by row and cell by cell. The unpacked twin is the oracle, so nothing here depends on
/// expected values written down by hand.
/// </remarks>
public class ScrollbackCompactionTests
{
    private const string Esc = "\u001b";
    private const string St = Esc + "\\";

    private static Terminal Make(bool compact, int cols = 40, int rows = 8, int scrollback = 500)
        => new(new TerminalOptions
        {
            Cols = cols,
            Rows = rows,
            Scrollback = scrollback,
            CompactScrollback = compact,
            CellWidthPixels = 2,
            CellHeightPixels = 3,
        });

    private static string KittyImage()
    {
        // Four by six pixels: two cells by two at the 2x3 cell size above.
        var rgba = new byte[4 * 6 * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 200;
            rgba[i + 3] = 255;
        }
        return $"{Esc}_Ga=T,f=32,s=4,v=6,q=2;{Convert.ToBase64String(rgba)}{St}";
    }

    /// <summary>Output with a row of every kind in it, pushed up into the scrollback.</summary>
    private static string EveryKindOfRow(int repeat, int rows)
    {
        var sb = new StringBuilder();
        for (var n = 0; n < repeat; n++)
        {
            sb.Append($"plain line {n} with some words\r\n");
            sb.Append($"{Esc}[32m[ok]{Esc}[0m {Esc}[1;33mwarn{Esc}[22m src/f{n}.cs(12,5): {Esc}[4;31mCS0168{Esc}[0m\r\n");
            sb.Append("世界 \U0001F600 e\u0301 \U0001F468\u200D\U0001F469\u200D\U0001F467 \U0001F1EF\U0001F1F5 한국어\r\n");
            sb.Append($"{Esc}[44;37m NORMAL  main.cs {Esc}[K{Esc}[0m\r\n");
            for (var x = 0; x < 30; x++)
                sb.Append($"{Esc}[38;2;{x * 8};{255 - x * 8};{n * 40}m█");
            sb.Append($"{Esc}[0m\r\n");
            sb.Append($"see {Esc}]8;id=l{n};https://example.com/{n}{St}the docs{Esc}]8;;{St} here\r\n");
            sb.Append($"{Esc}]133;A{St}$ {Esc}]133;B{St}make{Esc}]133;C{St}\r\n{Esc}]133;D;{n}{St}");
            sb.Append(new string('w', 95)).Append("\r\n");
            sb.Append($"{Esc}#6double width\r\n");
            sb.Append($"{Esc}]66;s=2;big{St}\r\n\r\n");
            sb.Append($"{Esc}P0;1;0q#0;2;100;0;0!4~-!4~{St}\r\n");
            sb.Append(KittyImage()).Append("\r\n\r\n");
            sb.Append("\r\n\r\n");
        }

        sb.Append(new string('\n', rows + 2));
        return sb.ToString();
    }

    private sealed class TwinTerminals(Terminal packed, Terminal oracle) : IDisposable
    {
        public Terminal Packed { get; } = packed;
        public Terminal Oracle { get; } = oracle;

        public void Deconstruct(out Terminal packedTerminal, out Terminal oracleTerminal)
        {
            packedTerminal = Packed;
            oracleTerminal = Oracle;
        }

        public void Dispose()
        {
            Packed.Dispose();
            Oracle.Dispose();
        }
    }

    private static TwinTerminals Twins(int repeat = 3, int cols = 40, int rows = 8, int scrollback = 500)
    {
        var packed = Make(compact: true, cols, rows, scrollback);
        var oracle = Make(compact: false, cols, rows, scrollback);
        var output = EveryKindOfRow(repeat, rows);
        packed.Write(output);
        oracle.Write(output);
        return new TwinTerminals(packed, oracle);
    }

    /// <summary>Packs everything packable, and checks that was the whole of the scrollback.</summary>
    private static void CompactAll(Terminal terminal)
    {
        terminal.CompactScrollback();
        var buffer = terminal.Buffer;
        Assert.True(buffer.YBase > 0, "the test needs some scrollback");
        for (var row = 0; row < buffer.YBase; row++)
            Assert.True(buffer.Lines[row]!.IsPacked, $"history row {row} did not pack");
    }

    /// <summary>
    /// A placement without its image id and serial, which are numbered across every terminal in the
    /// process and so differ between the twins by construction.
    /// </summary>
    private static object Describe(XTerm.Graphics.LinePlacement p)
        => (p.PlacementId, p.ClientImageId, p.Column, p.Cols, p.SrcX, p.SrcY, p.SrcWidth, p.SrcHeight,
            p.OffsetX, p.OffsetY, p.ZIndex, p.Kind, p.PxPerCellX, p.PxPerCellY);

    private static void AssertSameBuffers(Terminal oracle, Terminal packed, string because)
    {
        var expected = oracle.Buffer;
        var actual = packed.Buffer;

        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.YBase, actual.YBase);
        Assert.Equal(expected.YDisp, actual.YDisp);
        Assert.Equal(expected.X, actual.X);
        Assert.Equal(expected.Y, actual.Y);

        for (var row = 0; row < expected.Length; row++)
        {
            var e = expected.Lines[row]!;
            var a = actual.Lines[row]!;
            var where = $"{because}, row {row}";

            Assert.True(e.Length == a.Length, $"{where}: length {a.Length}, expected {e.Length}");
            for (var col = 0; col < e.Length; col++)
            {
                if (e[col] != a[col])
                {
                    Assert.Fail($"{where}, column {col}: '{a[col].Content}' w{a[col].Width} {a[col].Attributes}, " +
                                $"expected '{e[col].Content}' w{e[col].Width} {e[col].Attributes}");
                }
            }

            Assert.Equal(e.TranslateToString(), a.TranslateToString());
            Assert.Equal(e.GetTrimmedLength(), a.GetTrimmedLength());
            Assert.True(e.IsWrapped == a.IsWrapped, $"{where}: wrapped flag");
            Assert.Equal(e.LineAttribute, a.LineAttribute);
            Assert.Equal(e.Marks.ToArray(), a.Marks.ToArray());
            Assert.Equal(e.Links.ToArray(), a.Links.ToArray());
            Assert.Equal(e.SizedRuns.ToArray(), a.SizedRuns.ToArray());
            Assert.Equal(e.Placements.Select(Describe), a.Placements.Select(Describe));
            Assert.Equal(e.Images.Select(i => (i.PixelWidth, i.PixelHeight)), a.Images.Select(i => (i.PixelWidth, i.PixelHeight)));
            Assert.Equal(e.Sixel is null, a.Sixel is null);
            if (e.Sixel is not null)
                Assert.Equal(ImageAssertions.StripPixels(e.Sixel), ImageAssertions.StripPixels(a.Sixel!));
            Assert.True(e.Version == a.Version, $"{where}: version {a.Version}, expected {e.Version}");
        }
    }

    [Fact]
    public void Packed_history_reads_exactly_as_it_did_unpacked()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;

        CompactAll(packed);

        // The kinds of row the metadata lives on, packed like the rest.
        var history = Enumerable.Range(0, packed.Buffer.YBase).Select(r => packed.Buffer.Lines[r]!).ToList();
        Assert.Contains(history, l => l.HasLinks);
        Assert.Contains(history, l => l.HasMarks);
        Assert.Contains(history, l => l.HasSizedRuns);
        Assert.Contains(history, l => l.Sixel is not null);
        Assert.Contains(history, l => l.Placements.Count > 0);
        Assert.Contains(history, l => l.IsWrapped);
        Assert.Contains(history, l => l.LineAttribute != LineAttribute.Normal);
        Assert.Contains(history, l => l.HasWideCells);

        AssertSameBuffers(oracle, packed, "after packing");
    }

    [Fact]
    public void Searching_packed_history_finds_what_it_found_before()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;
        CompactAll(packed);

        using var expected = new BufferSearch(oracle);
        using var actual = new BufferSearch(packed);

        foreach (var (needle, options) in new (string, SearchOptions)[]
                 {
                     ("warn", default),
                     ("CS0168", new SearchOptions { CaseSensitive = true }),
                     ("世界", default),
                     ("\U0001F600", default),
                     ("docs", new SearchOptions { WholeWord = true }),
                     ("ww", default),
                 })
        {
            Assert.Equal(expected.Find(needle, options), actual.Find(needle, options));
            Assert.True(actual.Count > 0, $"'{needle}' should be found at least once");
            for (var row = 0; row < oracle.Buffer.Length; row++)
                Assert.Equal(expected.HitsOnRow(row).ToArray(), actual.HitsOnRow(row).ToArray());
        }
    }

    [Fact]
    public void Selecting_packed_history_copies_the_same_text()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;
        CompactAll(packed);

        oracle.Selection.SelectAll();
        packed.Selection.SelectAll();

        Assert.Equal(oracle.Selection.GetSelectionText(), packed.Selection.GetSelectionText());
    }

    [Fact]
    public void Resizing_packed_history_reflows_it_as_before()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;

        foreach (var (cols, rows) in new[] { (25, 8), (60, 8), (40, 12), (40, 5), (17, 9), (80, 6), (40, 8) })
        {
            // Packed again before each step, so every resize starts from packed history -- the
            // previous one restored whatever it reflowed.
            packed.CompactScrollback();

            packed.Resize(cols, rows);
            oracle.Resize(cols, rows);
            AssertSameBuffers(oracle, packed, $"after resizing to {cols}x{rows}");
        }

        // Reflow restored the rows it rewrote; packing after a resize reaches them again.
        CompactAll(packed);
        AssertSameBuffers(oracle, packed, "after packing the reflowed history");
    }

    [Fact]
    public void Writing_after_packing_matches_including_rows_recycled_off_the_top()
    {
        using var twins = Twins(repeat: 3, scrollback: 60);
        var (packed, oracle) = twins;
        CompactAll(packed);

        // Enough to go round the ring, so the oldest rows -- packed -- are reused for new ones.
        var more = new StringBuilder();
        for (var i = 0; i < 90; i++)
            more.Append($"{Esc}[3{i % 8}mnew line {i}{Esc}[0m\r\n");

        packed.Write(more.ToString());
        oracle.Write(more.ToString());
        AssertSameBuffers(oracle, packed, "after scrolling round the ring");

        packed.CompactScrollback();
        packed.Options.Scrollback = 20;
        oracle.Options.Scrollback = 20;
        AssertSameBuffers(oracle, packed, "after shrinking the scrollback");

        packed.CompactScrollback();
        packed.Write($"{Esc}[3J{Esc}[Hover{Esc}[2;5Hwrite");
        oracle.Write($"{Esc}[3J{Esc}[Hover{Esc}[2;5Hwrite");
        AssertSameBuffers(oracle, packed, "after clearing the scrollback");
    }

    [Fact]
    public void Growing_the_window_over_packed_rows_then_writing_on_them_matches()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;
        CompactAll(packed);

        // Taller pulls packed history back onto the screen, where writes land.
        packed.Resize(40, 20);
        oracle.Resize(40, 20);
        packed.Write($"{Esc}[H{Esc}[2Mtop{Esc}[5;3H{Esc}[4@ins{Esc}[7;1H{Esc}[K{Esc}[10;10H{Esc}[3P");
        oracle.Write($"{Esc}[H{Esc}[2Mtop{Esc}[5;3H{Esc}[4@ins{Esc}[7;1H{Esc}[K{Esc}[10;10H{Esc}[3P");

        AssertSameBuffers(oracle, packed, "after writing over rows brought back from the scrollback");
    }

    [Fact]
    public void Clearing_packed_history_blanks_it_and_leaves_it_packed()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;
        CompactAll(packed);
        var history = packed.Buffer.YBase;
        var withSizedRuns = Enumerable.Range(0, history).Where(row => packed.Buffer.Lines[row]!.HasSizedRuns).ToArray();
        Assert.NotEmpty(withSizedRuns);

        packed.Clear();
        oracle.Clear();

        AssertSameBuffers(oracle, packed, "after clearing");

        // A blank row takes the shared blank form without being restored first. The rows that held
        // an OSC 66 block are the exception: erasing the block rewrites its cells, which restores
        // the row, as any write does.
        var unpacked = Enumerable.Range(0, history).Where(row => !packed.Buffer.Lines[row]!.IsPacked).ToArray();
        Assert.Equal(withSizedRuns, unpacked);
    }

    [Fact]
    public void Packing_changes_no_row_as_far_as_change_tracking_can_tell()
    {
        using var twins = Twins();
        var (packed, oracle) = twins;

        // Looking at the history, so the rows being packed are the rows on screen.
        packed.Buffer.ScrollToTop();
        var version = packed.RefreshContentVersion();

        CompactAll(packed);

        Assert.Equal(version, packed.RefreshContentVersion());
        Span<bool> changed = stackalloc bool[packed.Rows];
        Assert.Equal(0, packed.CopyChangedRows(version, changed));
    }

    [Fact]
    public void A_reader_on_another_thread_sees_the_same_row_while_it_is_packed_and_restored()
    {
        // Off, so nothing packs but the calls below.
        using var terminal = Make(compact: false);
        terminal.Write(EveryKindOfRow(repeat: 1, rows: 8));

        var line = terminal.Buffer.Lines[1]!;   // the coloured build-output row
        var expected = line.ToArray();
        var text = line.TranslateToString();
        var cell = line[0];

        var stop = false;
        var passes = 0;
        string? failure = null;

        var reader = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    for (var col = 0; col < expected.Length; col++)
                    {
                        if (line[col] != expected[col] || line.GetCodePoint(col) != expected[col].CodePoint
                            || line.GetWidth(col) != expected[col].Width)
                        {
                            failure = $"column {col} read differently";
                            return;
                        }
                    }

                    if (line.TranslateToString() != text)
                    {
                        failure = "the text read differently";
                        return;
                    }

                    Volatile.Write(ref passes, passes + 1);
                }
            }
            catch (Exception ex)
            {
                failure = ex.ToString();
            }
        }) { IsBackground = true };

        reader.Start();
        var packedEveryTime = true;
        try
        {
            // The reader is through a whole pass, so it is running, before the row starts switching.
            while (Volatile.Read(ref passes) == 0 && failure is null)
                Thread.SpinWait(1);

            for (var i = 0; i < 5000 && failure is null; i++)
            {
                packedEveryTime &= line.Pack();
                line.SetCell(0, ref cell);   // the same content, written back: restores the row
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            reader.Join();
        }

        Assert.Null(failure);
        Assert.True(packedEveryTime);
    }

    private static int UnpackedHistoryRows(Terminal terminal)
        => Enumerable.Range(0, terminal.Buffer.YBase).Count(row => !terminal.Buffer.Lines[row]!.IsPacked);

    [Fact]
    public void Writes_back_to_back_pack_nothing_and_the_first_after_a_pause_packs_the_scrollback()
    {
        using var terminal = Make(compact: true);
        long now = 1_000;
        terminal.IdleClock = () => now;

        // The first write follows the longest pause there is, so it packs the history it made.
        terminal.Write(EveryKindOfRow(repeat: 2, rows: 8));
        Assert.Equal(0, UnpackedHistoryRows(terminal));

        // A flood: writes with no time between them leave what they add alone.
        terminal.Write(EveryKindOfRow(repeat: 2, rows: 8));
        now += 49;
        terminal.Write(EveryKindOfRow(repeat: 1, rows: 8));
        var unpacked = UnpackedHistoryRows(terminal);
        Assert.True(unpacked > 0, "writes inside the idle gap packed rows");

        // And the write after a pause packs them, once its own output is in.
        now += 50;
        terminal.Write("x");
        Assert.Equal(0, UnpackedHistoryRows(terminal));
    }

    [Fact]
    public void A_pause_packs_at_most_a_bounded_number_of_rows()
    {
        using var terminal = Make(compact: true, scrollback: 3000);
        long now = 1_000;
        terminal.IdleClock = () => now;
        terminal.Write("start");

        var flood = new StringBuilder();
        for (var i = 0; i < 1500; i++)
            flood.Append("line ").Append(i).Append("\r\n");
        terminal.Write(flood.ToString());
        var before = UnpackedHistoryRows(terminal);
        Assert.True(before > 1024);

        now += 50;
        terminal.Write("x");
        Assert.Equal(before - 1024, UnpackedHistoryRows(terminal));

        now += 50;
        terminal.Write("y");
        Assert.Equal(0, UnpackedHistoryRows(terminal));
    }

    [Fact]
    public void Turned_off_nothing_is_packed()
    {
        using var terminal = Make(compact: false);
        long now = 1_000;
        terminal.IdleClock = () => now;
        terminal.Write(EveryKindOfRow(repeat: 2, rows: 8));
        now += 1_000;
        terminal.Write("x");

        Assert.Equal(0, terminal.CompactScrollback());
        for (var row = 0; row < terminal.Buffer.Length; row++)
            Assert.False(terminal.Buffer.Lines[row]!.IsPacked);

        // And live: turning it off on a terminal that had it on stops the packing.
        using var live = Make(compact: true);
        live.Options.CompactScrollback = false;
        live.Write(EveryKindOfRow(repeat: 2, rows: 8));
        Assert.Equal(0, live.CompactScrollback());
        live.Options.CompactScrollback = true;
        Assert.True(live.CompactScrollback() > 0);
    }

    [Fact]
    public void Packing_resumes_where_it_stopped()
    {
        using var terminal = Make(compact: true);
        terminal.Options.CompactScrollback = false;   // keep the writes below from packing anything
        terminal.Write(EveryKindOfRow(repeat: 3, rows: 8));
        terminal.Options.CompactScrollback = true;

        var history = terminal.Buffer.YBase;
        Assert.Equal(10, terminal.CompactScrollback(10));
        Assert.Equal(history - 10, terminal.CompactScrollback());
        Assert.Equal(0, terminal.CompactScrollback());
    }
}
