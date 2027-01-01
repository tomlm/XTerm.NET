using XTerm.Common;

namespace XTerm.Options;

/// <summary>
/// Terminal configuration options.
/// </summary>
public class TerminalOptions : ICloneable
{
    /// <summary>
    /// Number of columns in the terminal.
    /// </summary>
    /// <remarks>
    /// The starting size, kept in step afterwards: <see cref="Terminal.Resize"/> writes the new
    /// size back here, so this and <see cref="Terminal.Cols"/> do not drift apart.
    ///
    /// Writing it does NOT resize a running terminal — call <see cref="Terminal.Resize"/>, which
    /// changes both dimensions at once. Honouring each property on its own would resize twice,
    /// the first time through a width-and-height pair the caller never asked for, reflowing the
    /// buffer through a geometry that existed only between two statements.
    /// </remarks>
    public int Cols { get; set; } = 80;

    /// <summary>
    /// Number of rows in the terminal. See <see cref="Cols"/>: the starting size, kept in step by
    /// <see cref="Terminal.Resize"/>, which is also the way to change it.
    /// </summary>
    public int Rows { get; set; } = 24;

    /// <summary>
    /// Amount of scrollback in the terminal. 0 disables scrollback.
    /// </summary>
    /// <remarks>
    /// Live: setting this resizes the history a terminal already holds, growing it or dropping the
    /// oldest lines to fit. It was read once at construction and never again, so a host lowering a
    /// scrollback to reclaim memory, or raising it because the user asked, was answered by a
    /// property that reported the new value and changed nothing.
    ///
    /// Only the terminal this options object belongs to is affected, which is what makes the hook
    /// below safe: since options are snapshotted at construction, exactly one terminal reads any
    /// given instance.
    /// </remarks>
    public int Scrollback
    {
        get => _scrollback;
        set
        {
            if (value == _scrollback)
                return;

            _scrollback = value;
            ScrollbackChanged?.Invoke(value);
        }
    }

    private int _scrollback = 1000;

    /// <summary>
    /// Installed by <see cref="Terminal"/> on the snapshot it owns, so a later write to
    /// <see cref="Scrollback"/> reaches the buffer. Deliberately not copied by the copy
    /// constructor: a clone belongs to whoever cloned it, and carrying the hook would let one
    /// terminal resize another's history.
    /// </summary>
    internal Action<int>? ScrollbackChanged;

    /// <summary>
    /// Whether scrollback rows are packed into a compact form once the terminal goes idle. On by
    /// default.
    /// </summary>
    /// <remarks>
    /// <para>A row costs 24 bytes a column whatever is on it -- about 2 KB at 80 columns, so a
    /// scrollback of ordinary output is mostly blanks and repeated attributes. Packed, a row keeps
    /// its text up to its trailing blanks, narrowed to one byte a character where that is enough,
    /// and each rendition once per run, which for text is a fifth of the size or less at 80 columns
    /// and smaller still at wider ones. The work is
    /// done when output pauses -- see <see cref="Terminal.CompactScrollback"/> -- so it costs a
    /// flood nothing.</para>
    /// <para>Nothing observable changes: reading, searching, selecting, reflowing or writing a
    /// packed row gives what it gave before, a write restores the row first, and its version does
    /// not move. The default is on for that reason. Turn it off to keep every row in full form,
    /// trading memory for the small cost of reading a packed row; rows already packed stay packed
    /// until something writes to them.</para>
    /// <para>Live: read each time the terminal would pack.</para>
    /// </remarks>
    public bool CompactScrollback { get; set; } = true;

    /// <summary>
    /// Tab stop width.
    /// </summary>
    /// <remarks>
    /// Live: setting this lays the stops out again at the new spacing. It used to be read only by
    /// the reset that runs at construction, on a resize and on RIS, so a host changing it saw
    /// nothing happen and then saw it take effect later, when something unrelated resized the
    /// window -- which is worse than either, because the change looked ignored rather than
    /// pending.
    ///
    /// This lays the stops out from scratch, so stops an application placed itself with HTS are
    /// discarded. That is what changing the width means: the stops are no longer where the
    /// application put them.
    /// </remarks>
    public int TabStopWidth
    {
        get => _tabStopWidth;
        set
        {
            if (value == _tabStopWidth)
                return;

            _tabStopWidth = value;
            TabStopWidthChanged?.Invoke();
        }
    }

    private int _tabStopWidth = 8;

    /// <summary>
    /// Installed by <see cref="Terminal"/> on the snapshot it owns. Not copied by the copy
    /// constructor, for the reason given on <see cref="ScrollbackChanged"/>.
    /// </summary>
    internal Action? TabStopWidthChanged;

