using XTerm.Options;

namespace XTerm.Tests;

/// <summary>
/// Alternate scroll (DECSET 1007). On the alternate screen with mouse tracking off, the host turns
/// wheel notches into cursor keys; the terminal only keeps the switch. The host owns the default
/// and the application can override it, the same split as XTSHIFTESCAPE.
/// </summary>
public class AlternateScrollTests
{
    private const char Esc = (char)0x1b;

    private static Terminal Fresh() => new(new TerminalOptions { Cols = 80, Rows = 24 });

    private static List<string> Replies(Terminal terminal)
    {
        var replies = new List<string>();
        terminal.DataReceived += (_, e) => replies.Add(e.Data);
        return replies;
    }

    [Fact]
    public void It_is_on_by_default()
    {
        var terminal = Fresh();
        Assert.True(terminal.AlternateScrollDefault);
        Assert.True(terminal.AlternateScroll);
    }

    [Fact]
    public void The_host_default_takes_effect_immediately_without_an_override()
    {
        var terminal = Fresh();
        terminal.AlternateScrollDefault = false;
        Assert.False(terminal.AlternateScroll);
        terminal.AlternateScrollDefault = true;
        Assert.True(terminal.AlternateScroll);
    }

    [Theory]
    [InlineData('h', true)]
    [InlineData('l', false)]
    public void The_application_overrides_the_host_default_until_RIS(char final, bool on)
    {
        var terminal = Fresh();
        terminal.AlternateScrollDefault = !on;
        terminal.Write($"{Esc}[?1007{final}");
        Assert.Equal(on, terminal.AlternateScroll);
        Assert.Equal(!on, terminal.AlternateScrollDefault);

        // An explicit choice holds against later changes of the host default, in either direction.
        terminal.AlternateScrollDefault = on;
        terminal.AlternateScrollDefault = !on;
        Assert.Equal(on, terminal.AlternateScroll);

        terminal.Write($"{Esc}[!p");  // DECSTR leaves it alone, as it does in xterm
        Assert.Equal(on, terminal.AlternateScroll);

        terminal.Write($"{Esc}c");
        Assert.Equal(!on, terminal.AlternateScrollDefault);
        Assert.Equal(!on, terminal.AlternateScroll);
        terminal.AlternateScrollDefault = on;
        Assert.Equal(on, terminal.AlternateScroll);
    }

    [Fact]
    public void It_is_set_and_reset_inside_a_multi_mode_sequence()
    {
        var terminal = Fresh();
        terminal.Write($"{Esc}[?1049;1007l");
        Assert.False(terminal.AlternateScroll);
        terminal.Write($"{Esc}[?1007;1049h");
        Assert.True(terminal.AlternateScroll);
        Assert.True(terminal.IsAlternateBufferActive);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void DECRQM_reports_the_host_default_while_no_application_has_chosen(bool hostDefault, int ps)
    {
        var terminal = Fresh();
        terminal.AlternateScrollDefault = hostDefault;
        var replies = Replies(terminal);

        terminal.Write($"{Esc}[?1007$p");

        Assert.Equal(new[] { $"{Esc}[?1007;{ps}$y" }, replies);
    }

    [Fact]
    public void XTRESTORE_puts_back_the_state_XTSAVE_saved()
    {
        var terminal = Fresh();
        terminal.Write($"{Esc}[?1007s");    // saved while on
        terminal.Write($"{Esc}[?1007l");
        Assert.False(terminal.AlternateScroll);

        terminal.Write($"{Esc}[?1007r");
        Assert.True(terminal.AlternateScroll);
    }

    /// <summary>
    /// RIS ends the application's choice, and that includes a copy of it XTSAVE put aside: restoring
    /// it afterwards would hand the next program the last one's override.
    /// </summary>
    [Fact]
    public void XTRESTORE_after_RIS_does_not_bring_back_the_old_override()
    {
        var terminal = Fresh();
        terminal.Write($"{Esc}[?1007l");
        terminal.Write($"{Esc}[?1007s");
        terminal.Write($"{Esc}c");
        Assert.True(terminal.AlternateScroll);

        terminal.Write($"{Esc}[?1007r");
        Assert.True(terminal.AlternateScroll);

        terminal.AlternateScrollDefault = false;
        Assert.False(terminal.AlternateScroll);   // still following the host, not pinned
    }

    [Fact]
    public void XTRESTORE_after_DECSTR_still_restores_the_saved_state()
    {
        var terminal = Fresh();
        terminal.Write($"{Esc}[?1007l");
        terminal.Write($"{Esc}[?1007s");
        terminal.Write($"{Esc}[?1007h");
        terminal.Write($"{Esc}[!p");

        terminal.Write($"{Esc}[?1007r");
        Assert.False(terminal.AlternateScroll);
    }
}
