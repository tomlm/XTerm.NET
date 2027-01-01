using System.Runtime.CompilerServices;
using XTerm.Buffer;
using XTerm.Graphics;

namespace XTerm;

/// <summary>
/// Kitty relative placements: <c>P</c>, <c>Q</c>, <c>H</c> and <c>V</c> on a put.
/// </summary>
/// <remarks>
/// <para>A child is drawn as ordinary runs on the lines it covers, so it scrolls, goes into the
/// scrollback and lives on the alternate screen exactly as its parent does, and a renderer needs
/// nothing new. What the lines cannot say -- which placement it hangs from, at what offset -- is in
/// <see cref="_relative"/>.</para>
/// <para>A child's runs are drawn and removed only by <see cref="SyncRelativePlacements"/>: one pass
/// over the buffer that removes the children of parents that have gone (and theirs, in the same
/// pass), forgets links whose child has gone, and draws again any child whose parent -- or whose own
/// lines -- moved. It runs at the end of every graphics command, so a delete takes the children in
/// that same command; after a resize; and after a write that may have disturbed a parent or a drawn
/// child (see <see cref="FollowRelativePlacementsAfterWrite"/>). The links themselves are also
/// forgotten directly by a delete or retransmission that names them, and all at once by RIS. None
/// of it runs while the table is empty.</para>
/// <para>The result does not depend on how the input is split into writes: every graphics command
/// first runs the check a write ends with, so it starts from what the text before it did. Two
/// sequences inside one write still can differ from the same bytes split up, because plain text is
/// not checked character by character. A child erased and then pushed out of the buffer (off the
/// bottom, or out of a scroll region) in one write looks like one that was only pushed, and is
/// drawn back at its offset; split, the erase is seen first and it stays erased. And placeholder
/// cells written and overwritten within one write are never seen by a virtual parent's child.</para>
/// <para>What a write costs while the table is not empty: a few field compares, and a look at the
/// first and last line of every parent and drawn child. A child of a VIRTUAL parent costs more: every
/// write that contains placeholder cells runs a full sync, a pass over the whole scrollback, because
/// the parent is wherever its cells are. Writes without placeholder cells do not.</para>
/// </remarks>
public partial class InputHandler
{
    /// <summary>
    /// The furthest right a relative placement may start. Past any screen a host could have, and far
    /// enough below <c>int.MaxValue</c> that a run's end column cannot overflow.
    /// </summary>
    private const int MaxRelativeColumn = 65535;

    private readonly RelativePlacements _relative = new();

    /// <summary>
    /// Whether a write must look at the relative placements afterwards. False whenever the table is
    /// empty, which makes that check the whole cost of the feature to a write.
    /// </summary>
    private bool _relativeWatch;

    /// <summary>
    /// Set when placeholder cells are written while relative placements exist, since a virtual
    /// parent is wherever its cells are. Only the placeholder path sets it, never ordinary text.
    /// </summary>
    private bool _relativePlaceholdersWritten;

    private readonly List<RelativeWatch> _relativeWatches = new(2);

    /// <summary>What a write has to compare against to know whether it disturbed a buffer's relative placements.</summary>
    private sealed class RelativeWatch
    {
        public required TerminalBuffer Buffer { get; init; }
        public int Head { get; set; }
        public int Length { get; set; }
        public int MaxLength { get; init; }

        /// <summary>
        /// The lowest line index whose loss would orphan or remove something: the last line of a
        /// root parent, or of a drawn child. Dropping more lines than this off the front needs a sync.
        /// </summary>
        public long Horizon { get; set; }

        /// <summary>
        /// The lowest line index a child clipped below the buffer has a row for, or
        /// <see cref="long.MaxValue"/>. Once the buffer reaches it, that row can be drawn.
        /// </summary>
        /// <remarks>
        /// An index rather than a flag: a child a million rows down would otherwise make every
        /// scrolling write a full sync, for rows that scrolling never brings.
        /// </remarks>
        public long WaitingFor { get; set; }

        /// <summary>
        /// The first and last line of every root parent and drawn child: index, line object, and the
        /// serial of the run it holds.
        /// </summary>
        /// <remarks>
        /// What catches what the list's head and length cannot show. The alternate screen, a scroll
        /// region, insert and delete line and reverse index all move lines in place, taking one out
        /// and putting one in; whatever moved a parent or a child moved one of these lines off its
        /// index. An erase leaves the line where it is and takes the run off it.
        /// </remarks>
        public List<(int Index, BufferLine Line, int Serial)> Sentinels { get; } = new();
    }

