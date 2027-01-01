using XTerm.Graphics;
using XTerm.Options;

namespace XTerm.Tests.Graphics;

/// <summary>
/// Kitty relative placements: <c>P</c> and <c>Q</c> name a parent placement, <c>H</c> and <c>V</c>
/// offset the child from the parent's top-left cell.
///
/// <para>Every assertion about what is shown is made on the LINES, since the lines are what a
/// renderer draws. The link table is only ever counted, to show it does not grow.</para>
///
/// <para>Metrics: a cell is 2x3 pixels and the pictures are 4x6, so each covers two columns by two
/// rows.</para>
/// </summary>
public class KittyRelativePlacementTests
{
    private static readonly string Esc = ((char)0x1B).ToString();
    private static readonly string St = Esc + "\\";
    private const string Placeholder = "\U0010EEEE";

    private static Terminal Fresh(int scrollback = 100, int cols = 30, int rows = 12)
        => new(new TerminalOptions
        {
            Cols = cols,
            Rows = rows,
            Scrollback = scrollback,
            CellWidthPixels = 2,
            CellHeightPixels = 3
        });

    private static string Apc(string control, string payload = "")
        => payload.Length == 0 ? $"{Esc}_G{control}{St}" : $"{Esc}_G{control};{payload}{St}";

    private static string Pixels() => Convert.ToBase64String(new byte[4 * 6 * 4]);

    private static string At(int col, int row) => $"{Esc}[{row + 1};{col + 1}H";

    private static void Transmit(Terminal terminal, uint id)
        => terminal.Write(Apc($"a=t,i={id},f=32,s=4,v=6,q=2", Pixels()));

    /// <summary>Puts image 1 as placement p at a cell, leaving the cursor there.</summary>
    private static void PutRoot(Terminal terminal, int col, int row, uint id = 1, int p = 1, string extra = "")
        => terminal.Write(At(col, row) + Apc($"a=p,i={id},p={p},C=1,q=2{extra}"));

    private static List<string> Replies(Terminal terminal)
    {
        var replies = new List<string>();
        terminal.DataReceived += (_, e) => replies.Add(e.Data);
        return replies;
    }

