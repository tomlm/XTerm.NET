using System.Text;
using XTerm.Options;

namespace XTerm.Tests;

public class LegacyGraphemeWidthTests
{
    private const string Unicode = "\u001b[?2027h";
    private const string Restore = "\u001b[?2027l";
    private const string Query = "\u001b[?2027$p";
    private const string Joined = "👩\u200d💻";

    private static Terminal Legacy(int cols = 20) =>
        new(new TerminalOptions { Cols = cols, Rows = 3, LegacyGraphemeWidth = true });

    [Fact]
    public void The_method_is_fixed_at_creation_and_switches_only_affect_future_text()
    {
        var options = new TerminalOptions();
        Assert.False(options.LegacyGraphemeWidth);
        var standard = new Terminal(options);
        options.LegacyGraphemeWidth = true;
        var legacy = new Terminal(options);
        options.LegacyGraphemeWidth = false;
        Assert.True(legacy.Options.LegacyGraphemeWidth);
        legacy.Options.LegacyGraphemeWidth = false;
        standard.Options.LegacyGraphemeWidth = true;

        standard.Write(Restore + Joined);
        Assert.Equal(2, standard.Buffer.X);
        legacy.Write(Joined + Unicode + Joined + Restore + Joined);
        var line = legacy.Buffer.Lines[0]!;
        Assert.Equal("👩\u200d", line[0].Content);
        Assert.Equal("💻", line[2].Content);
        Assert.Equal(Joined, line[4].Content);
        Assert.Equal("👩\u200d", line[6].Content);
        Assert.Equal("💻", line[8].Content);
        Assert.Equal(10, legacy.Buffer.X);
    }

    [Theory]
    [InlineData("👩\u200d", "💻")]
    [InlineData("🇺", "🇸")]
    [InlineData("👍", "🏽")]
    [InlineData("界", "漢")]
    public void Positive_width_components_keep_their_own_spacers(string first, string second)
    {
        var terminal = Legacy();
        foreach (var unit in first)
            terminal.Write(unit.ToString());
        foreach (var b in Encoding.UTF8.GetBytes(second))
            terminal.Write(new[] { b });
        terminal.Write("X");

        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal(first, line[0].Content);
        Assert.Equal(2, line[0].Width);
        Assert.Equal(0, line[1].Width);
        Assert.Equal(second, line[2].Content);
        Assert.Equal(2, line[2].Width);
        Assert.Equal(0, line[3].Width);
        Assert.Equal("X", line[4].Content);
        Assert.Equal(5, terminal.Buffer.X);
    }

    [Theory]
    [InlineData("e\u0301", 1)]
    [InlineData("✔\ufe0f", 1)]
    [InlineData("界\ufe0e", 2)]
    [InlineData("界\u0301", 2)]
    [InlineData("\u0915\u093e", 1)]
    public void Zero_width_marks_and_REP_preserve_the_base_width(string text, int width)
    {
        var terminal = Legacy();
        terminal.Write(text[..1]);
        terminal.Write(text[1..] + "\u001b[bX");

        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal(text, line[0].Content);
        Assert.Equal(width, line[0].Width);
        Assert.Equal(text, line[width].Content);
        Assert.Equal(width, line[width].Width);
        Assert.Equal("X", line[2 * width].Content);
        Assert.Equal(2 * width + 1, terminal.Buffer.X);
    }

    [Theory]
    [InlineData("\u001b[!p")] // DECSTR
    [InlineData("\u001bc")]   // RIS
    public void Reports_the_active_method_and_resets_to_the_snapshot(string reset)
    {
        var terminal = Legacy();
        var replies = new List<string>();
        terminal.DataReceived += (_, e) => replies.Add(e.Data);
        terminal.Write(Query + Unicode + Query + Restore + Query);
        terminal.Write(Unicode + "\u001b[?2027s" + Restore + "\u001b[?2027r" + Query);
        terminal.Write(reset + "\u001b[?2027r" + Query + Joined);

        const string off = "\u001b[?2027;2$y";
        const string on = "\u001b[?2027;1$y";
        Assert.Equal(new[] { off, on, off, on, off }, replies);
        Assert.Equal(4, terminal.Buffer.X);
    }

    [Theory]
    [InlineData("👩\u200d", "💻")]
    [InlineData("🇺", "🇸")]
    public void Switching_away_and_back_breaks_pending_joins(string first, string second)
    {
        var terminal = Legacy();
        terminal.Write(Unicode + first);
        terminal.Write(Restore + Unicode + second);

        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal(first, line[0].Content);
        Assert.Equal(second, line[2].Content);
        Assert.Equal(4, terminal.Buffer.X);
    }

