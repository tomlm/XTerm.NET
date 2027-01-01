using System.Diagnostics;
using System.Reflection;
using System.Text;
using XTerm.Options;
using XTerm.Search;

namespace XTerm.Bench;

/// <summary>
/// What a row of scrollback costs to keep, by the kind of row on it, and what packing idle rows
/// saves -- with the cost of reading, searching and reflowing the history in each form.
/// </summary>
/// <remarks>
/// Compaction is reached by reflection, so this harness runs unchanged against a build of the
/// library from before it existed: drop that build's assembly in beside this one, as the CI perf
/// job does, and the unpacked column is the "before" figure.
/// </remarks>
public static class MemoryProbe
{
    private const string Esc = "\u001b";

    private static readonly MethodInfo? Compact =
        typeof(Terminal).GetMethod("CompactScrollback", [typeof(int)]);

    private static readonly PropertyInfo? CompactOption =
        typeof(TerminalOptions).GetProperty("CompactScrollback");

    private static readonly (string Name, Func<int, int, string> Row)[] Kinds =
    [
        ("plain text", (i, _) =>
            $"-rw-r--r--  1 user  staff  {i * 37 % 90000,6} Jan  1 00:00 src/file-{i}.cs"),
        ("coloured build output", (i, _) =>
            $"{Esc}[1msrc/Module{i % 40}/File{i}.cs({i % 300},17): {Esc}[31merror{Esc}[0m " +
            $"{Esc}[1mCS0168{Esc}[0m: unused '{Esc}[36mvalue{Esc}[0m'"),
        ("CJK and emoji", (i, _) =>
            $"日本語のテキスト {i} \U0001F600 한국어 텍스트 \U0001F468\u200D\U0001F469\u200D\U0001F467 中文 \U0001F1EF\U0001F1F5 e\u0301"),
        ("full-width styled", (i, _) =>
            $"{Esc}[44;97m {i,6} | build {Esc}[1mpassed{Esc}[22m | 00:{i % 60:00} {Esc}[K{Esc}[0m"),
        ("truecolor, every cell", (i, cols) =>
        {
            var sb = new StringBuilder();
            for (var x = 0; x < cols; x++)
                sb.Append($"{Esc}[38;2;{x * 3 % 256};{(i + x) % 256};{i % 256}m#");
            return sb.Append($"{Esc}[0m").ToString();
        }),
    ];

    public static void Run(int rows, int[] widths)
    {
        Console.WriteLine($"compaction {(Compact is null ? "NOT in this build: packed columns are n/a" : "available")}");
        Console.WriteLine($"{rows:N0} rows of each kind; bytes are retained heap per row, times are per row");
        Console.WriteLine();
        Console.WriteLine($"{"kind",-22} {"cols",4} {"unpacked",9} {"packed",8} {"saved",6} {"pack",7} " +
                          $"{"read u",7} {"read p",7} {"find u",7} {"find p",7} {"reflow u",9} {"reflow p",9} {"still",6}");
        Console.WriteLine($"{"",-22} {"",4} {"B/row",9} {"B/row",8} {"",6} {"ns",7} " +
                          $"{"ns",7} {"ns",7} {"ns",7} {"ns",7} {"ns",9} {"ns",9} {"packed",6}");
        Console.WriteLine(new string('-', 124));

        // Two discarded passes with a pause after each, so every path below is timed as tier-1
        // code rather than the first time it runs.
        for (var warm = 0; warm < 2; warm++)
        {
            foreach (var (name, row) in Kinds)
                Measure(name, row, widths[0], Math.Min(rows, 500), print: false);
            Thread.Sleep(500);
        }

        foreach (var cols in widths)
        {
            foreach (var (name, row) in Kinds)
                Measure(name, row, cols, rows, print: true);
        }

        Console.WriteLine();
        Console.WriteLine("A flood over full, packed history: a recycled packed row has no array to reuse, so each");
        Console.WriteLine("takes a fresh one until the history has turned over once. Bytes allocated per row written:");
        Console.WriteLine($"{"cols",4} {"history",8} {"1st turnover",13} {"2nd turnover",13}");
        foreach (var cols in widths)
            Recycling(cols, rows);
    }

    private static void Recycling(int cols, int rows)
    {
        var options = new TerminalOptions { Cols = cols, Rows = 24, Scrollback = rows };
        CompactOption?.SetValue(options, false);
        using var terminal = new Terminal(options);

        var line = new string('x', cols / 2) + "\r\n";
        var fill = new StringBuilder();
        for (var i = 0; i < rows + 24; i++)
            fill.Append(line);
        var turnover = fill.ToString();

        terminal.Write(turnover);   // history full
        if (Compact is not null)
        {
            CompactOption!.SetValue(terminal.Options, true);
            Compact.Invoke(terminal, [int.MaxValue]);
            CompactOption.SetValue(terminal.Options, false);   // nothing packs during the flood
        }

        var first = AllocatedPerRow(terminal, turnover, rows + 24);
        var second = AllocatedPerRow(terminal, turnover, rows + 24);
        Console.WriteLine($"{cols,4} {rows,8:N0} {first,13:N0} {second,13:N0}");
    }