    /// <summary>
    /// Whether to enable bell sound/notification.
    /// </summary>
    public bool BellSound { get; set; } = false;

    /// <summary>
    /// Bell sound volume (0-1).
    /// </summary>
    public double BellVolume { get; set; } = 0.5;

    /// <summary>
    /// Enable bell style (sound, visual, both, none).
    /// </summary>
    public BellStyle BellStyle { get; set; } = BellStyle.None;

    /// <summary>
    /// Cursor blink rate in milliseconds.
    /// </summary>
    public int CursorBlinkRate { get; set; } = 530;

    /// <summary>
    /// Cursor style.
    /// </summary>
    public CursorStyle CursorStyle { get; set; } = CursorStyle.Block;

    /// <summary>
    /// Whether the cursor should blink.
    /// </summary>
    public bool CursorBlink { get; set; } = false;

    /// <summary>
    /// Font family.
    /// </summary>
    public string FontFamily { get; set; } = "monospace";

    /// <summary>
    /// Font size in pixels.
    /// </summary>
    public int FontSize { get; set; } = 15;

    /// <summary>
    /// Font weight.
    /// </summary>
    public string FontWeight { get; set; } = "normal";

    /// <summary>
    /// Font weight for bold text.
    /// </summary>
    public string FontWeightBold { get; set; } = "bold";

    /// <summary>
    /// Letter spacing.
    /// </summary>
    public double LetterSpacing { get; set; } = 0;

    /// <summary>
    /// Line height multiplier.
    /// </summary>
    public double LineHeight { get; set; } = 1.0;

    /// <summary>
    /// Whether to enable line wrapping.
    /// </summary>
    public bool Wraparound { get; set; } = true;

    /// <summary>
    /// Use per-codepoint widths for shells that count columns with wcwidth. Defaults to false.
    /// Read at terminal creation. DECSET 2027 selects Unicode clustering for subsequent text,
    /// and DECRST 2027 or a terminal reset restores the configured method.
    /// </summary>
    public bool LegacyGraphemeWidth { get; set; }

    /// <summary>
    /// Whether to convert EOL characters.
    /// </summary>
    public bool ConvertEol { get; set; } = false;

    /// <summary>
    /// Terminal type reported.
    /// </summary>
    public string TermName { get; set; } = "xterm";

    /// <summary>
    /// Whether to enable fast scrolling.
    /// </summary>
    public bool FastScrollModifier { get; set; } = false;

    /// <summary>
    /// Scroll sensitivity.
    /// </summary>
    public int ScrollSensitivity { get; set; } = 1;

    /// <summary>
    /// Whether to allow transparency.
    /// </summary>
    public bool AllowTransparency { get; set; } = false;

    /// <summary>
    /// Mac option is meta key.
    /// </summary>
    public bool MacOptionIsMeta { get; set; } = false;

    /// <summary>
    /// Right click selects word.
    /// </summary>
    public bool RightClickSelectsWord { get; set; } = true;

    /// <summary>
    /// Renderer type.
    /// </summary>
    public RendererType RendererType { get; set; } = RendererType.Canvas;

    /// <summary>
    /// Whether Sixel images are decoded and placed in the buffer.
    /// </summary>
    /// <remarks>
    /// Also governs whether the terminal advertises Sixel in its primary Device Attributes reply.
    /// Turning it off makes well-behaved applications send text instead of pictures, rather than
    /// sending pictures that get dropped.
    /// </remarks>
    public bool SixelEnabled { get; set; } = true;

    /// <summary>
    /// Whether Kitty graphics commands are honoured.
    /// </summary>
    /// <remarks>
    /// Turning it off makes the terminal refuse a query as well as a picture, so a well-behaved
    /// application falls back to text rather than sending images that get dropped.
    /// </remarks>
    public bool KittyGraphicsEnabled { get; set; } = true;

    /// <summary>Whether iTerm2 OSC 1337 inline images are honoured.</summary>
    public bool ITerm2ImagesEnabled { get; set; } = true;

