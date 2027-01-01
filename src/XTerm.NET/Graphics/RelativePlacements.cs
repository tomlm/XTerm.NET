namespace XTerm.Graphics;

/// <summary>How a relative placement names its parent.</summary>
internal enum ParentKind
{
    /// <summary>By the client's image id and placement id, which together name one placement.</summary>
    Keyed,

    /// <summary>
    /// By the terminal's serial, for a parent the client gave no placement id. Nothing else can
    /// name it again, so the serial is what keeps the link pointing at that one appearance.
    /// </summary>
    Serial,

    /// <summary>
    /// A virtual placement, shown by Unicode placeholder cells. Its position is the top-left of all
    /// the cells that show it.
    /// </summary>
    Virtual
}

/// <summary>The parent a relative placement is positioned from.</summary>
/// <param name="PlacementId">For <see cref="ParentKind.Virtual"/>, zero means any placement of the image.</param>
internal readonly record struct ParentRef(ParentKind Kind, uint ImageId, int PlacementId, int Serial);

/// <summary>
/// One Kitty relative placement: a child drawn at a fixed offset, in cells, from its parent's
/// top-left cell.
/// </summary>
/// <remarks>
/// The child is drawn as ordinary runs on the lines it covers, exactly like any other placement, so
/// scrolling and the scrollback carry it with its parent and a renderer needs to know nothing about
/// it. This records what the lines cannot: which placement it hangs from, how far away, and the
/// geometry to draw it again with when the parent moves.
/// </remarks>
internal sealed class RelativeLink
{
    public RelativeLink(Buffer.TerminalBuffer buffer, ImagePlacement geometry, uint imageId, int placementId,
                        int serial, ParentRef parent, int offsetCols, int offsetRows)
    {
        Buffer = buffer;
        Geometry = geometry;
        ImageId = imageId;
        PlacementId = placementId;
        Serial = serial;
        Parent = parent;
        OffsetCols = offsetCols;
        OffsetRows = offsetRows;
    }

    /// <summary>The buffer the child and its parent are on. A parent is never looked for on the other.</summary>
    public Buffer.TerminalBuffer Buffer { get; }

    /// <summary>What to draw: the crop, size and scaling the client asked for.</summary>
    public ImagePlacement Geometry { get; }

    /// <summary>The client's id for the child's image.</summary>
    public uint ImageId { get; }

    /// <summary>The client's placement id for the child, or zero.</summary>
    public int PlacementId { get; }

    /// <summary>The serial every run of the child carries.</summary>
    public int Serial { get; }

    public ParentRef Parent { get; }

    /// <summary>H: columns from the parent's top-left.</summary>
    public int OffsetCols { get; }

    /// <summary>V: rows from the parent's top-left.</summary>
    public int OffsetRows { get; }

    /// <summary>How a child of THIS placement names it.</summary>
    public ParentRef AsParent => PlacementId != 0
        ? new ParentRef(ParentKind.Keyed, ImageId, PlacementId, 0)
        : new ParentRef(ParentKind.Serial, ImageId, 0, Serial);

    /// <summary>Whether this is the placement <paramref name="parent"/> names.</summary>
    public bool IsNamedBy(ParentRef parent) => parent.Kind switch
    {
        ParentKind.Keyed => PlacementId != 0 && ImageId == parent.ImageId && PlacementId == parent.PlacementId,
        ParentKind.Serial => Serial == parent.Serial,
        _ => false
    };

    // ---- where it was last drawn ----------------------------------------------------------------

    /// <summary>Whether the child has been positioned at all yet.</summary>
    public bool HasOrigin { get; set; }

    /// <summary>The child's own top-left, as a line index in <see cref="Buffer"/> and a column.</summary>
    /// <remarks>Either may lie outside the buffer: the part that does is clipped, not moved.</remarks>
    public long OriginRow { get; set; }

    public long OriginCol { get; set; }

    /// <summary>
    /// Whether the last draw left a run on any line. A child clipped entirely out of the buffer still
    /// exists, and must not be mistaken for one whose lines have gone.
    /// </summary>
    public bool Drawn { get; set; }

    /// <summary>The first and last line indices holding a run of the child, when <see cref="Drawn"/>.</summary>
    public int DrawnFirst { get; set; }

    public int DrawnLast { get; set; }

    /// <summary>The line objects at <see cref="DrawnFirst"/> and <see cref="DrawnLast"/>.</summary>
    /// <remarks>
    /// Tell a child whose runs were erased -- one of these lines is still in the buffer, wherever it
    /// has moved since -- from one whose lines all left it, pushed off the bottom or out of a scroll
    /// region, which stays at its offset and is drawn again.
    /// </remarks>
    public Buffer.BufferLine? DrawnLine { get; set; }

    public Buffer.BufferLine? DrawnLastLine { get; set; }

    /// <summary>
    /// Whether rows of the child lie below the last line of the buffer. They appear once output adds
    /// the lines they belong on.
    /// </summary>
    public bool ClippedBelow { get; set; }
}

/// <summary>
/// The relative placements a terminal is tracking, and the rules for adding one.
/// </summary>
/// <remarks>
/// <para>Empty for every terminal whose programs never send <c>P=</c>, and everything that looks at
/// it first asks whether it is; that is the whole cost of the feature to everyone else.</para>
/// <para>Bounded twice over. A link goes as soon as a sync finds its child or its parent gone, and
/// there is a hard ceiling besides, because a child drawn entirely outside the buffer leaves nothing
/// on any line for that to find.</para>
/// </remarks>
internal sealed class RelativePlacements
{
    /// <summary>
    /// The longest chain of parents allowed, in links. The protocol requires at least eight.
    /// </summary>
    public const int MaxDepth = 8;