    /// <summary>How many relative placements are being tracked.</summary>
    internal int RelativePlacementCount => _relative.Count;

    private int _relativeSyncs;

    /// <summary>How many syncs have run, for tests that check what does and does not cause one.</summary>
    internal int RelativeSyncCount => _relativeSyncs;

    /// <summary>
    /// RIS: forgets every relative placement and every virtual one. The reset has already cleared
    /// every line, scrollback included, so no run is left to remove. Stored images survive, as they
    /// always have here.
    /// </summary>
    internal void ResetRelativePlacements()
    {
        _relative.Clear();
        _relativeWatches.Clear();
        _relativeWatch = false;
        _relativePlaceholdersWritten = false;
    }

    /// <summary>Called by the terminal after every write.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void AfterWrite()
    {
        if (_relativeWatch)
            FollowRelativePlacementsAfterWrite();
    }

    /// <summary>
    /// Called before a graphics command acts, so that it starts from positions that are true. The
    /// same check as after a write: whatever the write did before this command -- scrolled, erased
    /// -- is taken into account first, as it would have been had the command come in a write of its
    /// own. It costs a sync only when something was disturbed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BeforeKittyCommand()
    {
        if (_relativeWatch)
            FollowRelativePlacementsAfterWrite();
    }

    /// <summary>Called by the terminal after the buffers have been resized.</summary>
    /// <remarks>
    /// A resize drops the pictures on wrapped lines and can move lines relative to one another, so
    /// every child is placed again from its parent rather than trusted to have moved with it.
    /// </remarks>
    internal void AfterResize()
    {
        if (_relative.Count != 0)
            SyncRelativePlacements(redrawAll: true);
    }

    /// <summary>
    /// Puts a relative placement: finds the parent, refuses a loop or an over-long chain, and draws
    /// the child at its offset. The cursor never moves.
    /// </summary>
    private KittyError PlaceRelativeKittyImage(ImagePlacement placement, KittyCommand command, uint clientId)
    {
        // A parent that has scrolled out of history or been erased since the last look must not be
        // found now.
        SyncRelativePlacements(redrawAll: false);

        var buffer = _buffer;
        if (!TryResolveParent(buffer, command.ParentImageId, command.ParentPlacementId, out var parent))
            return KittyError.NoParent;

        var chain = _relative.CheckChain(buffer, clientId, command.PlacementId, parent);
        if (chain != KittyError.None)
            return chain;

        var placementId = command.PlacementId;
        var replacesLink = false;
        if (placementId != 0)
        {
            foreach (var link in _relative.Links)
            {
                if (link.ImageId == clientId && link.PlacementId == placementId)
                {
                    replacesLink = true;
                    break;
                }
            }
        }

        if (!replacesLink && _relative.Count >= RelativePlacements.MaxLinks)
            return KittyError.TooMany;

        // The same pair names one placement, so this replaces it -- and whatever hangs from it stays
        // hanging from it, and moves with it.
        if (placementId != 0)
        {
            _terminal.DropPlacements(p => p.Kind == PlacementKind.Kitty
                                          && p.ClientImageId == clientId
                                          && p.PlacementId == placementId);
            _relative.RemoveWhere(l => l.ImageId == clientId && l.PlacementId == placementId);
        }

        // Drawn by the sync that ends every graphics command, along with anything hanging from a
        // placement this one replaced.
        _relative.Add(new RelativeLink(buffer, placement, clientId, placementId, LinePlacement.NextSerial(),
                                       parent, command.ParentOffsetCols, command.ParentOffsetRows));

        _terminal.NoteImagePlaced(placement.Image);
        return KittyError.None;
    }

