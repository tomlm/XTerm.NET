using XTerm.Options;

namespace XTerm.Tests;

/// <summary>
/// Visibility reports: the <c>CSI ? 998 n</c> query and DEC private mode 2033, as Ghostty defines
/// them. The host says whether the terminal can be seen through <see cref="Terminal.Visible"/>.
/// </summary>
public class VisibilityReportTests
{
    private static readonly string Visible = Esc.Csi("?999;1n");
    private static readonly string Hidden = Esc.Csi("?999;2n");

    private static readonly string Query = Esc.Csi("?998n");
    private static readonly string Enable = Esc.Csi("?2033h");
    private static readonly string Disable = Esc.Csi("?2033l");
    private static readonly string RequestMode = Esc.Csi("?2033$p");

    private static Terminal Fresh() => new(new TerminalOptions { Cols = 20, Rows = 5 });

    private static List<string> Recording(Terminal terminal)
    {
        var replies = new List<string>();
        terminal.DataReceived += (_, e) => replies.Add(e.Data);
        return replies;
    }

    // ---- the query -------------------------------------------------------------------------------

    /// <summary>
    /// A host that never says anything is reported as potentially visible, so an application does
    /// not stop drawing for a host that simply has not implemented this.
    /// </summary>
    [Fact]
    public void Is_visible_until_the_host_says_otherwise()
    {
        using var terminal = Fresh();
        var replies = Recording(terminal);

        terminal.Write(Query);

        Assert.True(terminal.Visible);
        Assert.Equal(new[] { Visible }, replies);
    }

    /// <summary>The query is answered in both states, with the mode set or not.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void The_query_answers_with_the_current_state_whatever_the_mode(bool visible, bool modeSet)
    {
        using var terminal = Fresh();
        if (modeSet)
            terminal.Write(Enable);
        terminal.Visible = visible;
        var replies = Recording(terminal);

        terminal.Write(Query);

        Assert.Equal(new[] { visible ? Visible : Hidden }, replies);
    }

    /// <summary>
    /// The answer goes out through the same path as every other report, so S8C1T applies to it.
    /// </summary>
    [Fact]
    public void Answers_in_eight_bit_form_under_S8C1T()
    {
        using var terminal = Fresh();
        terminal.EightBitControls = true;
        var replies = Recording(terminal);

        terminal.Write(Query);
        terminal.Write(Enable);
        terminal.Visible = false;

        Assert.Equal(new[] { "\u009b?999;1n", "\u009b?999;1n", "\u009b?999;2n" }, replies);
    }

    // ---- mode 2033 -------------------------------------------------------------------------------

    [Fact]
    public void The_mode_is_off_by_default_and_a_change_sends_nothing()
    {
        using var terminal = Fresh();
        var replies = Recording(terminal);

        terminal.Visible = false;
        terminal.Visible = true;

        Assert.False(terminal.VisibilityReports);
        Assert.Empty(replies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Enabling_sends_one_report_of_the_current_state(bool visible)
    {
        using var terminal = Fresh();
        terminal.Visible = visible;
        var replies = Recording(terminal);

        terminal.Write(Enable);

        Assert.True(terminal.VisibilityReports);
        Assert.Equal(new[] { visible ? Visible : Hidden }, replies);
    }

    [Fact]
    public void Enabling_again_while_set_reports_again()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        var replies = Recording(terminal);

        terminal.Write(Enable);

        Assert.Equal(new[] { Visible }, replies);
    }

    [Fact]
    public void Each_change_reports_once_while_the_mode_is_set()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        var replies = Recording(terminal);

        terminal.Visible = false;
        terminal.Visible = true;

        Assert.Equal(new[] { Hidden, Visible }, replies);
    }

    /// <summary>
    /// A host may well assign the value on every focus or layout pass; only a real change is news.
    /// </summary>
    [Fact]
    public void Assigning_the_same_value_again_sends_nothing()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        var replies = Recording(terminal);

        terminal.Visible = true;
        terminal.Visible = false;
        terminal.Visible = false;