    /// <summary>
    /// Whether Kitty desktop notification requests (OSC 99) are honoured.
    /// </summary>
    /// <remarks>
    /// On by default, matching every terminal that implements the protocol — kitty, Ghostty,
    /// foot, WezTerm and iTerm2 all ship desktop notifications enabled. The risk profile allows
    /// it: unlike clipboard READ-BACK, which exfiltrates data and stays opt-in, a notification
    /// hands pty-controlled text to a display-only OS API, and the worst a hostile pty writer
    /// (a remote host over ssh, say) achieves is annoyance the host can gate at display time.
    /// The default also decides discoverability: capability detectors probe with p=?, and a
    /// disabled gate deliberately refuses the query — so an off default reads as "unsupported"
    /// in every terminal comparison matrix. A host that prefers silence sets this false and the
    /// terminal refuses the query too, keeping well-behaved applications quiet rather than
    /// notifying into the void.
    /// </remarks>
    public bool KittyNotificationsEnabled { get; set; } = true;
    /// <summary>
    /// Whether applications may write to the host clipboard using OSC 52 or Kitty OSC 5522.
    /// </summary>
    public bool ClipboardWriteEnabled { get; set; } = true;

    /// <summary>
    /// Whether applications may read from the host clipboard using OSC 52 or Kitty OSC 5522.
    /// </summary>
    /// <remarks>
    /// Disabled by default because terminal output can otherwise exfiltrate clipboard contents.
    /// </remarks>
    public bool ClipboardReadEnabled { get; set; } = false;

    /// <summary>
    /// Whether DECRQCRA (<c>CSI Pid ; Pp ; Pt ; Pl ; Pb ; Pr * y</c>), the checksum of a
    /// rectangular area, is answered.
    /// </summary>
    /// <remarks>
    /// <para>Disabled by default for the same reason as <see cref="ClipboardReadEnabled"/>: it is a
    /// read-back. Checksumming one cell at a time recovers the screen's text, so a program -- or a
    /// remote host the user has just ssh'd to -- can read what was displayed before it started,
    /// including the alternate screen the last full-screen application left behind. WezTerm turned
    /// it off for this reason, xterm gates it behind <c>allowWindowOps</c>, and iTerm2 asks first.</para>
    /// <para>While off the request is ignored and nothing is sent, which is what xterm and WezTerm
    /// do when it is disallowed. esctest reads every cell back through this, so a conformance run
    /// needs it set true.</para>
    /// </remarks>
    public bool ChecksumReportsEnabled { get; set; } = false;

    /// <summary>
    /// Whether control characters survive <see cref="Terminal.Paste(TerminalPaste)"/>.
    /// </summary>
    /// <remarks>
    /// <para>Off by default, matching xterm's own <c>allowPasteControls</c>. Pasted text is
    /// attacker-influenced far more often than typed input is -- it comes from a web page, a chat
    /// message, a README -- and a paste carrying <c>ESC</c> can close the bracketed-paste wrapper
    /// early with <c>ESC [ 2 0 1 ~</c> and have everything after it read as though the user typed
    /// it. That is a path from "copied a command from a website" to "ran a different command".</para>
    /// <para>While off, control characters other than tab and carriage return are dropped from
    /// pasted text — C1 as well as C0, which is deliberate rather than incidental: U+009B is
    /// eight-bit CSI and starts a sequence exactly as <c>ESC [</c> does, so filtering only C0
    /// would leave the wrapper breakable by a paste that spells its escape differently. An
    /// embedder that genuinely wants to feed escape sequences to the application should call
    /// <see cref="Terminal.Write(string)"/>, which is the unfiltered path and always was.</para>
    /// </remarks>
    public bool AllowPasteControls { get; set; } = false;

    /// <summary>
    /// Maximum decoded clipboard bytes accepted in a Kitty OSC 5522 write.
    /// </summary>
    public int MaxClipboardBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>
    /// Whether the Kitty keyboard protocol sequences (CSI u) are honoured.
    /// </summary>
    /// <remarks>
    /// Turning it off makes the terminal ignore the query as well as the flags, so an application
    /// probing with CSI ? u gets no answer and stays in legacy encoding.
    /// </remarks>
    public bool KittyKeyboardEnabled { get; set; } = true;

    /// <summary>
    /// Whether mouse pointer shape requests (OSC 22) are honoured. On by default.
    /// </summary>
    /// <remarks>
    /// The emulator cannot change a real pointer on its own -- only a host subscribed to
    /// <see cref="Terminal.PointerShapeChanged"/> can -- so a host that has not wired that event
    /// answers the support query with a yes it cannot fully honour. That is the tradeoff of the
    /// on-by-default: capability probes (ucs-detect and friends) see the protocol answered, which
    /// matches how the stock hosts ship, and a host that genuinely cannot change its pointer can
    /// switch the whole protocol off and the terminal goes silent, query included.
    /// </remarks>
    public bool PointerShapesEnabled { get; set; } = true;