    [Fact]
    public void An_unchanged_Unicode_method_keeps_a_pending_join()
    {
        var terminal = new Terminal();
        terminal.Write("👩\u200d" + Restore);
        terminal.Write("💻");
        Assert.Equal(Joined, terminal.Buffer.Lines[0]![0].Content);
        Assert.Equal(2, terminal.Buffer.X);
    }

    [Fact]
    public void A_soft_reset_keeps_Unicode_presentation_on_a_default_terminal()
    {
        var terminal = new Terminal();
        terminal.Write("✔\u001b[!p\ufe0f");
        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal("✔\ufe0f", line[0].Content);
        Assert.Equal(2, line[0].Width);
        Assert.Equal(0, line[1].Width);
        Assert.Equal(2, terminal.Buffer.X);
    }

    [Fact]
    public void A_selector_after_a_switch_cannot_widen_the_old_cell()
    {
        var terminal = Legacy();
        terminal.Write("✔" + Unicode + "\ufe0f✔\ufe0f");

        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal(1, line[0].Width);
        Assert.Equal(2, line[1].Width);
        Assert.Equal(0, line[2].Width);
        Assert.Equal(3, terminal.Buffer.X);
    }

    [Theory]
    [InlineData(2, "", 0)]
    [InlineData(5, "\u001b[?69h\u001b[2;3s\u001b[?6h", 1)] // right margin
    [InlineData(6, "\u001b[?69h\u001b[2;3s\u001b[1;5H", 4)] // beyond the margin
    public void With_wrap_disabled_only_a_filled_last_column_owns_the_mark(int cols, string setup, int start)
    {
        var terminal = Legacy(cols);
        terminal.Write(setup + "\u001b[?7lA");
        terminal.Write("\u0301");
        terminal.Write("B");
        terminal.Write("\u200c");
        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal("A\u0301", line[start].Content);
        Assert.Equal("B\u200c", line[start + 1].Content);
        terminal.Write("\u001b[b");
        Assert.Equal("B\u200c", line[start + 1].Content);
        Assert.Equal(start + 1, terminal.Buffer.X);
    }

    [Fact]
    public void A_cursor_move_cancels_the_parked_position_even_at_the_same_column()
    {
        var terminal = Legacy(2);
        terminal.Write("\u001b[?7lAB\u200c");
        terminal.Write("\u001b[1;2H\u0301");
        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal("A\u0301", line[0].Content);
        Assert.Equal("B\u200c", line[1].Content);
    }

    [Fact]
    public void Only_a_pending_wrap_at_the_pane_boundary_can_reach_the_right_margin()
    {
        var terminal = Legacy(5);
        terminal.Write("\u001b[?69h\u001b[2;3s\u001b[1;2HAB");
        terminal.Write("\u0301");
        Assert.Equal(3, terminal.Buffer.X);
        terminal.Write("\u001b[1;4H\u0300");
        Assert.Equal("B\u0301", terminal.Buffer.Lines[0]![2].Content);
        Assert.Equal(3, terminal.Buffer.X);
    }

    [Fact]
    public void Successive_marks_after_a_switch_keep_the_old_width_until_a_new_base()
    {
        var terminal = Legacy();
        terminal.Write("✔" + Unicode + "\u0301");
        terminal.Write("\ufe0f");
        terminal.Write("✔\ufe0f");
        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal("✔\u0301\ufe0f", line[0].Content);
        Assert.Equal(1, line[0].Width);
        Assert.Equal(2, line[1].Width);
        Assert.Equal(3, terminal.Buffer.X);
    }

    [Fact]
    public void A_hard_newline_after_a_wrapped_row_does_not_reopen_it()
    {
        var terminal = Legacy(2);
        terminal.Write("abcd\r\n");
        terminal.Write("\u1161");
        Assert.True(terminal.Buffer.Lines[1]!.IsWrapped);
        Assert.Equal("d", terminal.Buffer.Lines[1]![1].Content);
        Assert.Equal(2, terminal.Buffer.Y);
        Assert.Equal(0, terminal.Buffer.X);
    }

    [Fact]
    public void A_mark_at_the_start_of_a_soft_continuation_reaches_the_previous_row()
    {
        var terminal = Legacy(2);
        terminal.Write("abc\r");
        terminal.Write("\u0301");
        Assert.True(terminal.Buffer.Lines[1]!.IsWrapped);
        Assert.Equal("b\u0301", terminal.Buffer.Lines[0]![1].Content);
        Assert.Equal("c", terminal.Buffer.Lines[1]![0].Content);
        Assert.Equal(0, terminal.Buffer.X);
    }

