using System.Diagnostics;

namespace XTerm.Input;

/// <summary>
/// Tracks mouse state and generates mouse event sequences.
/// </summary>
public class MouseTracker
{
    private readonly Terminal _terminal;
    private MouseButton _lastButton = MouseButton.None;
    private int _lastX = -1;
    private int _lastY = -1;
    private bool _isButtonDown = false;

    // Mouse modes
    public MouseTrackingMode TrackingMode { get; set; } = MouseTrackingMode.None;
    public MouseEncoding Encoding { get; set; } = MouseEncoding.Default;
    public bool FocusEvents { get; set; } = false;

    public MouseTracker(Terminal terminal)
    {
        _terminal = terminal;
    }

    /// <summary>
    /// Generates a mouse event sequence.
    /// </summary>
    public string GenerateMouseEvent(MouseButton button, int x, int y, MouseEventType eventType, KeyModifiers modifiers = KeyModifiers.None)
    {
        // A host that only knows the cell still gets an answer in pixel mode: the cell's top-left
        // corner, from the same cell metrics a CSI 16 t query reports. An application dividing by
        // those metrics recovers exactly the cell that was clicked -- which is all this host knows.
        return GenerateMouseEvent(button, x, y,
            x * Math.Max(1, _terminal.Options.CellWidthPixels),
            y * Math.Max(1, _terminal.Options.CellHeightPixels),
            eventType, modifiers);
    }

    /// <summary>
    /// Generates a mouse event sequence for a host that knows the pointer's pixel position.
    /// </summary>
    /// <remarks>
    /// <paramref name="pixelX"/> and <paramref name="pixelY"/> are 0-based offsets from the top-left
    /// of the cell area, in the same device pixels as <c>CellWidthPixels</c>. They are used only
    /// under SGR-Pixels (DECSET 1016); every other encoding reports the cell.
    /// </remarks>
    public string GenerateMouseEvent(MouseButton button, int x, int y, int pixelX, int pixelY, MouseEventType eventType, KeyModifiers modifiers = KeyModifiers.None)
    {
        // Check if this mode supports this event type
        if (!ShouldReportEvent(button, eventType))
            return string.Empty;

        // Update state
        UpdateState(button, x, y, eventType);

        // Generate sequence based on encoding
        return Encoding switch
        {
            MouseEncoding.SGR => GenerateSGRSequence(button, x, y, eventType, modifiers),
            // 1016 is 1006 with the coordinates swapped for pixels -- same button byte, same M/m
            // terminator, and 1-based like xterm's (EmitMousePosition adds one in both modes).
            MouseEncoding.SGRPixels => GenerateSGRSequence(button, Math.Max(0, pixelX), Math.Max(0, pixelY), eventType, modifiers),
            MouseEncoding.URXVT => GenerateURXVTSequence(button, x, y, eventType, modifiers),
            MouseEncoding.Utf8 => GenerateUTF8Sequence(button, x, y, eventType, modifiers),
            _ => GenerateDefaultSequence(button, x, y, eventType, modifiers)
        };
    }

    /// <summary>
    /// Generates a focus event sequence.
    /// </summary>
    public string GenerateFocusEvent(bool focused)
    {
        if (!FocusEvents)
            return string.Empty;

        return focused ? "\u001b[I" : "\u001b[O";
    }

    private bool ShouldReportEvent(MouseButton button, MouseEventType eventType)
    {
        if (TrackingMode == MouseTrackingMode.None)
            return false;
        return TrackingMode switch
        {
            MouseTrackingMode.X10 => eventType == MouseEventType.Down,
            MouseTrackingMode.VT200 => eventType is MouseEventType.Down or MouseEventType.Up
                                        or MouseEventType.WheelUp or MouseEventType.WheelDown
                                        or MouseEventType.WheelLeft or MouseEventType.WheelRight,
            MouseTrackingMode.ButtonEvent => eventType != MouseEventType.Move,
            MouseTrackingMode.AnyEvent => true,
            _ => false
        };
    }