    /// <summary>
    /// The answerback string sent in reply to ENQ (0x05). Empty, the default, sends nothing.
    /// </summary>
    /// <remarks>
    /// <para>xterm's <c>answerbackString</c>, also empty by default there. The reply is the string
    /// exactly as given, with no S8C1T conversion: it is a user-configured literal, not a report
    /// this terminal composes.</para>
    /// <para>A handler registered with <see cref="Terminal.RegisterExecuteHandler"/> for 0x05
    /// runs first, and one that consumes the control suppresses this reply.</para>
    /// </remarks>
    public string EnquiryResponse { get; set; } = string.Empty;

    /// <summary>
    /// The characters that end a word when a double-click selects one. Null, the default, keeps the
    /// built-in rule: letters, digits and <c>_</c> are word characters and everything else ends a word.
    /// </summary>
    /// <remarks>
    /// <para>Given a string, every character NOT in it is part of a word, so <c>.</c>, <c>-</c> and
    /// <c>/</c> join a path or a URL unless listed. This is Ghostty's <c>selection-word-chars</c>, whose
    /// default is <c>"\t '\"│`|:;,()[]{}&lt;&gt;$"</c>. Each code point counts on its own, so characters
    /// outside the Basic Multilingual Plane work; a sequence of several code points (an emoji with a
    /// modifier, say) cannot be one separator.</para>
    /// <para>A cell with no content (code point 0, as NUL is in Ghostty) is always a boundary. Blank
    /// cells hold a space rather than nothing, though, so a list without the space joins words across a
    /// gap. A cell is judged by its first code point.</para>
    /// <para>Read on every expansion, so a change applies to the next double-click.</para>
    /// </remarks>
    public string? WordSeparators { get; set; }

    /// <summary>
    /// How OSC colour queries (OSC 4, 5, 10, 11 and 12 with <c>?</c>) are answered.
    /// </summary>
    /// <remarks>
    /// <see cref="ColorReportFormat.SixteenBit"/>, the default, is xterm's
    /// <c>rgb:rrrr/gggg/bbbb</c> and what probing programs are written to read.
    /// <see cref="ColorReportFormat.EightBit"/> answers <c>rgb:rr/gg/bb</c>, and
    /// <see cref="ColorReportFormat.None"/> leaves queries unanswered, for a host that would rather
    /// not reveal its colours. Setting colours is unaffected by any of them.
    /// </remarks>
    public ColorReportFormat ColorReportFormat { get; set; } = ColorReportFormat.SixteenBit;

    /// <summary>
    /// Whether KAM (SM 2) actually locks the keyboard. Off by default.
    /// </summary>
    /// <remarks>
    /// <para>This gates the LOCK only. Mode 2 is always stored and DECRQM always reports it, as xterm
    /// does and esctest's <c>test_DECRQM_ANSI_KAM</c> expects; off, it is simply not acted on, so
    /// a program that locks the keyboard and then dies cannot leave the user unable to type.</para>
    /// <para>On, mode 2 sets <see cref="Terminal.KeyboardLocked"/>, and the terminal's own key and
    /// paste paths drop input until RM 2, RIS or DECSTR resets it. The option is read live: turning
    /// it off unlocks a keyboard that is locked, and turning it on while mode 2 is set locks it.
    /// Either raises <see cref="Terminal.KeyboardLockedChanged"/>, on the thread that set this.</para>
    /// </remarks>
    public bool KeyboardActionModeAllowed
    {
        get => _keyboardActionModeAllowed;
        set
        {
            if (value == _keyboardActionModeAllowed)
                return;

            _keyboardActionModeAllowed = value;
            KeyboardActionModeAllowedChanged?.Invoke(value);
        }
    }

    private bool _keyboardActionModeAllowed;

    /// <summary>
    /// Installed by <see cref="Terminal"/> on the snapshot it owns, so a flip while mode 2 is set
    /// raises <see cref="Terminal.KeyboardLockedChanged"/>. Not copied by the copy constructor, for
    /// the reason given on <see cref="ScrollbackChanged"/>.
    /// </summary>
    internal Action<bool>? KeyboardActionModeAllowedChanged;

    /// <summary>
    /// Budget for images held by client id but not currently on screen, in bytes. A floor: the
    /// terminal always holds at least three screens' worth of pixels, so a program that tiles a
    /// full-screen picture can keep a few screens of tiles to show again without resending them.
    /// </summary>
    /// <remarks>
    /// Kitty transmits a picture once and may show it later, so an image can be live with no cell
    /// referencing it. Cell references cannot account for those, and without a ceiling a program
    /// could transmit without ever placing and never be collected. Oldest goes first. Zero or less
    /// means no limit.
    /// </remarks>
    public long MaxImageRegistryBytes { get; set; } = 32L * 1024 * 1024;