        Assert.Equal(new[] { Hidden }, replies);
    }

    [Fact]
    public void Resetting_the_mode_stops_the_reports_but_not_the_answers()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        terminal.Write(Disable);
        var replies = Recording(terminal);

        terminal.Visible = false;
        Assert.Empty(replies);

        terminal.Write(Query);
        Assert.Equal(new[] { Hidden }, replies);
    }

    /// <summary>
    /// A change made while the mode is reset is not replayed when it is set: the report that
    /// enabling sends already carries the state.
    /// </summary>
    [Fact]
    public void A_change_while_reset_is_reported_by_enabling_not_replayed()
    {
        using var terminal = Fresh();
        terminal.Visible = false;
        terminal.Visible = true;
        terminal.Visible = false;
        var replies = Recording(terminal);

        terminal.Write(Enable);

        Assert.Equal(new[] { Hidden }, replies);
    }

    // ---- DECRQM ----------------------------------------------------------------------------------

    [Fact]
    public void Decrqm_reports_the_mode()
    {
        using var terminal = Fresh();
        var replies = Recording(terminal);

        terminal.Write(RequestMode);
        terminal.Write(Enable);
        terminal.Write(RequestMode);
        terminal.Write(Disable);
        terminal.Write(RequestMode);

        Assert.Equal(
            new[] { Esc.Csi("?2033;2$y"), Visible, Esc.Csi("?2033;1$y"), Esc.Csi("?2033;2$y") },
            replies);
    }

    // ---- resets, saves and screens ---------------------------------------------------------------

    /// <summary>
    /// RIS ends the application's request, as it does for 2048, but the terminal is exactly as
    /// visible as it was: that is the host's to say.
    /// </summary>
    [Fact]
    public void A_full_reset_clears_the_mode_and_keeps_the_visibility()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        terminal.Visible = false;
        terminal.Write("\u001bc");   // RIS
        var replies = Recording(terminal);

        Assert.False(terminal.VisibilityReports);
        Assert.False(terminal.Visible);

        terminal.Visible = true;
        Assert.Empty(replies);

        terminal.Visible = false;
        terminal.Write(RequestMode);
        terminal.Write(Query);
        Assert.Equal(new[] { Esc.Csi("?2033;2$y"), Hidden }, replies);
    }

    /// <summary>DECSTR leaves modes 1004 and 2048 alone, and so this one too.</summary>
    [Fact]
    public void A_soft_reset_leaves_the_mode_and_the_visibility()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        terminal.Visible = false;
        terminal.Write(Esc.Csi("!p"));   // DECSTR
        var replies = Recording(terminal);

        Assert.True(terminal.VisibilityReports);
        Assert.False(terminal.Visible);

        terminal.Visible = true;
        Assert.Equal(new[] { Visible }, replies);
    }

    /// <summary>
    /// XTRESTORE puts the mode back through DECSET, as it does for 2048, so restoring it set sends
    /// the report that setting it owes.
    /// </summary>
    [Fact]
    public void Xtrestore_puts_the_mode_back()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        terminal.Write(Esc.Csi("?2033s"));   // XTSAVE
        terminal.Write(Disable);
        terminal.Visible = false;
        var replies = Recording(terminal);

        terminal.Write(Esc.Csi("?2033r"));   // XTRESTORE

        Assert.True(terminal.VisibilityReports);
        Assert.Equal(new[] { Hidden }, replies);
    }

    [Fact]
    public void Xtrestore_of_a_reset_mode_turns_it_off_silently()
    {
        using var terminal = Fresh();
        terminal.Write(Esc.Csi("?2033s"));
        terminal.Write(Enable);
        var replies = Recording(terminal);

        terminal.Write(Esc.Csi("?2033r"));
        terminal.Visible = false;

        Assert.False(terminal.VisibilityReports);
        Assert.Empty(replies);
    }

    /// <summary>The mode and the state belong to the terminal, not to a screen.</summary>
    [Fact]
    public void The_alternate_screen_affects_neither()
    {
        using var terminal = Fresh();
        terminal.Write(Enable);
        terminal.Visible = false;
        var replies = Recording(terminal);

        terminal.Write(Esc.Csi("?1049h"));
        Assert.True(terminal.VisibilityReports);
        Assert.False(terminal.Visible);
        terminal.Visible = true;

        terminal.Write(Esc.Csi("?1049l"));
        Assert.True(terminal.VisibilityReports);
        Assert.True(terminal.Visible);
        terminal.Visible = false;

        Assert.Equal(new[] { Visible, Hidden }, replies);
    }
}