    private static double AllocatedPerRow(Terminal terminal, string text, int rows)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        terminal.Write(text);
        return (double)(GC.GetAllocatedBytesForCurrentThread() - before) / rows;
    }

    private static void Measure(string name, Func<int, int, string> row, int cols, int rows, bool print)
    {
        var options = new TerminalOptions { Cols = cols, Rows = 24, Scrollback = rows };
        CompactOption?.SetValue(options, false);   // nothing packs until this asks
        using var terminal = new Terminal(options);

        var empty = Retained();
        var linesBefore = terminal.Buffer.Lines.Length;

        var chunk = new StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            chunk.Append(row(i, cols)).Append("\r\n");
            if (chunk.Length > 16_384)
            {
                terminal.Write(chunk.ToString());
                chunk.Clear();
            }
        }
        terminal.Write(chunk.ToString());

        var added = terminal.Buffer.Lines.Length - linesBefore;   // rows the stream added to the buffer
        var unpacked = (Retained() - empty) / added;
        var readUnpacked = Best(() => ReadAll(terminal));
        var findUnpacked = Best(() => Find(terminal));

        if (Compact is null)
        {
            if (!print)
                return;

            Console.WriteLine($"{name,-22} {cols,4} {unpacked,9:N0} {"n/a",8} {"",6} {"",7} {readUnpacked,7:N0} {"",7} {findUnpacked,7:N0}");
            return;
        }

        CompactOption!.SetValue(terminal.Options, true);
        var sw = Stopwatch.StartNew();
        Compact.Invoke(terminal, [int.MaxValue]);
        var pack = sw.Elapsed.TotalNanoseconds / terminal.Buffer.YBase;

        var packed = (Retained() - empty) / added;
        var readPacked = Best(() => ReadAll(terminal));
        var findPacked = Best(() => Find(terminal));

        // A reflow each way over the packed history, and then how much of it is still packed: the
        // rows a narrowing rewrites are restored, and the next idle pass packs them again. Each
        // round repacks first, so every one starts from packed history.
        var stillPacked = 0.0;
        var reflowPacked = Best(() =>
        {
            Compact.Invoke(terminal, [int.MaxValue]);
            var ns = Reflow(terminal, cols);
            stillPacked = PackedShare(terminal);
            return ns;
        });

        using var twin = new Terminal(new TerminalOptions { Cols = cols, Rows = 24, Scrollback = rows });
        CompactOption.SetValue(twin.Options, false);
        for (var i = 0; i < rows; i++)
            twin.Write(row(i, cols) + "\r\n");
        var reflowUnpacked = Best(() => Reflow(twin, cols));

        if (!print)
            return;

        Console.WriteLine($"{name,-22} {cols,4} {unpacked,9:N0} {packed,8:N0} {1 - packed / unpacked,6:P0} {pack,7:N0} " +
                          $"{readUnpacked,7:N0} {readPacked,7:N0} {findUnpacked,7:N0} {findPacked,7:N0} " +
                          $"{reflowUnpacked,9:N0} {reflowPacked,9:N0} {stillPacked,6:P0}");
    }

    /// <summary>
    /// Live bytes on the managed heap after a compacting collection. <c>GC.GetTotalMemory</c> is
    /// not used: under the regions GC it counts reserved space and read 3,923 bytes for a
    /// 1,920-byte array.
    /// </summary>
    private static double Retained()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        long live = 0;
        foreach (var generation in info.GenerationInfo)
            live += generation.SizeAfterBytes - generation.FragmentationAfterBytes;
        return live;
    }

    private static double Best(Func<double> measure)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 3; i++)
            best = Math.Min(best, measure());
        return best;
    }

    /// <summary>Every cell of every row, as a renderer reads them: nanoseconds per row.</summary>
    private static double ReadAll(Terminal terminal)
    {
        var lines = terminal.Buffer.Lines;
        long sum = 0;
        var sw = Stopwatch.StartNew();
        for (var r = 0; r < lines.Length; r++)
        {
            var line = lines[r]!;
            for (var c = 0; c < line.Length; c++)
            {
                var cell = line[c];
                sum += cell.CodePoint + cell.Attributes.Fg;
            }
        }
        sw.Stop();
        GC.KeepAlive(sum);
        return sw.Elapsed.TotalNanoseconds / lines.Length;
    }

    /// <summary>A find over the whole buffer: nanoseconds per row.</summary>
    private static double Find(Terminal terminal)
    {
        using var search = new BufferSearch(terminal);
        var sw = Stopwatch.StartNew();
        search.Find("zq");   // matches nothing, so every row is walked to the end
        sw.Stop();
        return sw.Elapsed.TotalNanoseconds / terminal.Buffer.Length;
    }

    private static double Reflow(Terminal terminal, int cols)
    {
        var sw = Stopwatch.StartNew();
        terminal.Resize(cols - 10, terminal.Rows);
        terminal.Resize(cols, terminal.Rows);
        sw.Stop();
        return sw.Elapsed.TotalNanoseconds / terminal.Buffer.Length;
    }

    private static double PackedShare(Terminal terminal)
    {
        var isPacked = typeof(XTerm.Buffer.BufferLine).GetProperty("IsPacked", BindingFlags.NonPublic | BindingFlags.Instance);
        if (isPacked is null)
            return 0;

        var history = terminal.Buffer.YBase;
        var packed = 0;
        for (var r = 0; r < history; r++)
        {
            if ((bool)isPacked.GetValue(terminal.Buffer.Lines[r])!)
                packed++;
        }
        return history == 0 ? 0 : (double)packed / history;
    }
}