    /// <summary>Maximum number of iTerm2 OSC 1337 user variables retained.</summary>
    public int MaxUserVariables { get; set; } = 128;

    /// <summary>Maximum decoded UTF-8 bytes retained for one iTerm2 user variable.</summary>
    public int MaxUserVariableBytes { get; set; } = 4096;

    /// <summary>
    /// Width of a character cell in pixels.
    /// </summary>
    /// <remarks>
    /// The terminal is headless and cannot measure a font, so a host that renders images should
    /// set this and <see cref="CellHeightPixels"/> from its own metrics -- in device pixels, not
    /// layout units. It decides how many columns an image of a given pixel width covers, and it is
    /// the answer given to a CSI 16 t query when the host does not handle that itself. The default
    /// is a plausible 10x20 so that images placed without a host configuring anything still land
    /// somewhere sensible.
    /// </remarks>
    public int CellWidthPixels { get; set; } = 10;

    /// <summary>
    /// Height of a character cell in pixels. See <see cref="CellWidthPixels"/>.
    /// </summary>
    public int CellHeightPixels { get; set; } = 20;

    /// <summary>
    /// Device pixels per logical point on the display the terminal renders to — 2.0 on a Retina
    /// display, 1.0 (the default) where pixels are points. Set by the host beside the cell pixel
    /// metrics; iTerm2's ReportCellSize divides by it, because that query speaks points.
    /// </summary>
    public double DisplayScale { get; set; } = 1.0;

    /// <summary>
    /// Largest Sixel image accepted, in pixels. Larger ones are discarded as they decode.
    /// </summary>
    /// <remarks>
    /// A Sixel payload declares no size until it has been drawn, so without a ceiling a hostile
    /// or simply broken process can make the terminal allocate until it dies. Four megapixels is
    /// comfortably larger than a full-screen image on a high-DPI display.
    /// </remarks>
    public int MaxSixelPixels { get; set; } = 4_000_000;

    /// <summary>
    /// Budget for image pixels held live in the buffer, in bytes.
    /// </summary>
    /// <remarks>
    /// Images normally look after themselves: one is freed when the last cell showing it is
    /// overwritten or scrolls out of the scrollback. This is the backstop for the case that
    /// defeats it -- a long scrollback full of pictures, all still referenced and all still in
    /// memory. Over budget, the oldest are dropped from the buffer.
    /// </remarks>
    public long MaxImageBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>
    /// Window options handling.
    /// </summary>
    public WindowOptions WindowOptions { get; set; } = new WindowOptions();

    /// <summary>
    /// Theme colors.
    /// </summary>
    /// <remarks>
    /// Live: assigning a theme re-seeds the palette of the terminal this options object belongs
    /// to. It was read once, to build that palette, and never again -- so an embedder following
    /// the OS light/dark setting assigned a new theme and watched nothing happen, even though
    /// <see cref="ColorPalette.ApplyTheme"/> existed for exactly that purpose and says so.
    ///
    /// Assignment, not mutation. Changing a property ON a theme object already assigned here is
    /// not observed, because the object is shared rather than copied; assign a new
    /// <see cref="ThemeOptions"/>, or call <see cref="ColorPalette.ApplyTheme"/> directly.
    ///
    /// Colours an application set through OSC 4/10/11/12 are re-seeded away, which is the point:
    /// a palette half in the old theme and half in the new one is not a theme.
    /// </remarks>
    public ThemeOptions Theme
    {
        get => _theme;
        set
        {
            if (ReferenceEquals(value, _theme))
                return;

            _theme = value;
            ThemeChanged?.Invoke(value);
        }
    }

    private ThemeOptions _theme = new ThemeOptions();

    /// <summary>
    /// Installed by <see cref="Terminal"/> on the snapshot it owns. Not copied by the copy
    /// constructor, for the reason given on <see cref="ScrollbackChanged"/>.
    /// </summary>
    internal Action<ThemeOptions>? ThemeChanged;

    /// <summary>
    /// The least contrast a foreground is allowed to have against the background behind it, as a
    /// WCAG ratio between 1 (no adjustment) and 21.
    /// </summary>
    /// <remarks>
    /// <para>A RENDERER option. This library stores it and never acts on it, because it has no
    /// renderer — a host that draws cells is the only thing that can enforce a contrast ratio, and
    /// the value reaches it through here.</para>
    /// <para>Said explicitly because the alternative is a setting that compiles, persists, round
    /// trips through the copy constructor and quietly does nothing. That is a worse failure than a
    /// missing property: nothing throws, nothing warns, and the option looks supported.</para>
    /// </remarks>
    public double MinimumContrastRatio { get; set; } = 1;