    [Theory]
    [InlineData("A", 1)]
    [InlineData("界", 2)] // the spacer is in the pane, the base outside
    public void A_mark_inside_a_pane_cannot_reach_left_of_its_margin(string text, int col)
    {
        var terminal = Legacy(3);
        terminal.Write(text + "\u001b[?69h\u001b[2;3s\u001b[?6h");
        if (col == 2)
            terminal.Write("\u001b[C");
        terminal.Write("\u1161");
        Assert.Equal(col, terminal.Buffer.X);
        Assert.Equal(text, terminal.Buffer.Lines[0]![0].Content);
    }

    [Fact]
    public void Switching_to_Unicode_checks_jamo_eligibility()
    {
        var terminal = Legacy();
        terminal.Write("a" + Unicode);
        terminal.Write("\u1161");
        Assert.Equal("a", terminal.Buffer.Lines[0]![0].Content);
        Assert.Equal("\u1161", terminal.Buffer.Lines[0]![1].Content);

        var hangul = Legacy();
        hangul.Write("\u1100" + Unicode + "\u1161");
        Assert.Equal("\u1100\u1161", hangul.Buffer.Lines[0]![0].Content);
    }

    [Fact]
    public void A_supplementary_spacing_mark_after_a_switch_keeps_the_original_width()
    {
        var terminal = Legacy();
        terminal.Write("a" + Unicode);
        terminal.Write("\ud834");
        terminal.Write("\udd65");
        Assert.Equal("a\U0001D165", terminal.Buffer.Lines[0]![0].Content);
        Assert.Equal(1, terminal.Buffer.Lines[0]![0].Width);
        Assert.Equal(1, terminal.Buffer.X);
    }

    [Fact]
    public void An_accent_after_a_switch_restores_REP_for_the_combined_cell()
    {
        var terminal = Legacy();
        terminal.Write("e" + Unicode);
        terminal.Write("\u0301");
        terminal.Write("\u001b[b");
        Assert.Equal("e\u0301", terminal.Buffer.Lines[0]![0].Content);
        Assert.Equal("e\u0301", terminal.Buffer.Lines[0]![1].Content);
        Assert.Equal(2, terminal.Buffer.X);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void REP_replays_a_conjunct_using_the_active_width_method(bool restoreLegacy)
    {
        const string conjunct = "\u0915\u094d\u0937";
        var terminal = Legacy();
        terminal.Write(Unicode + conjunct);
        if (restoreLegacy)
            terminal.Write(Restore);
        terminal.Write("\u0301");
        terminal.Write("\u001b[b");

        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal(conjunct + "\u0301", line[0].Content);
        Assert.Equal(2, line[0].Width);
        Assert.Equal(0, line[1].Width);
        Assert.Equal(4, terminal.Buffer.X);
        if (restoreLegacy)
        {
            Assert.Equal("\u0915\u094d", line[2].Content);
            Assert.Equal(1, line[2].Width);
            Assert.Equal("\u0937\u0301", line[3].Content);
            Assert.Equal(1, line[3].Width);
        }
        else
        {
            Assert.Equal(conjunct + "\u0301", line[2].Content);
            Assert.Equal(2, line[2].Width);
            Assert.Equal(0, line[3].Width);
        }
    }

    [Fact]
    public void A_mark_does_not_turn_an_OSC_66_block_into_a_repeatable_character()
    {
        var terminal = Legacy();
        terminal.Write("\u001b]66;w=2;AB\u001b\\");
        terminal.Write("\u0301");
        terminal.Write("\u001b[b");
        var line = terminal.Buffer.Lines[0]!;
        Assert.Equal("AB\u0301", line[0].Content);
        Assert.Equal(2, line[0].Width);
        Assert.Equal(0, line[1].Width);
        Assert.True(line.TryGetSizedRunAt(0, out _));
        Assert.Equal(2, terminal.Buffer.X);
    }

    [Theory]
    [InlineData(4)] // pending wrap before the joiner
    [InlineData(5)] // one column left for a two-column character
    public void Wrap_then_repeat_and_backspace_keep_wide_cells_intact(int cols)
    {
        var terminal = Legacy(cols);
        terminal.Write("ab" + Joined);
        var first = terminal.Buffer.Lines[0]!;
        Assert.Equal("👩\u200d", first[2].Content);
        Assert.Equal(0, first[3].Width);
        Assert.Equal(1, terminal.Buffer.Y);
        Assert.Equal(2, terminal.Buffer.X);

        terminal.Write("\u001b[b");
        var second = terminal.Buffer.Lines[1]!;
        Assert.Equal("💻", second[0].Content);
        Assert.Equal("💻", second[2].Content);
        Assert.Equal(0, second[3].Width);
        terminal.Write("\bX");
        Assert.Equal(2, second[0].Width);
        Assert.Equal(0, second[1].Width);
        Assert.Equal(1, second[2].Width);
        Assert.Equal(1, second[3].Width);
        Assert.Equal("X", second[cols - 2].Content);
    }
}
