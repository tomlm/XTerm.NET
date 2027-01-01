namespace XTerm;

/// <summary>
/// Visibility reports: <c>CSI ? 998 n</c> and DEC private mode 2033.
/// </summary>
public partial class Terminal
{
    // The host owns the visibility, the parser owns the mode that asks to hear about it, and the
    // two are written from different threads.
    private readonly Lock _visibilityLock = new();
    private bool _visible = true;
    private bool _visibilityReports;

    /// <summary>
    /// Whether the host is showing this terminal. Defaults to true.
    /// </summary>
    /// <remarks>
    /// <para>Set it to false when nobody can see the terminal -- its window minimised, its tab in
    /// the background, its pane scrolled out of view -- and back to true when they can again. An
    /// application asks with <c>CSI ? 998 n</c>, or sets mode 2033
    /// (<see cref="VisibilityReports"/>) to be told of every change, so it can stop animating or
    /// polling while it is hidden. True is reported as "potentially visible": a host that never
    /// sets this is reported as visible, which is the safe answer.</para>
    /// <para>A report is sent only when the value changes and the mode is set; assigning the value
    /// it already has sends nothing. A reset (RIS or DECSTR) never changes this: it is the host's
    /// state, not the application's.</para>
    /// <para>The report goes out on <see cref="DataReceived"/>, raised synchronously on the thread
    /// that assigns this, after the new value is in place. Assign it from the thread that calls
    /// <see cref="Write(string)"/>, or under whatever the host already holds around it, if the
    /// report must stay in order with the answer to a <c>CSI ? 998 n</c> being parsed at the same
    /// moment; from any other thread the two can reach the application in either order.</para>
    /// </remarks>
    public bool Visible
    {
        get { lock (_visibilityLock) return _visible; }
        set
        {
            lock (_visibilityLock)
            {
                if (_visible == value)
                    return;
                _visible = value;
                if (!_visibilityReports)
                    return;
            }

            // Outside the lock: a DataReceived handler that waits on the thread that is parsing
            // would otherwise deadlock against it.
            RaiseDataReceived(VisibilityReport(value));
        }
    }

    /// <summary>
    /// Whether an application has asked to be told when <see cref="Visible"/> changes (DEC
    /// private mode 2033).
    /// </summary>
    /// <remarks>
    /// Set by the application rather than the host, which is why there is no public setter:
    /// enabling the mode obliges the terminal to send a report immediately, and an embedder
    /// assigning the property would get the flag without the report. Off by default; RIS turns it
    /// off, DECSTR leaves it alone, as with modes 1004 and 2048.
    /// </remarks>
    public bool VisibilityReports
    {
        get { lock (_visibilityLock) return _visibilityReports; }
        internal set { lock (_visibilityLock) _visibilityReports = value; }
    }

    /// <summary>
    /// Sends the visibility report for the current state, whether or not mode 2033 is set: the
    /// answer to <c>CSI ? 998 n</c>, and the report DECSET 2033 owes on being set.
    /// </summary>
    internal void SendVisibilityReport() => RaiseDataReceived(VisibilityReport(Visible));

    private static string VisibilityReport(bool visible) =>
        visible ? "\u001b[?999;1n" : "\u001b[?999;2n";
}