    /// <summary>
    /// Whether bold text is drawn in the BRIGHT half of the sixteen — palette index 0-7 becoming
    /// 8-15.
    /// </summary>
    /// <remarks>
    /// <para>A RENDERER option, with the same caveat as <see cref="MinimumContrastRatio"/>: stored
    /// here, applied by whoever draws. <see cref="XTerm.Common.ColorSnapshot.ResolveForeground"/>
    /// applies it.</para>
    /// <para>It selects a different palette ENTRY, which is what the name says and what xterm.js
    /// does. It does not mean "lighten the colour": a 24-bit colour a program named exactly has no
    /// bright counterpart to select and must come through unchanged, and so must a 256-palette index
    /// the user chose. A host that brightens channels arithmetically is not implementing this
    /// option, it is overriding the program.</para>
    /// <para>Only a colour whose <see cref="XTerm.Buffer.AttributeData.GetFgColorKind"/> is
    /// <see cref="XTerm.Common.ColorMode.Palette16"/> is brightened (SGR 30-37). SGR 38;5;1 names
    /// palette entry 1 as well, but its kind is <see cref="XTerm.Common.ColorMode.Palette256"/> and
    /// it comes through as entry 1, bold or not. <see cref="XTerm.Buffer.AttributeData.GetFgColorMode"/>
    /// reports 0 for both, so it cannot make this distinction.</para>
    /// </remarks>
    public bool DrawBoldTextInBrightColors { get; set; } = true;

    /// <summary>
    /// Custom key event handler.
    /// </summary>
    public Func<KeyEvent, bool>? CustomKeyEventHandler { get; set; }

    /// <summary>
    /// Default constructor.
    /// </summary>
    public TerminalOptions()
    {
    }

    /// <summary>
    /// Copy constructor for cloning.
    /// </summary>
    public TerminalOptions(TerminalOptions other)
    {
        Cols = other.Cols;
        Rows = other.Rows;
        Scrollback = other.Scrollback;
        CompactScrollback = other.CompactScrollback;
        TabStopWidth = other.TabStopWidth;
        BellSound = other.BellSound;
        BellVolume = other.BellVolume;
        BellStyle = other.BellStyle;
        CursorBlinkRate = other.CursorBlinkRate;
        CursorStyle = other.CursorStyle;
        CursorBlink = other.CursorBlink;
        FontFamily = other.FontFamily;
        FontSize = other.FontSize;
        FontWeight = other.FontWeight;
        FontWeightBold = other.FontWeightBold;
        LetterSpacing = other.LetterSpacing;
        LineHeight = other.LineHeight;
        Wraparound = other.Wraparound;
        LegacyGraphemeWidth = other.LegacyGraphemeWidth;
        ConvertEol = other.ConvertEol;
        TermName = other.TermName;
        FastScrollModifier = other.FastScrollModifier;
        ScrollSensitivity = other.ScrollSensitivity;
        AllowTransparency = other.AllowTransparency;
        MacOptionIsMeta = other.MacOptionIsMeta;
        RightClickSelectsWord = other.RightClickSelectsWord;
        RendererType = other.RendererType;
        SixelEnabled = other.SixelEnabled;
        KittyGraphicsEnabled = other.KittyGraphicsEnabled;
        ITerm2ImagesEnabled = other.ITerm2ImagesEnabled;
        KittyNotificationsEnabled = other.KittyNotificationsEnabled;
        ClipboardWriteEnabled = other.ClipboardWriteEnabled;
        ClipboardReadEnabled = other.ClipboardReadEnabled;
        ChecksumReportsEnabled = other.ChecksumReportsEnabled;
        AllowPasteControls = other.AllowPasteControls;
        MaxClipboardBytes = other.MaxClipboardBytes;
        KittyKeyboardEnabled = other.KittyKeyboardEnabled;
        PointerShapesEnabled = other.PointerShapesEnabled;
        EnquiryResponse = other.EnquiryResponse;
        WordSeparators = other.WordSeparators;
        ColorReportFormat = other.ColorReportFormat;
        KeyboardActionModeAllowed = other.KeyboardActionModeAllowed;
        MaxImageRegistryBytes = other.MaxImageRegistryBytes;
        MaxUserVariables = other.MaxUserVariables;
        MaxUserVariableBytes = other.MaxUserVariableBytes;
        CellWidthPixels = other.CellWidthPixels;
        CellHeightPixels = other.CellHeightPixels;
        DisplayScale = other.DisplayScale;
        MaxSixelPixels = other.MaxSixelPixels;
        MaxImageBytes = other.MaxImageBytes;
        // Public setters make null possible at runtime even though nullable annotations discourage
        // it. Preserve the constructor's former tolerance rather than throwing from inside Clone.
        WindowOptions = other.WindowOptions is null
            ? new WindowOptions()
            : new WindowOptions(other.WindowOptions);
        Theme = other.Theme is null ? new ThemeOptions() : new ThemeOptions(other.Theme);
        MinimumContrastRatio = other.MinimumContrastRatio;
        DrawBoldTextInBrightColors = other.DrawBoldTextInBrightColors;
        CustomKeyEventHandler = other.CustomKeyEventHandler;
    }

