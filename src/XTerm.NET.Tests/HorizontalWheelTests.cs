using XTerm.Input;
using XTerm.Options;

namespace XTerm.Tests;

/// <summary>
/// Horizontal wheel reports: X11 buttons 6 (left) and 7 (right), reported as 66 and 67, alongside
/// the vertical wheel's 64 and 65. Windows Terminal sends 0x42 for left and 0x43 for right.
/// </summary>
public class HorizontalWheelTests
{
    private const char Esc = (char)0x1b;

    private static Terminal Tracking(string modes)
    {
        var terminal = new Terminal(new TerminalOptions { Cols = 80, Rows = 24 });
        terminal.Write(modes);
        return terminal;
    }

    private static string Wheel(Terminal terminal, MouseButton button, KeyModifiers modifiers = KeyModifiers.None)
    {
        var eventType = button switch
        {
            MouseButton.WheelUp => MouseEventType.WheelUp,
            MouseButton.WheelDown => MouseEventType.WheelDown,
            MouseButton.WheelLeft => MouseEventType.WheelLeft,
            _ => MouseEventType.WheelRight,
        };
        return terminal.GenerateMouseEvent(button, 5, 10, eventType, modifiers);
    }

    [Theory]
    [InlineData(MouseButton.WheelLeft, 66)]
    [InlineData(MouseButton.WheelRight, 67)]
    [InlineData(MouseButton.WheelUp, 64)]
    [InlineData(MouseButton.WheelDown, 65)]
    public void SGR_reports_each_wheel_direction_by_its_button_code(MouseButton button, int code)
    {
        var terminal = Tracking($"{Esc}[?1000h{Esc}[?1006h");
        Assert.Equal($"{Esc}[<{code};6;11M", Wheel(terminal, button));
    }

    [Theory]
    [InlineData(KeyModifiers.Shift, 70)]
    [InlineData(KeyModifiers.Alt, 74)]
    [InlineData(KeyModifiers.Control, 82)]
    public void SGR_horizontal_reports_carry_modifiers(KeyModifiers modifiers, int code)
    {
        var terminal = Tracking($"{Esc}[?1000h{Esc}[?1006h");
        Assert.Equal($"{Esc}[<{code};6;11M", Wheel(terminal, MouseButton.WheelLeft, modifiers));
    }

    [Theory]
    [InlineData(MouseButton.WheelLeft, 'b')]   // 32 + 66
    [InlineData(MouseButton.WheelRight, 'c')]  // 32 + 67
    public void Legacy_encoding_offsets_the_button_by_32(MouseButton button, char cb)
    {
        var terminal = Tracking($"{Esc}[?1000h");
        Assert.Equal($"{Esc}[M{cb}&+", Wheel(terminal, button));
    }

    [Fact]
    public void UTF8_encoding_carries_the_same_button_byte()
    {
        var terminal = Tracking($"{Esc}[?1000h{Esc}[?1005h");
        Assert.Equal($"{Esc}[Mc&+", Wheel(terminal, MouseButton.WheelRight));
    }

    [Fact]
    public void URXVT_encoding_reports_the_offset_button_in_decimal()
    {
        var terminal = Tracking($"{Esc}[?1000h{Esc}[?1015h");
        Assert.Equal($"{Esc}[98;6;11M", Wheel(terminal, MouseButton.WheelLeft));
    }

    [Fact]
    public void SGR_pixels_reports_the_pixel_position()
    {
        var terminal = Tracking($"{Esc}[?1000h{Esc}[?1016h");
        var report = terminal.GenerateMouseEvent(MouseButton.WheelRight, 5, 10, 40, 90, MouseEventType.WheelRight);
        Assert.Equal($"{Esc}[<67;41;91M", report);
    }

    [Theory]
    [InlineData("1000")]
    [InlineData("1002")]
    [InlineData("1003")]
    public void Every_tracking_mode_that_reports_the_wheel_reports_it_horizontally_too(string mode)
    {
        var terminal = Tracking($"{Esc}[?{mode}h{Esc}[?1006h");
        Assert.Equal($"{Esc}[<66;6;11M", Wheel(terminal, MouseButton.WheelLeft));
        Assert.Equal($"{Esc}[<67;6;11M", Wheel(terminal, MouseButton.WheelRight));
    }

    [Theory]
    [InlineData("")]          // no tracking
    [InlineData("?9h")]       // X10: presses only
    public void Nothing_is_reported_where_the_vertical_wheel_is_not_either(string mode)
    {
        var terminal = Tracking(mode.Length == 0 ? "" : $"{Esc}[{mode}");
        Assert.Equal("", Wheel(terminal, MouseButton.WheelLeft));
        Assert.Equal("", Wheel(terminal, MouseButton.WheelUp));
    }
}