    /// <summary>Finds the placement P and Q name, on <paramref name="buffer"/>.</summary>
    /// <remarks>
    /// <para>Without Q, the OLDEST placement of the image: that is the one a client that placed the
    /// image once means, and the choice does not change as later placements come and go.</para>
    /// <para>A placement of the image drawn by this terminal wins over a virtual one. Only when
    /// there is none is the parent virtual -- a placement created with <c>U=1</c>, or shown by
    /// placeholder cells (this terminal shows those without the placement being created first).</para>
    /// </remarks>
    private bool TryResolveParent(TerminalBuffer buffer, uint imageId, int placementId, out ParentRef parent)
    {
        var bestSerial = int.MaxValue;
        var bestPlacementId = 0;
        var found = false;
        var shownByPlaceholders = false;

        var lines = buffer.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line is null || !line.HasImages)
                continue;

            var runs = line.Placements;
            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run.ClientImageId != imageId || (placementId != 0 && run.PlacementId != placementId))
                    continue;

                if (run.Kind == PlacementKind.Placeholder)
                {
                    shownByPlaceholders = true;
                }
                else if (run.Kind == PlacementKind.Kitty && run.Serial < bestSerial)
                {
                    bestSerial = run.Serial;
                    bestPlacementId = run.PlacementId;
                    found = true;
                }
            }
        }

        // A relative placement clipped entirely out of the buffer has no runs, and is still a
        // placement that can be named.
        foreach (var link in _relative.Links)
        {
            if (ReferenceEquals(link.Buffer, buffer) && link.ImageId == imageId
                && (placementId == 0 || link.PlacementId == placementId) && link.Serial < bestSerial)
            {
                bestSerial = link.Serial;
                bestPlacementId = link.PlacementId;
                found = true;
            }
        }

        if (found)
        {
            parent = bestPlacementId != 0
                ? new ParentRef(ParentKind.Keyed, imageId, bestPlacementId, 0)
                : new ParentRef(ParentKind.Serial, imageId, 0, bestSerial);
            return true;
        }

        if (shownByPlaceholders || _relative.IsDeclaredVirtual(imageId, placementId))
        {
            parent = new ParentRef(ParentKind.Virtual, imageId, placementId, 0);
            return true;
        }

        parent = default;
        return false;
    }

    /// <summary>
    /// Forgets relative placements of an image, all of them or the one with a placement id, because
    /// a delete or a retransmission named them. Their runs have already gone with the rest of the
    /// image's; what is left is the links, including those of children drawn nowhere.
    /// </summary>
    private void ForgetRelativePlacementsOf(uint imageId, int placementId)
    {
        if (_relative.Count == 0)
            return;

        _relative.RemoveWhere(l => l.ImageId == imageId && (placementId == 0 || l.PlacementId == placementId));
    }

    /// <summary>
    /// After a write: sync only if it may have moved or removed a parent or a drawn child, added the
    /// lines a clipped child was waiting for, or written placeholder cells a virtual parent is made of.
    /// </summary>
    /// <remarks>
    /// <para>Ordinary scrolling moves a parent and its children together, because both are on lines,
    /// so most writes need nothing at all: what fell off the front of the scrollback is arithmetic on
    /// the list's head, and the stored positions are shifted by it. Lines moved in place -- the
    /// alternate screen, a scroll region, insert and delete line, reverse index -- show up as a
    /// sentinel line no longer at its index, and an erase as a sentinel line without its run.</para>
    /// <para>Placeholder cells erased by ordinary text are not noticed until the next placeholder
    /// cell, graphics command or resize: seeing them go would cost every printed character.</para>
    /// </remarks>
    private void FollowRelativePlacementsAfterWrite()
    {
        if (_relativePlaceholdersWritten)
        {
            SyncRelativePlacements(redrawAll: false);
            return;
        }

        foreach (var watch in _relativeWatches)
        {
            var lines = watch.Buffer.Lines;
            if (lines.MaxLength != watch.MaxLength || lines.Length < watch.Length)
            {
                SyncRelativePlacements(redrawAll: false);
                return;
            }

            var dropped = lines.MaxLength > 0
                ? ((lines.Head - watch.Head) % lines.MaxLength + lines.MaxLength) % lines.MaxLength
                : 0;

            if (dropped > 0)
            {
                if (dropped > watch.Horizon)
                {
                    SyncRelativePlacements(redrawAll: false);
                    return;
                }

                foreach (var link in _relative.Links)
                {
                    if (!ReferenceEquals(link.Buffer, watch.Buffer))
                        continue;

                    link.OriginRow -= dropped;
                    link.DrawnFirst = Math.Max(0, link.DrawnFirst - dropped);
                    link.DrawnLast -= dropped;
                }

                var sentinels = watch.Sentinels;
                for (var s = 0; s < sentinels.Count; s++)
                    sentinels[s] = sentinels[s] with { Index = sentinels[s].Index - dropped };

                watch.Horizon -= dropped;
                if (watch.WaitingFor != long.MaxValue)
                    watch.WaitingFor -= dropped;
                watch.Head = lines.Head;
            }

            // The buffer has grown, or lines have risen, to a row a clipped child was missing.
            if (lines.Length > watch.WaitingFor)
            {
                SyncRelativePlacements(redrawAll: false);
                return;
            }

            watch.Length = lines.Length;

            foreach (var (index, line, serial) in watch.Sentinels)
            {
                // Below zero is a line that left the scrollback, which the horizon has already judged.
                if (index >= 0 && (index >= lines.Length || !ReferenceEquals(lines[index], line)
                                   || !HoldsRun(line, serial)))
                {
                    SyncRelativePlacements(redrawAll: false);
                    return;
                }
            }
        }
    }

    private static bool HoldsRun(BufferLine line, int serial)
    {
        if (!line.HasImages)
            return false;

        var runs = line.Placements;
        for (var r = 0; r < runs.Count; r++)
        {
            if (runs[r].Serial == serial)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Brings every relative placement into line with its parent: removes the children of parents
    /// that have gone, forgets links whose child has gone, and draws again what has moved.
    /// </summary>
    /// <param name="redrawAll">Draw every child again, moved or not, as after a resize.</param>
    private void SyncRelativePlacements(bool redrawAll)
    {
        _relativeSyncs++;
        _relativeWatches.Clear();
        _relativePlaceholdersWritten = false;

        if (_relative.Count != 0)
        {
            // At most two buffers, normal and alternate.
            TerminalBuffer? first = null, second = null;
            foreach (var link in _relative.Links)
            {
                if (first is null)
                    first = link.Buffer;
                else if (!ReferenceEquals(link.Buffer, first))
                    second ??= link.Buffer;
            }

            if (first is not null)
                SyncRelativePlacements(first, redrawAll);
            if (second is not null)
                SyncRelativePlacements(second, redrawAll);
        }

        _relativeWatch = _relative.Count != 0;
    }

    /// <summary>Where the runs of one placement were found: its top-left, and the lines it is on.</summary>
    private struct RunSpan
    {
        public long OriginRow;
        public int OriginCol;
        public int First;
        public int Last;
    }

    private void SyncRelativePlacements(TerminalBuffer buffer, bool redrawAll)
    {
        var links = new List<RelativeLink>();
        foreach (var link in _relative.Links)
        {
            if (ReferenceEquals(link.Buffer, buffer))
                links.Add(link);
        }

        // ---- one pass over the lines, looking only for what the links name ----------------------

        var wantedSerials = new HashSet<int>();
        var wantedKeys = new HashSet<(uint, int)>();
        var wantedPlaceholderImages = new HashSet<uint>();
        foreach (var link in links)
        {
            wantedSerials.Add(link.Serial);
            switch (link.Parent.Kind)
            {
                case ParentKind.Keyed: wantedKeys.Add((link.Parent.ImageId, link.Parent.PlacementId)); break;
                case ParentKind.Serial: wantedSerials.Add(link.Parent.Serial); break;
                default: wantedPlaceholderImages.Add(link.Parent.ImageId); break;
            }
        }

        var spans = new Dictionary<int, RunSpan>();
        var serialByKey = new Dictionary<(uint, int), int>();
        var placeholderTopLeft = new Dictionary<(uint, int), (long Row, long Col)>();

        var lines = buffer.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line is null || !line.HasImages)
                continue;

            var runs = line.Placements;
            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run.Kind == PlacementKind.Kitty)
                {
                    var byKey = run.PlacementId != 0 && wantedKeys.Contains((run.ClientImageId, run.PlacementId));
                    if (!byKey && !wantedSerials.Contains(run.Serial))
                        continue;

                    if (byKey)
                        serialByKey.TryAdd((run.ClientImageId, run.PlacementId), run.Serial);

                    if (spans.TryGetValue(run.Serial, out var span))
                    {
                        span.Last = i;
                        spans[run.Serial] = span;
                    }
                    else
                    {
                        spans[run.Serial] = new RunSpan
                        {
                            OriginRow = (long)i - run.TileRow,
                            OriginCol = run.Column,
                            First = i,
                            Last = i
                        };
                    }
                }
                else if (run.Kind == PlacementKind.Placeholder && wantedPlaceholderImages.Contains(run.ClientImageId))
                {
                    // A virtual placement's position is the least row and the least column of all the
                    // cells showing it, taken separately.
                    Lower((run.ClientImageId, 0), i, run.Column);
                    if (run.PlacementId != 0)
                        Lower((run.ClientImageId, run.PlacementId), i, run.Column);
                }
            }
        }

        void Lower((uint, int) key, long row, long col)
        {
            placeholderTopLeft[key] = placeholderTopLeft.TryGetValue(key, out var seen)
                ? (Math.Min(seen.Row, row), Math.Min(seen.Col, col))
                : (row, col);
        }

        // ---- remove what has lost its parent, to a fixed point ----------------------------------

        var byKeyLink = new Dictionary<(uint, int), RelativeLink>();
        var bySerialLink = new Dictionary<int, RelativeLink>();
        foreach (var link in links)
        {
            bySerialLink[link.Serial] = link;
            if (link.PlacementId != 0)
                byKeyLink[(link.ImageId, link.PlacementId)] = link;
        }

        RelativeLink? ParentLink(ParentRef parent) => parent.Kind switch
        {
            ParentKind.Keyed => byKeyLink.GetValueOrDefault((parent.ImageId, parent.PlacementId)),
            ParentKind.Serial => bySerialLink.GetValueOrDefault(parent.Serial),
            _ => null
        };

        bool ParentPresent(ParentRef parent) => parent.Kind switch
        {
            ParentKind.Keyed => serialByKey.ContainsKey((parent.ImageId, parent.PlacementId))
                                || byKeyLink.ContainsKey((parent.ImageId, parent.PlacementId)),
            ParentKind.Serial => spans.ContainsKey(parent.Serial) || bySerialLink.ContainsKey(parent.Serial),
            _ => _relative.IsDeclaredVirtual(parent.ImageId, parent.PlacementId)
                 || placeholderTopLeft.ContainsKey((parent.ImageId, parent.PlacementId))
        };

        var origins = new Dictionary<RelativeLink, (long Row, long Col)?>();

        (long Row, long Col)? OriginOf(RelativeLink link, int depth)
        {
            if (origins.TryGetValue(link, out var known))
                return known;

            // Chains are bounded when they are made; this bounds them again in case the table is
            // ever wrong, since an unbounded walk here would hang the terminal.
            if (depth > RelativePlacements.MaxDepth)
                return null;

            (long Row, long Col)? parentOrigin;
            if (link.Parent.Kind == ParentKind.Virtual)
            {
                parentOrigin = placeholderTopLeft.TryGetValue((link.Parent.ImageId, link.Parent.PlacementId),
                                                              out var topLeft)
                    ? topLeft
                    : null;
            }
            else if (ParentLink(link.Parent) is { } parentLink)
            {
                // A relative parent's own position, not where its runs are: those may be clipped.
                parentOrigin = OriginOf(parentLink, depth + 1);
            }
            else
            {
                var serial = link.Parent.Kind == ParentKind.Keyed
                    ? serialByKey.GetValueOrDefault((link.Parent.ImageId, link.Parent.PlacementId))
                    : link.Parent.Serial;
                parentOrigin = spans.TryGetValue(serial, out var root) ? (root.OriginRow, root.OriginCol) : null;
            }

            (long Row, long Col)? origin = parentOrigin is { } p
                ? (p.Row + link.OffsetRows, p.Col + link.OffsetCols)
                : null;
            origins[link] = origin;
            return origin;
        }

        // A drawn child with no run left anywhere is gone for good if its runs were erased, or if it
        // left through the top of the history. Pushed off the bottom, or out of a scroll region,
        // while its parent stayed, it has not: a child moves only when its parent does.
        //
        // Erased is told by the line objects, wherever they are now, not by an index, which is only
        // brought up to date between writes and commands. Lines that move keep their runs, and the
        // lines that come in are new -- IL, DL, reverse index, a region or the alternate screen all
        // allocate them -- so a line still in the list without the run had it erased. The one line
        // reused is the oldest, taken by a full history for its new bottom line; a child on it left
        // through the top, and goes either way.
        HashSet<BufferLine>? stillHere = null;
        foreach (var link in links)
        {
            if (!link.Drawn || spans.ContainsKey(link.Serial))
                continue;

            stillHere ??= new HashSet<BufferLine>(ReferenceEqualityComparer.Instance);
            if (link.DrawnLine is { } top)
                stillHere.Add(top);
            if (link.DrawnLastLine is { } bottom)
                stillHere.Add(bottom);
        }

        if (stillHere is { Count: > 0 })
        {
            // Only when a drawn child has vanished, which is rare: a second pass, keeping what is found.
            var found = new HashSet<BufferLine>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < lines.Length && found.Count < stillHere.Count; i++)
            {
                if (lines[i] is { } line && stillHere.Contains(line))
                    found.Add(line);
            }
            stillHere = found;
        }

        bool GoneForGood(RelativeLink link)
        {
            if (stillHere is not null
                && ((link.DrawnLine is { } top && stillHere.Contains(top))
                    || (link.DrawnLastLine is { } bottom && stillHere.Contains(bottom))))
                return true;

            return OriginOf(link, 0) is { } origin && origin.Row + link.Geometry.Rows <= 0;
        }

        var alive = new HashSet<RelativeLink>(links);
        bool changed;
        do
        {
            changed = false;
            foreach (var link in links)
            {
                if (!alive.Contains(link))
                    continue;

                if (link.Drawn && !spans.ContainsKey(link.Serial))
                {
                    if (GoneForGood(link))
                    {
                        // Nothing to remove: its runs are gone already.
                        Forget(link, removeRuns: false);
                        changed = true;
                        continue;
                    }

                    // Drawn again below, at its offset.
                    link.Drawn = false;
                    link.HasOrigin = false;
                }

                if (!ParentPresent(link.Parent))
                {
                    Forget(link, removeRuns: true);
                    changed = true;
                }
            }
        }
        while (changed);

        void Forget(RelativeLink link, bool removeRuns)
        {
            alive.Remove(link);
            _relative.Remove(link);
            bySerialLink.Remove(link.Serial);
            if (link.PlacementId != 0 && byKeyLink.TryGetValue((link.ImageId, link.PlacementId), out var held)
                && ReferenceEquals(held, link))
                byKeyLink.Remove((link.ImageId, link.PlacementId));

            if (link.PlacementId != 0 && serialByKey.TryGetValue((link.ImageId, link.PlacementId), out var serial)
                && serial == link.Serial)
                serialByKey.Remove((link.ImageId, link.PlacementId));

            if (spans.Remove(link.Serial, out var span) && removeRuns)
                RemoveRuns(buffer, link.Serial, span.First, span.Last);

            if (removeRuns)
                FreeIfNoLongerPlaced(link);
        }

        // ---- draw again whatever has moved ------------------------------------------------------

        foreach (var link in links)
        {
            if (!alive.Contains(link))
                continue;

            // Where its runs are now. Lines moved in place can carry a child away from a parent that
            // did not move, and then the child goes back.
            var linesMoved = false;
            if (spans.TryGetValue(link.Serial, out var span))
            {
                link.DrawnFirst = span.First;
                link.DrawnLast = span.Last;
                link.DrawnLine = lines[span.First];
                link.DrawnLastLine = lines[span.Last];
                linesMoved = span.OriginRow != link.OriginRow;
            }

            // A virtual parent whose cells are all gone has no position for now; the child stays
            // where it is rather than vanishing and coming back.
            if (OriginOf(link, 0) is not { } origin)
                continue;

            if (redrawAll || linesMoved || link.ClippedBelow || !link.HasOrigin
                || origin.Row != link.OriginRow || origin.Col != link.OriginCol)
                DrawRelative(link, origin.Row, origin.Col);
        }

        // ---- what a write has to watch for ------------------------------------------------------

        if (alive.Count == 0)
            return;

        var watch = new RelativeWatch
        {
            Buffer = buffer,
            Head = lines.Head,
            Length = lines.Length,
            MaxLength = lines.MaxLength,
            WaitingFor = long.MaxValue
        };

        var sentinels = watch.Sentinels;
        void Watch(int first, int last, int serial)
        {
            if (lines[first] is { } top)
                sentinels.Add((first, top, serial));
            if (last != first && lines[last] is { } bottom)
                sentinels.Add((last, bottom, serial));
        }

        var horizon = long.MaxValue;
        var roots = new HashSet<int>();
        foreach (var link in alive)
        {
            if (link.Drawn)
            {
                horizon = Math.Min(horizon, link.DrawnLast);
                Watch(link.DrawnFirst, link.DrawnLast, link.Serial);
            }

            // Its first missing row is the first line past the buffer, or its own top if lower.
            if (link.ClippedBelow)
                watch.WaitingFor = Math.Min(watch.WaitingFor, Math.Max(link.OriginRow, lines.Length));

            if (link.Parent.Kind != ParentKind.Virtual && ParentLink(link.Parent) is null)
            {
                var serial = link.Parent.Kind == ParentKind.Keyed
                    ? serialByKey.GetValueOrDefault((link.Parent.ImageId, link.Parent.PlacementId))
                    : link.Parent.Serial;
                if (spans.TryGetValue(serial, out var root) && roots.Add(serial))
                {
                    horizon = Math.Min(horizon, root.Last);
                    Watch(root.First, root.Last, serial);
                }
            }
        }

        watch.Horizon = horizon;
        _relativeWatches.Add(watch);
    }

    /// <summary>
    /// Draws a child with its top-left at <paramref name="top"/>, <paramref name="left"/>, replacing
    /// wherever it was drawn before.
    /// </summary>
    /// <remarks>
    /// <para>The part outside the buffer is clipped, never moved: rows above the first line or below
    /// the last are not drawn, and columns left of the first are cropped off the source, so what is
    /// left of the picture stays exactly where it would have been. Off the right is left alone, as
    /// for every placement -- a wider window shows more of it.</para>
    /// <para>Each line is finished before the next is touched, its old run out and its new one in
    /// back to back, rather than clearing the child everywhere and then drawing it everywhere: a
    /// renderer reading without the lock can catch one line mid-change, never the whole picture
    /// missing.</para>
    /// </remarks>
    private void DrawRelative(RelativeLink link, long top, long left)
    {
        var lines = link.Buffer.Lines;
        var length = lines.Length;
        var geometry = link.Geometry;

        var skipCols = 0;
        var column = 0;
        var showCols = true;
        if (left < 0)
        {
            if (-left >= geometry.Cols)
                showCols = false;
            else
                skipCols = (int)-left;
        }
        else if (left > MaxRelativeColumn)
        {
            showCols = false;
        }
        else
        {
            column = (int)left;
        }

        // c= is the client's, so the box may be any width; the run's end column must still fit.
        var cols = (int)Math.Min(geometry.Cols - skipCols, (long)int.MaxValue - column);

        // The lines to touch: where it was, and where it goes.
        var first = Math.Max(0L, top);
        var last = Math.Min(length - 1L, top + geometry.Rows - 1);
        if (link.Drawn)
        {
            first = Math.Min(first, link.DrawnFirst);
            last = Math.Max(last, link.DrawnLast);
        }

        var serial = link.Serial;
        Func<LinePlacement, bool> isThis = p => p.Serial == serial;
        int drawnFirst = -1, drawnLast = -1;

        // Bounded in long arithmetic and only then narrowed: a V near int.MaxValue puts the child
        // billions of lines down, and narrowing that first would wrap it to a negative index.
        var from = Math.Max(0L, first);
        var to = Math.Min(length - 1L, last);
        for (var index = from; index <= to; index++)
        {
            var i = (int)index;
            var line = lines[i];
            if (line is null)
                continue;

            var tileRow = i - top;
            var show = showCols && tileRow >= 0 && tileRow < geometry.Rows
                       && TryBuildKittyRun(geometry, (int)tileRow, skipCols, column, cols, serial, link.ImageId,
                                           out var run)
                ? run
                : (LinePlacement?)null;

            if (line.HasImages)
                line.RemovePlacements(isThis);

            if (show is { } placed)
            {
                line.AddPlacement(placed, geometry.Image);
                if (drawnFirst < 0)
                    drawnFirst = i;
                drawnLast = i;
            }
        }

        link.HasOrigin = true;
        link.OriginRow = top;
        link.OriginCol = left;
        link.Drawn = drawnFirst >= 0;
        link.DrawnFirst = drawnFirst;
        link.DrawnLast = drawnLast;
        link.DrawnLine = drawnFirst >= 0 ? lines[drawnFirst] : null;
        link.DrawnLastLine = drawnLast >= 0 ? lines[drawnLast] : null;
        link.ClippedBelow = top + geometry.Rows > length;
    }

    /// <summary>Removes one placement's runs from a range of lines.</summary>
    private static void RemoveRuns(TerminalBuffer buffer, int serial, int first, int last)
    {
        var lines = buffer.Lines;
        Func<LinePlacement, bool> isThis = p => p.Serial == serial;
        for (var i = Math.Max(0, first); i <= last && i < lines.Length; i++)
        {
            var line = lines[i];
            if (line is not null && line.HasImages)
                line.RemovePlacements(isThis);
        }
    }

    /// <summary>
    /// Frees the image of a child removed with its parent, once nothing shows it any more.
    /// </summary>
    /// <remarks>
    /// The protocol's own rule: "If the image that the relative placement is a placement of, has no
    /// more placements, the image is deleted as well." Only an image still stored under the child's
    /// id as the very pixels it showed -- a client that has since sent new pixels under that id
    /// meant the new ones to stay.
    /// </remarks>
    private void FreeIfNoLongerPlaced(RelativeLink link)
    {
        var image = link.Geometry.Image;
        if (!_kittyImages.Holds(link.ImageId, image))
            return;

        foreach (var other in _relative.Links)
        {
            if (other.ImageId == link.ImageId)
                return;
        }

        if (_relative.IsDeclaredVirtual(link.ImageId, 0) || _terminal.ShowsImage(image))
            return;

        _kittyImages.Remove(link.ImageId);
    }

    /// <summary>
    /// Builds the run for one row of a Kitty placement, optionally with columns cropped off the left.
    /// </summary>
    /// <param name="skipCols">Columns of the placement cut off at the left edge of the screen.</param>
    /// <param name="column">The screen column the run starts at.</param>
    /// <param name="cols">How many columns the run covers: the placement's, less those skipped.</param>
    /// <remarks>
    /// <para>The row's own slice of the source comes from the placement rather than the image,
    /// because a Kitty placement may be cropped and scaled: row 3 of a stretched box is not the same
    /// pixels as row 3 of the picture at its natural size.</para>
    /// <para>A cropped run starts at the first column still showing, at that column's pixels, and
    /// with no offset inside its first cell -- the offset belonged to the cell that was cut off.</para>
    /// </remarks>
    private static bool TryBuildKittyRun(ImagePlacement placement, int tileRow, int skipCols, int column, int cols,
                                         int serial, uint clientImageId, out LinePlacement run)
    {
        run = default;
        if (!placement.TryGetTileLayout(skipCols, tileRow, out var srcX, out var srcY, out _, out var srcHeight,
                                        out _, out _, out _, out _))
            return false;

        if (skipCols == 0)
            srcX = placement.SourceX;

        run = new LinePlacement(
            placement.Image.Id,
            column,
            cols,
            srcX: srcX,
            srcY: srcY,
            srcWidth: placement.SourceX + placement.SourceWidth - srcX,
            srcHeight: srcHeight,
            kind: PlacementKind.Kitty,
            placementId: placement.Id,
            offsetX: skipCols == 0 ? (short)placement.OffsetX : (short)0,
            // Only the first row is shifted down inside its cell. Every row after it starts at the
            // top of its own, or the offset would be re-applied per row and walk the picture down.
            offsetY: tileRow == 0 ? (short)placement.OffsetY : (short)0,
            zIndex: (short)placement.ZIndex,
            serial: serial,
            // The scaling context TryGetTileLayout used, or the renderer cannot know whether this
            // strip is the picture at its own size or its share of a stretched box -- and a
            // stretched strip must fill its whole row.
            pxPerCellX: placement.Scaling == ImageScaling.Natural
                ? 0
                : (float)placement.SourceWidth / placement.Cols,
            pxPerCellY: placement.Scaling == ImageScaling.Natural
                ? 0
                : (float)placement.SourceHeight / placement.Rows,
            clientImageId: clientImageId,
            tileRow: tileRow);
        return true;
    }
}