    /// <summary>Every run of a client image anywhere in the active buffer, with the line it is on.</summary>
    private static List<(int Line, LinePlacement Run)> RunsOf(Terminal terminal, uint clientId, int placementId = 0)
    {
        var found = new List<(int, LinePlacement)>();
        var lines = terminal.Buffer.Lines;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line is null)
                continue;
            foreach (var run in line.Placements)
            {
                if (run.Kind == PlacementKind.Kitty && run.ClientImageId == clientId
                    && (placementId == 0 || run.PlacementId == placementId))
                    found.Add((i, run));
            }
        }
        return found;
    }

    /// <summary>The top-left screen cell a client image's placement is drawn from, or null if none is drawn.</summary>
    private static (int Col, int Row)? Shown(Terminal terminal, uint clientId, int placementId = 0)
    {
        var runs = RunsOf(terminal, clientId, placementId);
        if (runs.Count == 0)
            return null;
        var top = runs.OrderBy(r => r.Line).First();
        return (top.Run.Column, top.Line - terminal.Buffer.YBase);
    }

    /// <summary>How many links the terminal is tracking, read off its input handler.</summary>
    private static int RelativeCount(Terminal terminal)
    {
        var field = typeof(Terminal).GetField("_inputHandler",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((InputHandler)field.GetValue(terminal)!).RelativePlacementCount;
    }

    /// <summary>How many times the terminal has brought its relative placements into line.</summary>
    private static int Syncs(Terminal terminal)
    {
        var field = typeof(Terminal).GetField("_inputHandler",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((InputHandler)field.GetValue(terminal)!).RelativeSyncCount;
    }

    // ---- the keys -------------------------------------------------------------------------------

    [Fact]
    public void P_Q_H_and_V_are_parsed_including_negative_offsets()
    {
        var command = KittyCommand.Parse("a=p,i=2,P=7,Q=3,H=-4,V=5");

        Assert.Equal(7u, command.ParentImageId);
        Assert.Equal(3, command.ParentPlacementId);
        Assert.Equal(-4, command.ParentOffsetCols);
        Assert.Equal(5, command.ParentOffsetRows);
        Assert.True(command.IsRelative);
        Assert.False(KittyCommand.Parse("a=p,i=2,H=3,V=3").IsRelative);
    }

    [Fact]
    public void A_child_is_drawn_at_the_parents_top_left_plus_its_offset()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);

        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=3,V=2,q=2"));

        Assert.Equal((8, 5), Shown(terminal, 2));
        Assert.True(ImageAssertions.IsImageAt(terminal, 9, 6));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
    }

    [Fact]
    public void Without_H_and_V_the_child_sits_on_the_parent()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 4, 1);

        terminal.Write(Apc("a=p,i=2,P=1,Q=1,q=2"));

        Assert.Equal((4, 1), Shown(terminal, 2));
    }

    /// <summary>Without Q, the oldest placement of the parent image.</summary>
    [Fact]
    public void Without_Q_the_oldest_placement_of_the_parent_image_is_the_parent()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 10, 6, p: 7);
        PutRoot(terminal, 2, 1, p: 3);

        terminal.Write(Apc("a=p,i=2,P=1,H=1,q=2"));

        Assert.Equal((11, 6), Shown(terminal, 2));
    }

    [Fact]
    public void The_cursor_does_not_move_whatever_C_says()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(At(12, 7));

        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=3,V=2,C=0,q=2"));

        Assert.Equal(12, terminal.Buffer.X);
        Assert.Equal(7, terminal.Buffer.Y);
    }

    [Fact]
    public void Transmit_and_put_can_be_relative()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 5, 3);
        var replies = Replies(terminal);

        terminal.Write(Apc("a=T,i=2,p=1,f=32,s=4,v=6,P=1,Q=1,H=-1,V=4", Pixels()));

        Assert.Equal((4, 7), Shown(terminal, 2));
        Assert.Equal(5, terminal.Buffer.X);
        Assert.Equal(3, terminal.Buffer.Y);
        Assert.Contains(replies, r => r.Contains("i=2") && r.Contains(";OK"));
    }

    // ---- negative offsets and clipping -----------------------------------------------------------

    [Fact]
    public void Negative_offsets_move_left_and_up()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);

        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=-2,V=-1,q=2"));

        Assert.Equal((3, 2), Shown(terminal, 2));
    }

    /// <summary>
    /// Off the left the columns are cropped, not moved: what is left of the picture stays where it
    /// would have been, showing its own pixels.
    /// </summary>
    [Fact]
    public void A_child_off_the_left_is_cropped_not_moved()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 3);

        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=-1,q=2"));

        var runs = RunsOf(terminal, 2);
        Assert.Equal(2, runs.Count);
        foreach (var (_, run) in runs)
        {
            Assert.Equal(0, run.Column);
            Assert.Equal(1, run.Cols);
            Assert.Equal(2, run.SrcX);       // the second column's pixels
            Assert.Equal(2, run.SrcWidth);
        }
    }

    [Fact]
    public void A_child_off_the_top_keeps_only_its_lower_rows()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 4, 0);

        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=-1,q=2"));

        var runs = RunsOf(terminal, 2);
        var (line, run) = Assert.Single(runs);
        Assert.Equal(terminal.Buffer.YBase, line);
        Assert.Equal(1, run.TileRow);
        Assert.Equal(3, run.SrcY);           // the second row's pixels
    }

    /// <summary>
    /// A child placed entirely outside the buffer still exists. It draws nothing, is answered OK,
    /// and appears when its parent moves to where it fits.
    /// </summary>
    [Fact]
    public void A_child_entirely_outside_the_buffer_exists_and_appears_when_the_parent_moves()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 0);
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=-5"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(1, RelativeCount(terminal));
        Assert.Contains(replies, r => r.Contains(";OK"));

        PutRoot(terminal, 8, 2);

        Assert.Equal((3, 2), Shown(terminal, 2));
    }

    [Theory]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(int.MinValue, int.MinValue)]
    [InlineData(int.MaxValue, int.MinValue)]
    [InlineData(int.MinValue, 0)]
    [InlineData(0, int.MaxValue)]
    public void Extreme_offsets_draw_nothing_and_do_not_overflow(int h, int v)
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 5);
        var replies = Replies(terminal);

        terminal.Write(Apc($"a=p,i=2,p=1,P=1,Q=1,H={h},V={v}"));
        // A grandchild coming back the other way sums two extremes.
        terminal.Write(Apc($"a=p,i=3,p=1,P=2,Q=1,H={-(long)h},V={-(long)v}"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Contains(replies, r => r.Contains("i=2") && r.Contains(";OK"));
    }

    // ---- following the parent --------------------------------------------------------------------

    /// <summary>A put naming the same pair replaces the parent, and the child follows it.</summary>
    [Fact]
    public void A_child_follows_its_parent_when_the_parent_is_put_again()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=3,V=2,q=2"));

        PutRoot(terminal, 1, 6);

        Assert.Equal((4, 8), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
    }

    /// <summary>Retransmitting the parent's pixels replaces the image and all its placements.</summary>
    [Fact]
    public void Retransmitting_the_parent_image_removes_the_children_and_frees_their_image()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=3,q=2"));
        var replies = Replies(terminal);

        Transmit(terminal, 1);

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));

        // "If the image that the relative placement is a placement of, has no more placements, the
        // image is deleted as well."
        terminal.Write(Apc("a=p,i=2"));
        Assert.Contains(replies, r => r.Contains("i=2") && r.Contains("ENOENT"));
    }

    [Fact]
    public void A_child_scrolls_with_its_parent()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 8);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=3,V=2,q=2"));

        terminal.Write(At(0, 11) + new string('\n', 4));

        Assert.Equal((5, 4), Shown(terminal, 1));
        Assert.Equal((8, 6), Shown(terminal, 2));
    }

    /// <summary>Rows of a child below the bottom of the screen appear as output scrolls them into it.</summary>
    [Fact]
    public void Rows_clipped_below_the_screen_appear_when_output_scrolls_up()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 9);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=2,q=2"));
        Assert.Single(RunsOf(terminal, 2));

        terminal.Write(At(0, 11) + "\n\n");

        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal((5, 9), Shown(terminal, 2));
    }

    [Fact]
    public void Grandchildren_follow_the_root()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 2, 1);
        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=4,q=2"));
        terminal.Write(Apc("a=p,i=3,p=1,P=2,Q=1,V=3,q=2"));
        Assert.Equal((6, 4), Shown(terminal, 3));

        PutRoot(terminal, 10, 5);

        Assert.Equal((14, 5), Shown(terminal, 2));
        Assert.Equal((14, 8), Shown(terminal, 3));
    }

    /// <summary>A grandchild hangs from where its parent IS, not from the part of it that is drawn.</summary>
    [Fact]
    public void A_grandchild_of_a_clipped_child_is_placed_from_the_childs_true_position()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 1, 1);
        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=-3,V=-3,q=2"));   // at (-2, -2): nothing drawn
        terminal.Write(Apc("a=p,i=3,p=1,P=2,Q=1,H=5,V=6,q=2"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal((3, 4), Shown(terminal, 3));
    }

    /// <summary>A child re-put with the same ids takes a new offset or a new parent.</summary>
    [Fact]
    public void A_child_put_again_moves_to_its_new_offset()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,p=4,P=1,Q=1,H=3,q=2"));

        terminal.Write(Apc("a=p,i=2,p=4,P=1,Q=1,V=4,q=2"));

        Assert.Equal((5, 7), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal(1, RelativeCount(terminal));
    }

    /// <summary>
    /// A relative placement put again WITHOUT a parent becomes an ordinary one at the cursor, and what
    /// hung from it follows it there.
    /// </summary>
    [Fact]
    public void A_middle_placement_made_absolute_keeps_its_children()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 0, 0);
        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=2,q=2"));
        terminal.Write(Apc("a=p,i=3,p=1,P=2,Q=1,V=2,q=2"));

        terminal.Write(At(10, 5) + Apc("a=p,i=2,p=1,C=1,q=2"));

        Assert.Equal((10, 7), Shown(terminal, 3));
        Assert.Equal(1, RelativeCount(terminal));

        terminal.Write(Apc("a=d,d=i,i=1,q=2"));
        Assert.Equal((10, 7), Shown(terminal, 3));
    }

    // ---- deletion -------------------------------------------------------------------------------

    /// <summary>
    /// The parent at (4,2), z=5, with a child eight columns right and five rows down, and a
    /// grandchild beyond that, so no positional delete aimed at the parent touches either directly.
    /// </summary>
    private static Terminal WithFamily()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 4, 2, extra: ",z=5");
        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=8,V=5,q=2"));
        terminal.Write(Apc("a=p,i=3,p=1,P=2,Q=1,H=6,V=-6,q=2"));
        Assert.Equal((12, 7), Shown(terminal, 2));
        Assert.Equal((18, 1), Shown(terminal, 3));
        return terminal;
    }

    [Theory]
    [InlineData("a=d,d=i,i=1")]
    [InlineData("a=d,d=I,i=1")]
    [InlineData("a=d,d=i,i=1,p=1")]
    [InlineData("a=d,d=I,i=1,p=1")]
    [InlineData("a=d")]
    [InlineData("a=d,d=a")]
    [InlineData("a=d,d=A")]
    [InlineData("a=d,d=p,x=5,y=3")]
    [InlineData("a=d,d=P,x=6,y=4")]
    [InlineData("a=d,d=q,x=5,y=3,z=5")]
    [InlineData("a=d,d=x,x=5")]
    [InlineData("a=d,d=X,x=6")]
    [InlineData("a=d,d=y,y=3")]
    [InlineData("a=d,d=Y,y=4")]
    [InlineData("a=d,d=z,z=5")]
    [InlineData("a=d,d=Z,z=5")]
    public void Deleting_the_parent_removes_its_children_and_theirs_from_the_lines_in_the_same_command(string delete)
    {
        var terminal = WithFamily();

        terminal.Write(Apc(delete + ",q=2"));

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Empty(RunsOf(terminal, 3));
        Assert.Equal(0, RelativeCount(terminal));
    }

    [Fact]
    public void Deleting_the_parent_at_the_cursor_removes_its_children()
    {
        var terminal = WithFamily();

        terminal.Write(At(5, 3) + Apc("a=d,d=c,q=2"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Empty(RunsOf(terminal, 3));
    }

    [Fact]
    public void Deleting_the_parent_by_number_removes_its_children()
    {
        var terminal = Fresh();
        var replies = Replies(terminal);
        terminal.Write(Apc("a=t,I=9,f=32,s=4,v=6", Pixels()));
        var reply = Assert.Single(replies);
        var id = reply.Split("i=")[1].Split(',')[0];
        Transmit(terminal, 2);
        terminal.Write(At(3, 3) + Apc($"a=p,i={id},p=1,C=1,q=2"));
        terminal.Write(Apc($"a=p,i=2,P={id},Q=1,H=5,q=2"));
        Assert.Equal((8, 3), Shown(terminal, 2));

        terminal.Write(Apc("a=d,d=n,I=9,q=2"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>Deleting the middle of a chain takes what hangs below it and leaves what is above.</summary>
    [Fact]
    public void Deleting_a_middle_placement_removes_the_grandchild_and_keeps_the_root()
    {
        var terminal = WithFamily();

        terminal.Write(Apc("a=d,d=i,i=2,q=2"));

        Assert.Equal((4, 2), Shown(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Empty(RunsOf(terminal, 3));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>Deleting a child by position takes only it, and what hangs from it.</summary>
    [Fact]
    public void Deleting_a_child_where_it_is_drawn_takes_its_own_children()
    {
        var terminal = WithFamily();

        terminal.Write(Apc("a=d,d=p,x=13,y=8,q=2"));

        Assert.Equal((4, 2), Shown(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Empty(RunsOf(terminal, 3));
    }

    /// <summary>A child drawn nowhere is still deleted by name, and its children with it.</summary>
    [Fact]
    public void A_child_drawn_nowhere_is_deleted_by_id_with_its_children()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 1, 1);
        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=1,H=-9,q=2"));
        terminal.Write(Apc("a=p,i=3,p=1,P=2,Q=1,H=12,q=2"));
        Assert.Equal((4, 1), Shown(terminal, 3));

        terminal.Write(Apc("a=d,d=i,i=2,q=2"));

        Assert.Empty(RunsOf(terminal, 3));
        Assert.Equal(0, RelativeCount(terminal));
    }

    // ---- refusals -------------------------------------------------------------------------------

    [Fact]
    public void A_missing_parent_image_is_ENOPARENT_and_places_nothing()
    {
        var terminal = Fresh();
        Transmit(terminal, 2);
        terminal.Write(At(3, 4));
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,P=99,Q=1"));

        Assert.Contains(replies, r => r.Contains("i=2") && r.Contains("ENOPARENT"));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal(3, terminal.Buffer.X);
        Assert.Equal(4, terminal.Buffer.Y);
    }

    [Fact]
    public void A_missing_parent_placement_is_ENOPARENT()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        var replies = Replies(terminal);

        // The image exists but has no placement at all...
        terminal.Write(Apc("a=p,i=2,P=1"));
        // ...and then has one, but not the one named.
        PutRoot(terminal, 0, 0);
        terminal.Write(Apc("a=p,i=2,P=1,Q=42"));

        Assert.Equal(2, replies.Count(r => r.Contains("ENOPARENT")));
        Assert.Empty(RunsOf(terminal, 2));
    }

    [Fact]
    public void A_placement_that_is_its_own_parent_is_ECYCLE()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 3, 3);
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=1,p=1,P=1,Q=1,H=2"));

        Assert.Contains(replies, r => r.Contains("ECYCLE"));
        Assert.Equal((3, 3), Shown(terminal, 1));
    }

    [Fact]
    public void A_loop_through_the_chain_is_ECYCLE_and_changes_nothing()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 3, 3);
        terminal.Write(Apc("a=p,i=1,p=2,P=1,Q=1,H=4,q=2"));
        terminal.Write(Apc("a=p,i=1,p=3,P=1,Q=2,V=4,q=2"));
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=1,p=1,P=1,Q=3"));

        Assert.Contains(replies, r => r.Contains("ECYCLE"));
        Assert.Equal((3, 3), Shown(terminal, 1, 1));
        Assert.Equal((7, 7), Shown(terminal, 1, 3));
        Assert.Equal(2, RelativeCount(terminal));
    }

    /// <summary>The protocol requires chains of at least eight; this allows exactly eight links.</summary>
    [Fact]
    public void A_chain_of_eight_is_allowed_and_a_ninth_link_is_ETOODEEP()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 0, 0);
        var replies = Replies(terminal);

        for (var p = 2; p <= 9; p++)
            terminal.Write(Apc($"a=p,i=1,p={p},P=1,Q={p - 1},H=1,q=1"));

        Assert.Empty(replies);
        Assert.Equal((8, 0), Shown(terminal, 1, 9));

        terminal.Write(Apc("a=p,i=1,p=10,P=1,Q=9,H=1"));

        Assert.Contains(replies, r => r.Contains("ETOODEEP"));
        Assert.Empty(RunsOf(terminal, 1, 10));
        Assert.Equal(8, RelativeCount(terminal));
    }

    /// <summary>
    /// The same limit for a child without a placement id, which nothing can hang from and so has no
    /// depth of its own below it: only the walk up the chain can refuse it.
    /// </summary>
    [Fact]
    public void A_ninth_link_without_a_placement_id_is_ETOODEEP()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 0);
        for (var p = 2; p <= 9; p++)
            terminal.Write(Apc($"a=p,i=1,p={p},P=1,Q={p - 1},H=1,q=2"));
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,P=1,Q=9,H=1"));

        Assert.Contains(replies, r => r.Contains("ETOODEEP"));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(8, RelativeCount(terminal));
    }

    /// <summary>
    /// Moving a placement that already has children under a deep parent counts the children too: a
    /// chain is too deep however it came to be.
    /// </summary>
    [Fact]
    public void Re_parenting_a_subtree_counts_its_depth()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 0);
        for (var p = 2; p <= 8; p++)
            terminal.Write(Apc($"a=p,i=1,p={p},P=1,Q={p - 1},q=2"));   // depth 7 under i=1,p=1
        PutRoot(terminal, 0, 5, id: 2, p: 1);
        terminal.Write(Apc("a=p,i=2,p=2,P=2,Q=1,q=2"));
        terminal.Write(Apc("a=p,i=2,p=3,P=2,Q=2,q=2"));            // two below i=2,p=1
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,p=1,P=1,Q=8"));                  // 8 + 2 links

        Assert.Contains(replies, r => r.Contains("ETOODEEP"));
        Assert.Equal((0, 5), Shown(terminal, 2, 1));
    }

    [Fact]
    public void A_virtual_placement_cannot_be_relative()
    {
        var terminal = Fresh();
        var replies = Replies(terminal);

        // Refused before the image is looked up, so not ENOENT.
        terminal.Write(Apc("a=p,i=42,U=1,P=1"));

        Assert.Contains(replies, r => r.Contains("i=42") && r.Contains("EINVAL"));
    }

    [Fact]
    public void Quiet_one_silences_OK_but_not_errors_and_quiet_two_silences_both()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 0);
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,P=1,q=1"));
        Assert.Empty(replies);

        terminal.Write(Apc("a=p,i=2,P=77,q=1"));
        Assert.Contains(replies, r => r.Contains("ENOPARENT"));

        replies.Clear();
        terminal.Write(Apc("a=p,i=2,P=77,q=2"));
        terminal.Write(Apc("a=p,i=1,p=1,P=1,Q=1,q=2"));
        Assert.Empty(replies);
    }

    [Fact]
    public void Each_refusal_is_answered_with_its_own_code()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 0, 0);
        for (var p = 2; p <= 9; p++)
            terminal.Write(Apc($"a=p,i=1,p={p},P=1,Q={p - 1},q=2"));
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=1,p=20,P=5,Q=1"));
        terminal.Write(Apc("a=p,i=1,p=1,P=1,Q=2"));
        terminal.Write(Apc("a=p,i=1,p=21,P=1,Q=9"));
        terminal.Write(Apc("a=p,i=1,U=1,P=1,Q=1"));

        Assert.Equal(4, replies.Count);
        Assert.StartsWith($"{Esc}_Gi=1;ENOPARENT:", replies[0]);
        Assert.StartsWith($"{Esc}_Gi=1;ECYCLE:", replies[1]);
        Assert.StartsWith($"{Esc}_Gi=1;ETOODEEP:", replies[2]);
        Assert.StartsWith($"{Esc}_Gi=1;EINVAL:", replies[3]);
    }

    // ---- virtual parents ------------------------------------------------------------------------

    private static string Placeholders(uint id, int placementId, int count)
        => $"{Esc}[38;5;{id}m{Esc}[58;5;{placementId}m" + string.Concat(Enumerable.Repeat(Placeholder, count))
           + $"{Esc}[0m";

    /// <summary>A virtual parent is where its placeholder cells are, and the child follows them.</summary>
    [Fact]
    public void A_child_of_a_virtual_placement_follows_its_placeholder_cells()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write(Apc("a=p,U=1,i=1,p=7,c=2,r=1,q=2"));
        terminal.Write(At(4, 2) + Placeholders(1, 7, 2));

        terminal.Write(Apc("a=p,i=2,P=1,Q=7,H=1,V=1,q=2"));
        Assert.Equal((5, 3), Shown(terminal, 2));

        // The client redraws its text: the placeholder moves down and right.
        terminal.Write(At(4, 2) + "  " + At(9, 6) + Placeholders(1, 7, 2));

        Assert.Equal((10, 7), Shown(terminal, 2));
    }

    /// <summary>
    /// A virtual placement exists once created, before any cell shows it: a child can name it, and
    /// is drawn once the cells are.
    /// </summary>
    [Fact]
    public void A_virtual_parent_can_be_named_before_its_cells_are_written()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write(Apc("a=p,U=1,i=1,p=7,q=2"));
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,P=1,Q=7,V=2"));

        Assert.Contains(replies, r => r.Contains(";OK"));
        Assert.Empty(RunsOf(terminal, 2));

        terminal.Write(At(3, 1) + Placeholders(1, 7, 2));

        Assert.Equal((3, 3), Shown(terminal, 2));
    }

    [Fact]
    public void Deleting_the_virtual_placement_removes_its_children()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write(Apc("a=p,U=1,i=1,p=7,q=2"));
        terminal.Write(At(3, 1) + Placeholders(1, 7, 2));
        terminal.Write(Apc("a=p,i=2,P=1,Q=7,V=2,q=2"));
        terminal.Write(At(3, 1) + "  ");                           // cells gone, placement not
        Assert.Equal((3, 3), Shown(terminal, 2));

        terminal.Write(Apc("a=d,d=i,i=1,p=7,q=2"));

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    // ---- resize ---------------------------------------------------------------------------------

    [Fact]
    public void A_resize_keeps_the_child_at_its_offset()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=3,V=2,q=2"));

        terminal.Resize(20, 12);
        Assert.Equal((8, 5), Shown(terminal, 2));

        terminal.Resize(40, 16);
        var parent = Shown(terminal, 1)!.Value;
        Assert.Equal((parent.Col + 3, parent.Row + 2), Shown(terminal, 2));
    }

    /// <summary>
    /// A wrapped line between the two re-wraps into one when the screen widens, which pulls the
    /// child's line up against the parent's. The child is placed again from the parent.
    /// </summary>
    [Fact]
    public void A_resize_that_re_wraps_lines_between_them_places_the_child_again_from_the_parent()
    {
        var terminal = Fresh(cols: 20);
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 2, 0);
        terminal.Write(At(0, 3) + new string('x', 30));            // rows 3 and 4, one wrapped line
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=7,q=2"));
        Assert.Equal((2, 7), Shown(terminal, 2));

        terminal.Resize(40, 12);

        var parent = Shown(terminal, 1)!.Value;
        Assert.Equal((parent.Col, parent.Row + 7), Shown(terminal, 2));
    }

    /// <summary>A resize that drops the parent (it was on a wrapped line) drops the child with it.</summary>
    [Fact]
    public void A_resize_that_drops_the_parent_drops_the_child()
    {
        var terminal = Fresh(cols: 20);
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write(At(0, 2) + new string('x', 30));
        PutRoot(terminal, 2, 2);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=6,q=2"));
        Assert.NotNull(Shown(terminal, 2));

        terminal.Resize(40, 12);

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    // ---- the alternate screen -------------------------------------------------------------------

    [Fact]
    public void A_parent_is_looked_for_only_on_the_screen_in_use()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 3, 3);
        terminal.Write($"{Esc}[?1049h");
        var replies = Replies(terminal);

        terminal.Write(Apc("a=p,i=2,P=1,Q=1"));

        Assert.Contains(replies, r => r.Contains("ENOPARENT"));
    }

    [Fact]
    public void Relative_placements_on_the_alternate_screen_work_and_go_with_it()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write($"{Esc}[?1049h");
        PutRoot(terminal, 3, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,H=2,V=2,q=2"));
        Assert.Equal((5, 5), Shown(terminal, 2));

        PutRoot(terminal, 6, 1);
        Assert.Equal((8, 3), Shown(terminal, 2));

        terminal.Write($"{Esc}[?1049l");
        Assert.Empty(RunsOf(terminal, 2));

        // Entering it again starts blank; the next command finds the old links orphaned.
        terminal.Write($"{Esc}[?1049h");
        Assert.Empty(RunsOf(terminal, 2));
        terminal.Write(Apc("a=q,i=31,s=1,v=1,f=24,q=2", "AAAA"));
        Assert.Equal(0, RelativeCount(terminal));
    }

    // ---- the table stays bounded ----------------------------------------------------------------

    /// <summary>
    /// A parent scrolled out of history takes its child with it at the end of that write -- off the
    /// lines, not merely out of the table.
    /// </summary>
    [Fact]
    public void A_parent_leaving_the_scrollback_takes_its_child_at_the_end_of_that_write()
    {
        var terminal = Fresh(scrollback: 4);
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 3, 0);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=6,q=2"));

        // The parent (rows 0-1) leaves history; the child (rows 6-7) is still in it.
        terminal.Write(At(0, 11) + new string('\n', 7));

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>
    /// A child above its parent leaves the history first. It is gone -- "placements that are entirely
    /// in removed lines are deleted" -- and its link with it, while the parent stays.
    /// </summary>
    [Fact]
    public void A_child_leaving_the_scrollback_before_its_parent_is_forgotten()
    {
        var terminal = Fresh(scrollback: 4);
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 3, 8);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=-8,q=2"));          // rows 0-1
        Assert.Equal(1, RelativeCount(terminal));

        // Seven lines off the top: the child's two are gone, the parent's (now 1-2) are not.
        terminal.Write(At(0, 11) + new string('\n', 11));

        Assert.NotEmpty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    // ---- lines moved or erased in place ---------------------------------------------------------

    /// <summary>
    /// With the history full, scrolling moves the list's head and leaves its length alone; the rows
    /// of a child below the screen still appear.
    /// </summary>
    [Fact]
    public void Rows_clipped_below_the_screen_appear_when_the_scrollback_is_full()
    {
        var terminal = Fresh(scrollback: 4);
        terminal.Write(At(0, 11) + new string('\n', 20));
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 9);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=2,q=2"));
        Assert.Single(RunsOf(terminal, 2));

        terminal.Write(At(0, 11) + "\n\n");

        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal((5, 9), Shown(terminal, 2));
    }

    /// <summary>The alternate screen scrolls in place: neither the list's head nor its length moves.</summary>
    [Fact]
    public void Rows_clipped_below_the_alternate_screen_appear_when_it_scrolls()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write($"{Esc}[?1049h");
        PutRoot(terminal, 5, 9);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=2,q=2"));
        Assert.Single(RunsOf(terminal, 2));

        terminal.Write(At(0, 11) + "\n\n");

        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal((5, 9), Shown(terminal, 2));
    }

    [Fact]
    public void A_parent_scrolled_off_the_alternate_screen_takes_its_child_at_the_end_of_that_write()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        terminal.Write($"{Esc}[?1049h");
        PutRoot(terminal, 3, 0);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=4,q=2"));            // rows 4-5

        terminal.Write(At(0, 11) + "\n\n");

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>
    /// A scroll region moves the parent inside it and not the child below it. The child moves only
    /// when the parent does, so it follows.
    /// </summary>
    [Fact]
    public void A_child_outside_a_scroll_region_follows_its_parent_scrolled_inside_it()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=6,q=2"));            // rows 9-10
        terminal.Write($"{Esc}[3;8r");                              // rows 2-7

        terminal.Write(At(0, 7) + "\n");

        Assert.Equal((5, 2), Shown(terminal, 1));
        Assert.Equal((5, 8), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
    }

    [Fact]
    public void A_child_outside_a_scroll_region_follows_its_parent_scrolled_down_inside_it()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 3);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=6,q=2"));            // rows 9-10
        terminal.Write($"{Esc}[3;8r");

        terminal.Write(At(0, 2) + $"{Esc}M");                       // reverse index at the top margin

        Assert.Equal((5, 4), Shown(terminal, 1));
        Assert.Equal((5, 10), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
    }

    [Fact]
    public void A_parent_scrolled_out_of_a_scroll_region_takes_its_child_outside_it()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);                                     // rows 2-3
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=7,q=2"));            // rows 9-10
        terminal.Write($"{Esc}[3;8r");

        terminal.Write(At(0, 7) + "\n\n");

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>The other way round: the child is moved by the region and the parent is not, so it goes back.</summary>
    [Fact]
    public void A_child_inside_a_scroll_region_stays_at_its_offset_from_a_parent_outside_it()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 9);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=-6,q=2"));           // rows 3-4
        terminal.Write($"{Esc}[3;8r");

        terminal.Write(At(0, 7) + "\n");

        Assert.Equal((5, 9), Shown(terminal, 1));
        Assert.Equal((5, 3), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
    }

    [Theory]
    [InlineData("L")]
    [InlineData("M")]
    public void Lines_inserted_or_deleted_between_parent_and_child_leave_the_child_at_its_offset(string command)
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=6,q=2"));            // rows 8-9

        terminal.Write(At(0, 5) + $"{Esc}[2{command}");

        Assert.Equal((5, 2), Shown(terminal, 1));
        Assert.Equal((5, 8), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal(1, RelativeCount(terminal));
    }

    /// <summary>
    /// Lines inserted above a child push its lines off the bottom of the screen. The parent has not
    /// moved, so neither does the child: it is drawn again where it was.
    /// </summary>
    [Fact]
    public void A_child_pushed_off_the_bottom_while_its_parent_stays_is_drawn_again_where_it_was()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=8,q=2"));            // rows 10-11

        terminal.Write(At(0, 5) + $"{Esc}[2L");

        Assert.Equal((5, 10), Shown(terminal, 2));
        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal(1, RelativeCount(terminal));
    }

    /// <summary>
    /// Every erase here takes the pictures in its span with it, as it does for any placement. Once
    /// the parent's are all gone, the parent is, and so is the child on lines nothing erased.
    /// </summary>
    [Theory]
    [InlineData("el-2")]
    [InlineData("el-1")]
    [InlineData("el-0")]
    [InlineData("ech")]
    [InlineData("ed-1")]
    [InlineData("ed-2")]
    [InlineData("decsel")]
    [InlineData("decaln")]
    public void Erasing_the_parent_removes_the_child_on_lines_the_erase_did_not_touch(string erase)
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);                                     // rows 2-3, columns 5-6
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=20,q=2"));           // drawn nowhere: below the screen
        terminal.Write(Apc("a=p,i=2,p=9,P=1,Q=1,V=6,q=2"));        // rows 8-9
        Assert.Equal(2, RelativeCount(terminal));

        string BothLines(string each) => At(0, 2) + each + At(0, 3) + each;
        terminal.Write(erase switch
        {
            "el-2" => BothLines($"{Esc}[2K"),
            "el-1" => At(10, 2) + $"{Esc}[1K" + At(10, 3) + $"{Esc}[1K",
            "el-0" => BothLines($"{Esc}[0K"),
            "ech" => BothLines($"{Esc}[10X"),
            "ed-1" => At(29, 3) + $"{Esc}[1J",
            "ed-2" => $"{Esc}[2J",
            "decsel" => BothLines($"{Esc}[?2K"),
            _ => $"{Esc}#8"
        });

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
    }

    /// <summary>
    /// RIS ends every placement, virtual ones included; the stored images survive it, as they always
    /// have here.
    /// </summary>
    [Fact]
    public void A_reset_forgets_every_relative_and_virtual_placement_but_keeps_the_images()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        Transmit(terminal, 3);
        PutRoot(terminal, 5, 2);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=20,q=2"));           // drawn nowhere
        terminal.Write(Apc("a=p,U=1,i=3,p=7,q=2"));
        terminal.Write(Apc("a=p,i=2,p=5,P=3,Q=7,q=2"));            // child of the virtual placement
        Assert.Equal(2, RelativeCount(terminal));

        terminal.Write($"{Esc}c");
        var replies = Replies(terminal);

        Assert.Equal(0, RelativeCount(terminal));
        terminal.Write(Apc("a=p,i=2,P=3,Q=7"));
        Assert.Contains(replies, r => r.Contains("ENOPARENT"));

        terminal.Write(Apc("a=p,i=1,p=1,q=1"));
        Assert.NotEmpty(RunsOf(terminal, 1));
    }

    // ---- the same bytes, however they are split into writes ------------------------------------

    /// <summary>Images 1 and 2, then placement 1 of image 1 at a cell, then the child.</summary>
    private static string Family(int rootCol, int rootRow, string child, string before = "")
        => Apc("a=t,i=1,f=32,s=4,v=6,q=2", Pixels()) + Apc("a=t,i=2,f=32,s=4,v=6,q=2", Pixels())
           + before + At(rootCol, rootRow) + Apc("a=p,i=1,p=1,C=1,q=2") + Apc(child + ",q=2");

    private static readonly string Lf2 = "\n\n";
    private static readonly string FullHistory = At(0, 11) + new string('\n', 20);
    private static readonly string Alt = $"{Esc}[?1049h";

    /// <summary>Each scenario: scrollback, the setup (written in one go), and the input under test.</summary>
    private static readonly Dictionary<string, (int Scrollback, string Setup, string Input)> Scenarios = new()
    {
        ["scroll-with-parent"] = (100, Family(5, 8, "a=p,i=2,P=1,Q=1,H=3,V=2"), At(0, 11) + "\n\n\n\n"),
        ["clipped-rows-appear"] = (100, Family(5, 9, "a=p,i=2,P=1,Q=1,V=2"), At(0, 11) + Lf2),
        ["full-ring-clipped"] = (4, Family(5, 9, "a=p,i=2,P=1,Q=1,V=2", FullHistory), At(0, 11) + Lf2),
        ["alt-clipped"] = (100, Family(5, 9, "a=p,i=2,P=1,Q=1,V=2", Alt), At(0, 11) + Lf2),
        ["alt-parent-off-top"] = (100, Family(3, 0, "a=p,i=2,P=1,Q=1,V=4", Alt), At(0, 11) + Lf2),
        ["region-up"] = (100, Family(5, 3, "a=p,i=2,P=1,Q=1,V=6"), $"{Esc}[3;8r" + At(0, 7) + "\n"),
        ["region-down"] = (100, Family(5, 3, "a=p,i=2,P=1,Q=1,V=6"), $"{Esc}[3;8r" + At(0, 2) + $"{Esc}M"),
        ["region-drops-parent"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=7"), $"{Esc}[3;8r" + At(0, 7) + Lf2),
        ["child-in-region"] = (100, Family(5, 9, "a=p,i=2,P=1,Q=1,V=-6"), $"{Esc}[3;8r" + At(0, 7) + "\n"),
        ["il-between"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"), At(0, 5) + $"{Esc}[2L"),
        ["dl-between"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"), At(0, 5) + $"{Esc}[2M"),
        ["pushed-off-bottom"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=8"), At(0, 5) + $"{Esc}[2L"),
        ["erase-el2"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"),
                         At(0, 2) + $"{Esc}[2K" + At(0, 3) + $"{Esc}[2K"),
        ["erase-ed2"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"), $"{Esc}[2J"),
        ["decaln"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"), $"{Esc}#8"),
        ["parent-leaves-history"] = (4, Family(3, 0, "a=p,i=2,P=1,Q=1,V=6"), At(0, 11) + new string('\n', 7)),
        ["child-leaves-history"] = (4, Family(3, 8, "a=p,i=2,P=1,Q=1,V=-8"), At(0, 11) + new string('\n', 11)),

        // Scrolled, then deleted where it now is, in one write.
        ["full-ring-scroll-then-delete-p"] = (4, Family(5, 9, "a=p,i=2,p=3,P=1,Q=1,H=10,V=-4,z=5", FullHistory),
                                              At(0, 11) + Lf2 + Apc("a=d,d=p,x=16,y=4,q=2")),
        ["full-ring-scroll-then-delete-z"] = (4, Family(5, 9, "a=p,i=2,p=3,P=1,Q=1,H=10,V=-4,z=5", FullHistory),
                                              At(0, 11) + Lf2 + Apc("a=d,d=z,z=5,q=2")),
        ["alt-scroll-then-delete-p"] = (100, Family(5, 6, "a=p,i=2,p=3,P=1,Q=1,H=10,V=2", Alt),
                                        At(0, 11) + Lf2 + Apc("a=d,d=p,x=16,y=7,q=2")),

        // Erased, then scrolled in place, in one write.
        ["alt-erase-then-scroll"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,H=10,V=6", Alt),
                                     At(0, 8) + $"{Esc}[2K" + At(0, 9) + $"{Esc}[2K" + At(0, 11) + "\n"),

        // The parent erased, then put again under the same id, in one write.
        ["erase-then-reput"] = (100, Family(5, 2, "a=p,i=2,P=1,Q=1,V=6"),
                                At(0, 2) + $"{Esc}[2K" + At(0, 3) + $"{Esc}[2K" + At(5, 4)
                                + Apc("a=p,i=1,p=1,C=1,q=2"))
    };

    public static TheoryData<string> ScenarioNames => new(Scenarios.Keys);

    private static Terminal Play(string scenario, bool split)
    {
        var (scrollback, setup, input) = Scenarios[scenario];
        var terminal = Fresh(scrollback);
        terminal.Write(setup);
        if (split)
        {
            foreach (var rune in input.EnumerateRunes())
                terminal.Write(rune.ToString());
        }
        else
        {
            terminal.Write(input);
        }
        return terminal;
    }

    /// <summary>Every Kitty run on the lines, without the serials, which differ between terminals.</summary>
    private static string Picture(Terminal terminal)
    {
        var lines = new List<string>();
        foreach (var id in new uint[] { 1, 2 })
        {
            foreach (var (line, run) in RunsOf(terminal, id))
                lines.Add($"img {id} p {run.PlacementId} line {line} col {run.Column}+{run.Cols} " +
                          $"src {run.SrcX},{run.SrcY} {run.SrcWidth}x{run.SrcHeight} tile {run.TileRow}");
        }
        lines.Add($"links {RelativeCount(terminal)}");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// What is left on the lines does not depend on where the input was cut into writes: one write,
    /// or one per character.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScenarioNames))]
    public void The_result_does_not_depend_on_how_the_input_is_split_into_writes(string scenario)
    {
        Assert.Equal(Picture(Play(scenario, split: true)), Picture(Play(scenario, split: false)));
    }

    [Theory]
    [InlineData("full-ring-scroll-then-delete-p")]
    [InlineData("full-ring-scroll-then-delete-z")]
    public void A_child_scrolled_and_deleted_in_one_write_with_the_history_full_stays_deleted(string scenario)
    {
        var terminal = Play(scenario, split: false);

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal((5, 7), Shown(terminal, 1));
    }

    [Fact]
    public void A_child_scrolled_and_deleted_in_one_write_on_the_alternate_screen_stays_deleted()
    {
        var terminal = Play("alt-scroll-then-delete-p", split: false);

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal((5, 4), Shown(terminal, 1));
    }

    [Fact]
    public void A_child_erased_and_scrolled_in_one_write_on_the_alternate_screen_stays_erased()
    {
        var terminal = Play("alt-erase-then-scroll", split: false);

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal((5, 1), Shown(terminal, 1));
    }

    /// <summary>
    /// The erase took the parent, and its child with it; a new placement under the same id a moment
    /// later in the same write is a new parent with no children.
    /// </summary>
    [Fact]
    public void A_parent_erased_and_put_again_in_one_write_does_not_keep_its_child()
    {
        var terminal = Play("erase-then-reput", split: false);

        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal((5, 4), Shown(terminal, 1));
    }

    // ---- packed scrollback ----------------------------------------------------------------------

    private static int UnpackedHistoryRows(Terminal terminal)
        => Enumerable.Range(0, terminal.Buffer.YBase).Count(row => !terminal.Buffer.Lines[row]!.IsPacked);

    private static void AssertPacked(Terminal terminal, IEnumerable<int> lines)
    {
        foreach (var line in lines)
            Assert.True(terminal.Buffer.Lines[line]!.IsPacked, $"line {line} is not packed");
    }

    /// <summary>
    /// Packing compacts a history row's cells and leaves its pictures and the line object alone, so a
    /// parent and child there are found, followed and deleted as anywhere else -- and adding or
    /// removing their runs does not unpack the rows.
    /// </summary>
    [Fact]
    public void A_family_on_packed_scrollback_rows_resolves_moves_and_deletes_and_the_rows_stay_packed()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);
        terminal.Write(Apc("a=p,i=2,p=3,P=1,Q=1,H=4,V=3,q=2"));     // rows 5-6
        terminal.Write(At(0, 11) + new string('\n', 20));             // all of it into the history
        terminal.CompactScrollback();
        var parentLines = RunsOf(terminal, 1).Select(r => r.Line).ToList();
        var childLines = RunsOf(terminal, 2, 3).Select(r => r.Line).ToList();
        Assert.Equal(2, parentLines.Count);
        Assert.True(parentLines.Max() < terminal.Buffer.YBase);
        AssertPacked(terminal, parentLines.Concat(childLines));
        var replies = Replies(terminal);

        // Resolved: a new child of the packed parent, drawn on the packed rows.
        terminal.Write(Apc("a=p,i=2,p=4,P=1,Q=1,H=10,q=1"));
        Assert.Empty(replies);
        var second = RunsOf(terminal, 2, 4);
        Assert.Equal(parentLines, second.Select(r => r.Line).ToList());
        Assert.All(second, r => Assert.Equal(15, r.Run.Column));
        AssertPacked(terminal, parentLines.Concat(childLines));

        // Moved: the parent put again on the screen takes both children off the packed rows.
        PutRoot(terminal, 3, 1);
        Assert.Equal((7, 4), Shown(terminal, 2, 3));
        Assert.Equal((13, 1), Shown(terminal, 2, 4));
        Assert.DoesNotContain(RunsOf(terminal, 2), r => r.Line < terminal.Buffer.YBase);
        AssertPacked(terminal, parentLines.Concat(childLines));

        // Back into the history, packed again, and deleted from there.
        terminal.Write(At(0, 11) + new string('\n', 20));
        terminal.CompactScrollback();
        AssertPacked(terminal, RunsOf(terminal, 1).Concat(RunsOf(terminal, 2)).Select(r => r.Line));
        terminal.Write(Apc("a=d,d=i,i=1,q=2"));

        Assert.Empty(RunsOf(terminal, 1));
        Assert.Empty(RunsOf(terminal, 2));
        Assert.Equal(0, RelativeCount(terminal));
        Assert.Equal(0, UnpackedHistoryRows(terminal));
    }

    /// <summary>
    /// The work a write does for relative placements neither unpacks idle rows nor moves the idle
    /// trigger: a write after a pause still packs the history, once its placements have settled, and
    /// syncs inside the gap leave packed rows packed.
    /// </summary>
    [Fact]
    public void Relative_placement_work_neither_unpacks_idle_rows_nor_resets_the_idle_trigger()
    {
        var terminal = Fresh();
        long now = 1_000;
        terminal.IdleClock = () => now;
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 9);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=2,q=2"));                // row 12 clipped below

        // After a pause: the write brings the child's missing row (a sync) and scrolls the family
        // into the history, which is packed once all of that is in.
        now += 50;
        var syncs = Syncs(terminal);
        terminal.Write(At(0, 11) + new string('\n', 15));
        Assert.True(Syncs(terminal) > syncs);
        Assert.Equal(2, RunsOf(terminal, 2).Count);
        Assert.Equal(0, UnpackedHistoryRows(terminal));

        // Inside the gap: a new child on the packed rows, and a scroll. Packed rows stay packed.
        syncs = Syncs(terminal);
        terminal.Write(Apc("a=p,i=2,p=9,P=1,Q=1,H=8,q=2"));
        terminal.Write(new string('\n', 3));
        Assert.True(Syncs(terminal) > syncs);
        AssertPacked(terminal, RunsOf(terminal, 1).Concat(RunsOf(terminal, 2)).Select(r => r.Line));
        Assert.True(UnpackedHistoryRows(terminal) > 0, "a write inside the idle gap packed rows");

        // And the trigger still fires on the next write after a pause.
        now += 50;
        terminal.Write("x");
        Assert.Equal(0, UnpackedHistoryRows(terminal));
        Assert.Equal(2, RelativeCount(terminal));
    }

    // ---- what does not cost a sync --------------------------------------------------------------

    /// <summary>
    /// A child a million rows down is clipped below for good. Scrolling does not bring its rows any
    /// nearer to arriving, so it must not buy a pass over the scrollback per write -- whether the
    /// history is still growing or full and moving its head.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_child_far_below_the_buffer_costs_scrolling_writes_no_sync(bool fullHistory)
    {
        var terminal = Fresh(scrollback: 50);
        if (fullHistory)
            terminal.Write(At(0, 11) + new string('\n', 100));
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 11);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=1000000,q=2"));
        var before = Syncs(terminal);

        for (var i = 0; i < 10; i++)
            terminal.Write(At(0, 11) + "\n");

        Assert.Equal(before, Syncs(terminal));
        Assert.Equal(1, RelativeCount(terminal));
    }

    /// <summary>Only the chunk that ends a transmission can place anything; the others only carry data.</summary>
    [Fact]
    public void Chunks_of_a_transmission_before_the_last_cost_no_sync()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 5, 2);
        terminal.Write(Apc("a=p,i=2,P=1,Q=1,V=3,q=2"));
        var data = Pixels();
        var third = data.Length / 3 / 4 * 4;
        var before = Syncs(terminal);

        terminal.Write(Apc("a=t,i=3,f=32,s=4,v=6,q=2,m=1", data[..third]));
        terminal.Write(Apc("m=1", data[third..(2 * third)]));
        Assert.Equal(before, Syncs(terminal));

        terminal.Write(Apc("m=0", data[(2 * third)..]));
        Assert.Equal(before + 1, Syncs(terminal));
    }

    [Fact]
    public void Links_do_not_accumulate_under_hours_of_placing_and_scrolling()
    {
        var terminal = Fresh(scrollback: 20);
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        var peak = 0;

        for (var i = 1; i <= 2000; i++)
        {
            // Each parent is a new placement, with one child drawn and one clipped out of sight.
            terminal.Write(At(0, 11) + Apc($"a=p,i=1,p={i},C=1,q=2"));
            terminal.Write(Apc($"a=p,i=2,p={2 * i},P=1,Q={i},H=3,q=2"));
            terminal.Write(Apc($"a=p,i=2,p={2 * i + 1},P=1,Q={i},H=-50,q=2"));
            terminal.Write(new string('\n', 5));
            if (i % 97 == 0)
                terminal.Write($"{Esc}c");                          // a reset now and then
            peak = Math.Max(peak, RelativeCount(terminal));
        }

        // 32 lines of history and screen hold at most seven parents, two children each.
        Assert.InRange(peak, 1, 14);
    }

    [Fact]
    public void The_table_has_a_ceiling()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        Transmit(terminal, 2);
        PutRoot(terminal, 0, 0);
        var replies = Replies(terminal);

        for (var p = 1; p <= RelativePlacements.MaxLinks; p++)
            terminal.Write(Apc($"a=p,i=2,p={p},P=1,Q=1,H=-9,q=1"));
        Assert.Empty(replies);

        terminal.Write(Apc($"a=p,i=2,p={RelativePlacements.MaxLinks + 1},P=1,Q=1,H=-9"));

        Assert.Contains(replies, r => r.Contains("ENOSPC"));
        Assert.Equal(RelativePlacements.MaxLinks, RelativeCount(terminal));
    }

    /// <summary>A terminal that never names a parent never arms the write hook.</summary>
    [Fact]
    public void Ordinary_placements_leave_the_table_empty()
    {
        var terminal = Fresh();
        Transmit(terminal, 1);
        PutRoot(terminal, 0, 0);
        terminal.Write(Apc("a=p,i=1,p=2,q=2") + "text\n");

        Assert.Equal(0, RelativeCount(terminal));
    }
}