    private void UpdateState(MouseButton button, int x, int y, MouseEventType eventType)
    {
        _lastX = x;
        _lastY = y;

        if (eventType == MouseEventType.Down)
        {
            _lastButton = button;
            _isButtonDown = true;
        }
        else if (eventType == MouseEventType.Up)
        {
            _isButtonDown = false;
        }
    }

    private string GenerateDefaultSequence(MouseButton button, int x, int y, MouseEventType eventType, KeyModifiers modifiers)
    {
        // X10/VT200 format: ESC [ M Cb Cx Cy
        // Where Cb, Cx, Cy are encoded as value + 32 (to make printable ASCII)
        
        int cb = EncodeButtonDefault(button, eventType, modifiers);
        int cx = x + 1 + 32; // 1-based + 32 offset
        int cy = y + 1 + 32; // 1-based + 32 offset

        // This report is a BYTE sequence, but what leaves here is a string the host UTF-8 encodes
        // on its way to the pty -- the same encoding that makes mode 1005 below come out right
        // makes this one come out wrong. A coordinate above 127 leaves as two bytes, and the
        // application reads a column nobody clicked.
        //
        // So the transport, not the encoding, sets the ceiling: 127 - 32 = 95 addressable columns
        // and rows. Past that the report is suppressed rather than clamped, because a clamped
        // report is a confident lie -- every click past column 95 arrives as column 95 and a TUI
        // acts on the wrong widget, where a missing report is merely a click that did nothing.
        // vte and konsole drop it too, and xterm.js suppresses at its own ceiling rather than
        // clamping. An application that needs the whole screen asks for SGR (1006) or UTF-8
        // (1005) coordinates, both of which survive this transport intact.
        if (cb > 127 || cx > 127 || cy > 127)
            return string.Empty;

        return $"\u001b[M{(char)cb}{(char)cx}{(char)cy}";
    }

    private string GenerateUTF8Sequence(MouseButton button, int x, int y, MouseEventType eventType, KeyModifiers modifiers)
    {
        // Similar to default but uses UTF-8 encoding for coordinates > 223
        int cb = EncodeButtonDefault(button, eventType, modifiers);

        // Mode 1005 encodes a coordinate as UTF-8, and the protocol allows up to two bytes -- so
        // 2047 is the ceiling, not int.MaxValue. Past it EncodeUTF8Coord emitted three-byte forms
        // the specification does not define, which an application decodes as the wrong column.
        int cx = Math.Clamp(x + 1 + 32, 32, 2047);
        int cy = Math.Clamp(y + 1 + 32, 32, 2047);

        return $"\u001b[M{(char)cb}{EncodeUTF8Coord(cx)}{EncodeUTF8Coord(cy)}";
    }

    private string GenerateSGRSequence(MouseButton button, int x, int y, MouseEventType eventType, KeyModifiers modifiers)
    {
        // SGR format: ESC [ < Cb ; Cx ; Cy M/m
        // M for button press, m for button release
        // No encoding offset, coordinates are decimal numbers (1-based)

        int cb = EncodeButtonSGR(button, eventType, modifiers);
        int cx = x + 1; // 1-based
        int cy = y + 1; // 1-based

        char terminator = (eventType == MouseEventType.Up) ? 'm' : 'M';

        return $"\u001b[<{cb};{cx};{cy}{terminator}";
    }

    private string GenerateURXVTSequence(MouseButton button, int x, int y, MouseEventType eventType, KeyModifiers modifiers)
    {
        // URXVT format: ESC [ Cb ; Cx ; Cy M
        int cb = EncodeButtonDefault(button, eventType, modifiers);
        int cx = x + 1; // 1-based
        int cy = y + 1; // 1-based

        return $"\u001b[{cb};{cx};{cy}M";
    }