    /// <summary>
    /// Creates a copy of this TerminalOptions.
    /// </summary>
    public TerminalOptions Clone()
    {
        return new TerminalOptions(this);
    }

    /// <summary>
    /// Explicit interface implementation for ICloneable.
    /// </summary>
    object ICloneable.Clone()
    {
        return Clone();
    }
}

/// <summary>
/// Bell style options.
/// </summary>
public enum BellStyle
{
    None,
    Sound,
    Visual,
    Both
}

/// <summary>
/// Renderer type options.
/// </summary>
public enum RendererType
{
    Canvas,
    Dom,
    WebGL
}

/// <summary>
/// Window options for OSC commands.
/// </summary>
public class WindowOptions : ICloneable
{
    public bool GetWinPosition { get; set; } = false;
    public bool GetWinSizePixels { get; set; } = false;
    public bool GetWinSizeChars { get; set; } = false;
    public bool GetScreenSizePixels { get; set; } = false;
    public bool GetCellSizePixels { get; set; } = false;
    public bool GetIconTitle { get; set; } = false;
    public bool GetWinTitle { get; set; } = false;
    public bool GetWinState { get; set; } = false;
    public bool SetWinPosition { get; set; } = false;
    public bool SetWinSizePixels { get; set; } = false;
    public bool SetWinSizeChars { get; set; } = false;

    /// <summary>
    /// Whether output may change the number of rows with DECSLPP (CSI Ps t, Ps >= 24) or DECSNLS
    /// (CSI Ps * |). On by default, unlike the other window options, because these always worked;
    /// turn it off where the window alone decides the size of the grid.
    /// </summary>
    public bool SetWinLines { get; set; } = true;

    public bool RaiseWin { get; set; } = false;
    public bool LowerWin { get; set; } = false;
    public bool RefreshWin { get; set; } = false;
    public bool RestoreWin { get; set; } = false;
    public bool MaximizeWin { get; set; } = false;
    public bool MinimizeWin { get; set; } = false;
    public bool FullscreenWin { get; set; } = false;
    public bool RequestAttention { get; set; } = false;

    /// <summary>
    /// Default constructor.
    /// </summary>
    public WindowOptions()
    {
    }

    /// <summary>
    /// Copy constructor for cloning.
    /// </summary>
    public WindowOptions(WindowOptions other)
    {
        GetWinPosition = other.GetWinPosition;
        GetWinSizePixels = other.GetWinSizePixels;
        GetWinSizeChars = other.GetWinSizeChars;
        GetScreenSizePixels = other.GetScreenSizePixels;
        GetCellSizePixels = other.GetCellSizePixels;
        GetIconTitle = other.GetIconTitle;
        GetWinTitle = other.GetWinTitle;
        GetWinState = other.GetWinState;
        SetWinPosition = other.SetWinPosition;
        SetWinSizePixels = other.SetWinSizePixels;
        SetWinSizeChars = other.SetWinSizeChars;
        SetWinLines = other.SetWinLines;
        RaiseWin = other.RaiseWin;
        LowerWin = other.LowerWin;
        RefreshWin = other.RefreshWin;
        RestoreWin = other.RestoreWin;
        MaximizeWin = other.MaximizeWin;
        MinimizeWin = other.MinimizeWin;
        FullscreenWin = other.FullscreenWin;
        RequestAttention = other.RequestAttention;
    }

    /// <summary>
    /// Creates a copy of this WindowOptions.
    /// </summary>
    public WindowOptions Clone()
    {
        return new WindowOptions(this);
    }

    /// <summary>
    /// Explicit interface implementation for ICloneable.
    /// </summary>
    object ICloneable.Clone()
    {
        return Clone();
    }
}

/// <summary>
/// Theme color options.
/// </summary>
public class ThemeOptions : ICloneable
{
    public string? Foreground { get; set; }
    public string? Background { get; set; }
    public string? Cursor { get; set; }

