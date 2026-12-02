using System.Runtime.InteropServices;
using SnowWindow.Platform;

namespace SnowWindow.Tests;

public class GrabHandleTests
{
    private static nint HighWord(int value) => (nint)((value & 0xFFFF) << 16);

    [Fact]
    public void A_missed_left_click_is_replayed_as_the_physical_left_button()
    {
        var input = GrabHandle.PassThroughFor(Native.WM_LBUTTONDOWN, 0, swappedButtons: false)!.Value;

        Assert.Equal(Native.MOUSEEVENTF_LEFTDOWN, input.DownFlags);
        Assert.Equal(Native.MOUSEEVENTF_LEFTUP, input.UpFlags);
        Assert.Equal(Native.VK_LBUTTON, input.PhysicalVk);
    }

    [Fact]
    public void With_swapped_buttons_left_and_right_are_replayed_on_the_other_physical_button()
    {
        var left = GrabHandle.PassThroughFor(Native.WM_LBUTTONDOWN, 0, swappedButtons: true)!.Value;
        var right = GrabHandle.PassThroughFor(Native.WM_RBUTTONDOWN, 0, swappedButtons: true)!.Value;

        Assert.Equal(Native.MOUSEEVENTF_RIGHTDOWN, left.DownFlags);
        Assert.Equal(Native.VK_RBUTTON, left.PhysicalVk);
        Assert.Equal(Native.MOUSEEVENTF_LEFTDOWN, right.DownFlags);
        Assert.Equal(Native.VK_LBUTTON, right.PhysicalVk);
    }

    [Fact]
    public void Right_middle_and_x_buttons_go_to_the_window_below()
    {
        Assert.Equal(Native.MOUSEEVENTF_RIGHTDOWN, GrabHandle.PassThroughFor(Native.WM_RBUTTONDOWN, 0, false)!.Value.DownFlags);
        Assert.Equal(Native.VK_MBUTTON, GrabHandle.PassThroughFor(Native.WM_MBUTTONDOWN, 0, false)!.Value.PhysicalVk);

        var back = GrabHandle.PassThroughFor(Native.WM_XBUTTONDOWN, HighWord(Native.XBUTTON1), false)!.Value;
        Assert.Equal(Native.MOUSEEVENTF_XDOWN, back.DownFlags);
        Assert.Equal((uint)Native.XBUTTON1, back.Data);
        Assert.Equal(Native.VK_XBUTTON1, back.PhysicalVk);
        Assert.Equal(Native.VK_XBUTTON2, GrabHandle.PassThroughFor(Native.WM_XBUTTONDOWN, HighWord(Native.XBUTTON2), false)!.Value.PhysicalVk);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(-240)]
    public void The_wheel_is_replayed_with_the_same_signed_delta(int delta)
    {
        var wheel = GrabHandle.PassThroughFor(Native.WM_MOUSEWHEEL, HighWord(delta), false)!.Value;

        Assert.Equal(Native.MOUSEEVENTF_WHEEL, wheel.DownFlags);
        Assert.Equal(0u, wheel.UpFlags);
        Assert.Equal(0, wheel.PhysicalVk);
        Assert.Equal(delta, unchecked((int)wheel.Data));
        Assert.Equal(Native.MOUSEEVENTF_HWHEEL, GrabHandle.PassThroughFor(Native.WM_MOUSEHWHEEL, HighWord(delta), false)!.Value.DownFlags);
    }

    [Fact]
    public void The_input_struct_has_the_size_SendInput_expects()
    {
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<Native.INPUT>());
    }

    [Fact]
    public void Other_messages_are_not_replayed()
    {
        Assert.Null(GrabHandle.PassThroughFor(Native.WM_LBUTTONUP, 0, false));
        Assert.Null(GrabHandle.PassThroughFor(Native.WM_XBUTTONDOWN, HighWord(7), false));
    }
}