    /// <summary>
    /// Encodes button for X10/VT200/UTF8/URXVT formats (includes +32 base).
    /// </summary>
    private int EncodeButtonDefault(MouseButton button, MouseEventType eventType, KeyModifiers modifiers)
    {
        int cb = 32; // Base value for X10/VT200

        // Button encoding. The four wheel buttons' enum values are their codes: 64/65 vertical,
        // 66/67 horizontal (X11 buttons 4-7).
        if (IsWheel(button))
        {
            cb += (int)button;
        }
        else if (eventType == MouseEventType.Move || eventType == MouseEventType.Drag)
        {
            // Motion events
            cb += 32; // Motion flag
            if (_isButtonDown)
            {
                cb += (int)_lastButton;
            }
            else
            {
                cb += 3; // No button (for move without button down)
            }
        }
        else if (eventType == MouseEventType.Up)
        {
            // Release - button 3 (no button info in X10/VT200)
            cb += 3;
        }
        else
        {
            // Button down
            cb += (int)button;
        }

        // Add modifier flags
        // X10 (DECSET 9) is the original protocol and carries no modifier bits at all -- button
        // and position, nothing else. Adding them shifted the button number an application reads,
        // so a shift-click arrived as a different button. Every later mode does carry them.
        if (TrackingMode != MouseTrackingMode.X10)
        {
            if ((modifiers & KeyModifiers.Shift) != 0) cb += 4;
            if ((modifiers & KeyModifiers.Alt) != 0) cb += 8;
            if ((modifiers & KeyModifiers.Control) != 0) cb += 16;
        }

        return cb;
    }

    /// <summary>
    /// Encodes button for SGR format (no +32 base, preserves button info on release).
    /// </summary>
    private int EncodeButtonSGR(MouseButton button, MouseEventType eventType, KeyModifiers modifiers)
    {
        int cb = 0; // No base offset for SGR

        // Button encoding
        if (IsWheel(button))
        {
            cb = (int)button;
        }
        else if (eventType == MouseEventType.Move || eventType == MouseEventType.Drag)
        {
            // Motion events - add motion flag (32)
            cb = 32;
            if (_isButtonDown && _lastButton != MouseButton.None)
            {
                cb += (int)_lastButton;
            }
            else
            {
                cb += 3; // No button pressed during move
            }
        }
        else if (eventType == MouseEventType.Up)
        {
            // SGR preserves button info on release (terminator 'm' indicates release). None is
            // -1, so a release reported without a button emitted ESC[<-1;7;7m -- a negative
            // parameter no parser accepts, and the sequence is discarded along with the release
            // the application was waiting for. Falling back to the last button held is what
            // actually happened; button 3 is the protocol's "no button" when even that is unknown.
            cb = button != MouseButton.None ? (int)button
               : _lastButton != MouseButton.None ? (int)_lastButton
               : 3;
        }
        else
        {
            // Button down
            cb = button != MouseButton.None ? (int)button : 3;
        }

        // Add modifier flags
        if ((modifiers & KeyModifiers.Shift) != 0) cb += 4;
        if ((modifiers & KeyModifiers.Alt) != 0) cb += 8;
        if ((modifiers & KeyModifiers.Control) != 0) cb += 16;

        return cb;
    }

    private static bool IsWheel(MouseButton button)
        => button is MouseButton.WheelUp or MouseButton.WheelDown
                  or MouseButton.WheelLeft or MouseButton.WheelRight;

    private string EncodeUTF8Coord(int value)
    {
        if (value < 128)
        {
            return ((char)value).ToString();
        }
        else
        {
            // UTF-8 encoding for values >= 128
            // This is simplified - proper UTF-8 encoding for coordinates
            return char.ConvertFromUtf32(value);
        }
    }

    /// <summary>
    /// Resets mouse tracking state.
    /// </summary>
    public void Reset()
    {
        TrackingMode = MouseTrackingMode.None;
        Encoding = MouseEncoding.Default;
        FocusEvents = false;
        _lastButton = MouseButton.None;
        _lastX = -1;
        _lastY = -1;
        _isButtonDown = false;
    }
}