    /// <summary>
    /// The colour bold text is drawn in when its foreground is the default, in any form
    /// <see cref="XTerm.Common.ColorSpec"/> parses. Unset (null, or a spec that does not parse)
    /// means bold text with the default foreground keeps the foreground colour, as before.
    /// </summary>
    /// <remarks>
    /// <para>Only the DEFAULT foreground is replaced. A bold cell a program coloured itself -- a
    /// palette index or 24-bit RGB -- keeps that colour; whether a palette index 0-7 moves to its
    /// bright counterpart is <see cref="TerminalOptions.DrawBoldTextInBrightColors"/>'s business,
    /// and that option is the equivalent of Ghostty's <c>bold-color = bright</c>.</para>
    /// <para>Setting this does NOT switch palette brightening on, unlike Ghostty, where giving
    /// <c>bold-color</c> a colour also brightens the other bold colours. The two stay independent
    /// here so that each setting means one thing: a host that wants Ghostty's behaviour leaves
    /// <see cref="TerminalOptions.DrawBoldTextInBrightColors"/> at its default of true, which is
    /// already that combination; a host that wants a bold colour without brightening can have it.</para>
    /// <para>A RENDERER colour: the library never draws it. It reaches hosts through
    /// <see cref="XTerm.Common.ColorSnapshot.Bold"/> and
    /// <see cref="XTerm.Common.ColorSnapshot.ResolveForeground"/>, and is what OSC 5;0 (xterm's
    /// <c>colorBD</c>) reports until a program sets that slot itself. Live in the same way as the
    /// rest of the theme: assign a new theme, or call <see cref="XTerm.Common.ColorPalette.ApplyTheme"/>.</para>
    /// </remarks>
    public string? Bold { get; set; }

    public string? CursorAccent { get; set; }
    public string? Selection { get; set; }
    public string? SelectionInactive { get; set; }

    // Standard colors (0-7)
    public string? Black { get; set; }
    public string? Red { get; set; }
    public string? Green { get; set; }
    public string? Yellow { get; set; }
    public string? Blue { get; set; }
    public string? Magenta { get; set; }
    public string? Cyan { get; set; }
    public string? White { get; set; }

    // Bright colors (8-15)
    public string? BrightBlack { get; set; }
    public string? BrightRed { get; set; }
    public string? BrightGreen { get; set; }
    public string? BrightYellow { get; set; }
    public string? BrightBlue { get; set; }
    public string? BrightMagenta { get; set; }
    public string? BrightCyan { get; set; }
    public string? BrightWhite { get; set; }

    /// <summary>
    /// Default constructor.
    /// </summary>
    public ThemeOptions()
    {
    }

    /// <summary>
    /// Copy constructor for cloning.
    /// </summary>
    public ThemeOptions(ThemeOptions other)
    {
        Foreground = other.Foreground;
        Background = other.Background;
        Cursor = other.Cursor;
        Bold = other.Bold;
        CursorAccent = other.CursorAccent;
        Selection = other.Selection;
        SelectionInactive = other.SelectionInactive;
        Black = other.Black;
        Red = other.Red;
        Green = other.Green;
        Yellow = other.Yellow;
        Blue = other.Blue;
        Magenta = other.Magenta;
        Cyan = other.Cyan;
        White = other.White;
        BrightBlack = other.BrightBlack;
        BrightRed = other.BrightRed;
        BrightGreen = other.BrightGreen;
        BrightYellow = other.BrightYellow;
        BrightBlue = other.BrightBlue;
        BrightMagenta = other.BrightMagenta;
        BrightCyan = other.BrightCyan;
        BrightWhite = other.BrightWhite;
    }

    /// <summary>
    /// Creates a copy of this ThemeOptions.
    /// </summary>
    public ThemeOptions Clone()
    {
        return new ThemeOptions(this);
    }

    /// <summary>
    /// Explicit interface implementation for ICloneable.
    /// </summary>
    object ICloneable.Clone()
    {
        return Clone();
    }
}

/// <summary>
/// Key event information.
/// </summary>
public class KeyEvent
{
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// The PHYSICAL key, named as a browser names ev.code ("KeyA", "Digit5", "Numpad7",
    /// "ShiftLeft"), independent of layout. The Kitty keyboard protocol needs it twice over:
    /// the base-layout key under a shifted or Option-composed character, and which of the two
    /// Shift keys was actually pressed. Empty when the host cannot say.
    /// </summary>
    public string Code { get; set; } = string.Empty;
    public bool CtrlKey { get; set; }
    public bool AltKey { get; set; }
    public bool ShiftKey { get; set; }
    public bool MetaKey { get; set; }
    public int KeyCode { get; set; }
}
