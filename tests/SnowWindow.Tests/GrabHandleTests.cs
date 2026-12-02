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

    private static nint Point(int x, int y) => (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    [Fact]
    public void Button_messages_carry_client_coordinates_and_wheel_messages_screen_coordinates()
    {
        Assert.Equal((12, 30, false), GrabHandle.MessagePoint(Native.WM_LBUTTONDOWN, Point(12, 30)));
        Assert.Equal((5, 7, false), GrabHandle.MessagePoint(Native.WM_XBUTTONDOWN, Point(5, 7)));
        Assert.Equal((-1500, -40, true), GrabHandle.MessagePoint(Native.WM_MOUSEWHEEL, Point(-1500, -40))); // 왼쪽·위 모니터
        Assert.Equal((2500, 900, true), GrabHandle.MessagePoint(Native.WM_MOUSEHWHEEL, Point(2500, 900)));
    }

    public static TheoryData<int, int, int, int> Desktops => new()
    {
        { 0, 0, 1920, 1080 },        // 모니터 하나
        { -1920, 0, 3840, 1080 },    // 주 모니터 왼쪽에 하나 더
        { -2560, -360, 6400, 1440 }, // 배율이 다른 모니터 둘, 위로 어긋남
        { 0, 0, 7680, 2160 },
    };

    [Theory]
    [MemberData(nameof(Desktops))]
    public void Absolute_coordinates_land_on_the_exact_pixel(int left, int top, int width, int height)
    {
        var screen = new GrabHandle.VirtualScreen(left, top, width, height);
        for (int i = 0; i < width; i += 7)
        {
            int x = left + i;
            int y = top + i % height;
            var (dx, dy) = GrabHandle.ToAbsolute(x, y, screen);

            Assert.InRange(dx, 0, 65535);
            Assert.InRange(dy, 0, 65535);
            // 시스템이 절대 좌표를 되돌리는 방식: left + n × width / 65536 (내림)
            Assert.Equal(x, left + (int)((long)dx * width >> 16));
            Assert.Equal(y, top + (int)((long)dy * height >> 16));
        }

        var (lastX, lastY) = GrabHandle.ToAbsolute(left + width - 1, top + height - 1, screen);
        Assert.Equal(left + width - 1, left + (int)((long)lastX * width >> 16));
        Assert.Equal(top + height - 1, top + (int)((long)lastY * height >> 16));
    }

    [Fact]
    public void Points_outside_the_desktop_are_clamped_to_its_edge()
    {
        var screen = new GrabHandle.VirtualScreen(-1920, 0, 3840, 1080);

        Assert.Equal((0, 0), GrabHandle.ToAbsolute(-5000, -10, screen));
        var (dx, dy) = GrabHandle.ToAbsolute(9000, 5000, screen);
        Assert.Equal(1919, -1920 + (int)((long)dx * 3840 >> 16));
        Assert.Equal(1079, (int)((long)dy * 1080 >> 16));
    }

    [Fact]
    public void Other_messages_are_not_replayed()
    {
        Assert.Null(GrabHandle.PassThroughFor(Native.WM_LBUTTONUP, 0, false));
        Assert.Null(GrabHandle.PassThroughFor(Native.WM_XBUTTONDOWN, HighWord(7), false));
    }
}