    /// <summary>The most relative placements tracked at once.</summary>
    /// <remarks>
    /// Every graphics command syncs the whole table, so placing N of them costs on the order of N
    /// squared. A thousand is far beyond what a client hanging labels and badges off a few pictures
    /// uses, and keeps the worst a hostile one can do to well under a second.
    /// </remarks>
    public const int MaxLinks = 1024;

    /// <summary>The most virtual placements remembered as possible parents.</summary>
    public const int MaxVirtualPlacements = 1024;

    private readonly List<RelativeLink> _links = new();

    /// <summary>Virtual placements a client created with <c>U=1</c>, by image id and placement id.</summary>
    /// <remarks>
    /// A virtual placement exists from the moment it is created, before any placeholder cell shows
    /// it, so it can be named as a parent in that time. Nothing is drawn for one, so this set is the
    /// only record that it exists.
    /// </remarks>
    private readonly HashSet<(uint ImageId, int PlacementId)> _virtual = new();

    public int Count => _links.Count;

    public IReadOnlyList<RelativeLink> Links => _links;

    public void Add(RelativeLink link) => _links.Add(link);

    public void Remove(RelativeLink link) => _links.Remove(link);

    /// <summary>Removes every link matching a test, and returns the ones removed.</summary>
    public List<RelativeLink> RemoveWhere(Func<RelativeLink, bool> test)
    {
        var removed = new List<RelativeLink>();
        for (int i = _links.Count - 1; i >= 0; i--)
        {
            if (!test(_links[i]))
                continue;

            removed.Add(_links[i]);
            _links.RemoveAt(i);
        }

        return removed;
    }

    /// <summary>Forgets every link and every virtual placement, for RIS.</summary>
    public void Clear()
    {
        _links.Clear();
        _virtual.Clear();
    }

    /// <summary>The link whose child <paramref name="parent"/> names, if that child is itself relative.</summary>
    public RelativeLink? FindChild(Buffer.TerminalBuffer buffer, ParentRef parent)
    {
        if (parent.Kind == ParentKind.Virtual)
            return null;

        foreach (var link in _links)
        {
            if (ReferenceEquals(link.Buffer, buffer) && link.IsNamedBy(parent))
                return link;
        }

        return null;
    }

    // ---- virtual placements ---------------------------------------------------------------------

    public void DeclareVirtual(uint imageId, int placementId)
    {
        if (_virtual.Count < MaxVirtualPlacements)
            _virtual.Add((imageId, placementId));
    }

    /// <summary>Whether a virtual placement was created; a placement id of zero matches any of the image's.</summary>
    public bool IsDeclaredVirtual(uint imageId, int placementId)
    {
        if (placementId != 0)
            return _virtual.Contains((imageId, placementId));

        foreach (var declared in _virtual)
        {
            if (declared.ImageId == imageId)
                return true;
        }

        return false;
    }

    /// <summary>Forgets virtual placements of an image, all of them or one.</summary>
    public void ForgetVirtual(uint imageId, int placementId)
    {
        if (_virtual.Count == 0)
            return;

        if (placementId != 0)
            _virtual.Remove((imageId, placementId));
        else
            _virtual.RemoveWhere(v => v.ImageId == imageId);
    }

    public void ForgetAllVirtual() => _virtual.Clear();

    // ---- the rules for a new link ---------------------------------------------------------------

    /// <summary>
    /// Whether a placement of <paramref name="imageId"/>, <paramref name="placementId"/> may hang from
    /// <paramref name="parent"/>: neither a loop nor a chain longer than <see cref="MaxDepth"/>.
    /// </summary>
    /// <remarks>
    /// <para>Only a child with a placement id can close a loop. One without is a new placement that
    /// nothing can have named yet; one with may be replacing a placement that other placements
    /// already hang from, and they go on hanging from it.</para>
    /// <para>For the same reason the depth counts downwards as well as up: the replaced placement's
    /// existing descendants move down with it, and a chain is too deep however it came to be.</para>
    /// <para>Both walks are bounded by <see cref="MaxDepth"/>, so a table corrupted into a loop still
    /// cannot hang the terminal.</para>
    /// </remarks>
    public KittyError CheckChain(Buffer.TerminalBuffer buffer, uint imageId, int placementId, ParentRef parent)
    {
        var self = placementId != 0
            ? new ParentRef(ParentKind.Keyed, imageId, placementId, 0)
            : default;

        // Links above the new one, counting the new one.
        var depth = 1;
        var current = parent;
        while (true)
        {
            if (placementId != 0 && current.Kind == ParentKind.Keyed
                && current.ImageId == imageId && current.PlacementId == placementId)
                return KittyError.Cycle;

            var above = FindChild(buffer, current);
            if (above is null)
                break;

            if (depth >= MaxDepth)
                return KittyError.TooDeep;

            depth++;
            current = above.Parent;
        }

        if (placementId == 0)
            return KittyError.None;

        return depth + HeightBelow(buffer, self) > MaxDepth ? KittyError.TooDeep : KittyError.None;
    }

    /// <summary>How many levels of relative placements hang below the one <paramref name="node"/> names.</summary>
    private int HeightBelow(Buffer.TerminalBuffer buffer, ParentRef node)
    {
        var frontier = new List<ParentRef> { node };
        for (int level = 0; level <= MaxDepth; level++)
        {
            var next = new List<ParentRef>();
            foreach (var link in _links)
            {
                if (!ReferenceEquals(link.Buffer, buffer))
                    continue;

                foreach (var above in frontier)
                {
                    if (link.Parent == above)
                    {
                        next.Add(link.AsParent);
                        break;
                    }
                }
            }

            if (next.Count == 0)
                return level;

            frontier = next;
        }

        return MaxDepth + 1;
    }
}
