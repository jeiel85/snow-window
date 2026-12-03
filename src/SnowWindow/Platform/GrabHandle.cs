using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SnowWindow.Platform;

/// <summary>
/// 커서 아래 눈덩이에만 겹쳐 두는 작은 원형 창. 눈 오버레이는 마우스를 모두 통과시키므로,
/// 눈덩이를 잡을 수 있게 그 원 안에서만 클릭을 받는다. 원 밖은 창 영역(SetWindowRgn)이 아니어서
/// 클릭이 아래 창으로 그대로 간다.
/// 눌러도 활성 창이 바뀌지 않고(WS_EX_NOACTIVATE), 누른 채 끄는 동안 마우스를 붙잡아(SetCapture)
/// 아래 창이 끌기 입력을 받지 않는다. 알파 1/255라 눈에 보이지 않는다.
/// 눈덩이를 잡지 못한 왼쪽 클릭(눈덩이가 막 비켜났을 때)과 오른쪽·가운데·X 단추, 휠은 창을 숨기고
/// 같은 입력을 다시 보내(SendInput) 아래 창이 받게 한다.
/// 만든 스레드(엔진 스레드)에서만 쓴다. 한 번에 하나만 둔다.
/// </summary>
internal sealed class GrabHandle : IDisposable
{
    private const string ClassName = "SnowWindow.GrabHandle";

    // 네이티브 쪽이 들고 있는 콜백이므로 수집되지 않게 정적으로 붙잡아 둔다.
    private static readonly Native.WndProc Proc = WndProc;
    private static bool s_registered;
    private static GrabHandle? s_instance;

    private readonly nint _hwnd;
    private readonly Func<bool> _onPress;
    private readonly Action _onRelease;
    private int _x;
    private int _y;
    private int _size;
    private bool _shown;
    private int _passedVk; // 아래 창으로 넘긴 단추(물리 VK). 그 단추를 놓을 때까지 창을 다시 띄우지 않는다.

    /// <param name="onPress">왼쪽 버튼을 눌렀을 때. true를 돌려주면 놓을 때까지 마우스를 붙잡는다.</param>
    /// <param name="onRelease">버튼을 놓았거나 붙잡기가 풀렸을 때.</param>
    public GrabHandle(Func<bool> onPress, Action onRelease)
    {
        if (s_instance != null)
        {
            throw new InvalidOperationException("눈덩이 잡기 창은 하나만 만들 수 있습니다.");
        }

        EnsureRegistered();
        const long exStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        _hwnd = Native.CreateWindowExW(
            (uint)exStyle, ClassName, "Snow Window", Native.WS_POPUP,
            0, 0, 1, 1, 0, 0, Native.GetModuleHandleW(null), 0);
        if (_hwnd == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "눈덩이 잡기 창을 만들지 못했습니다.");
        }

        // 알파가 0이면 클릭도 통과하므로 1로 둔다(흰 바탕을 1/255로 겹쳐 그려 눈덩이 위에서 보이지 않는다).
        Native.SetLayeredWindowAttributes(_hwnd, 0, 1, Native.LWA_ALPHA);
        _onPress = onPress;
        _onRelease = onRelease;
        s_instance = this;
    }

    /// <summary>눈덩이를 잡고 있는 중(버튼을 누른 채).</summary>
    public bool Holding { get; private set; }

    /// <summary>(cx, cy) 중심, radius 반지름의 원 위에 둔다.</summary>
    public void ShowOver(float cx, float cy, float radius)
    {
        int size = Math.Max(6, (int)MathF.Ceiling(radius * 2f));
        int x = (int)MathF.Round(cx - size * 0.5f);
        int y = (int)MathF.Round(cy - size * 0.5f);
        if (_shown && x == _x && y == _y && size == _size)
        {
            return;
        }

        if (size != _size)
        {
            nint region = Native.CreateEllipticRgn(0, 0, size, size);
            if (region != 0 && Native.SetWindowRgn(_hwnd, region, true) == 0)
            {
                Native.DeleteObject(region);
            }

            _size = size;
        }

        uint flags = Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | (_shown ? 0 : Native.SWP_SHOWWINDOW);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, size, size, flags);
        _x = x;
        _y = y;
        _shown = true;
    }

    /// <summary>
    /// 아래 창으로 넘긴 단추를 아직 누르고 있다. 그동안 창을 다시 띄우면 단추를 놓는 입력이
    /// 이 창으로 와서 아래 창은 누르기만 받고 놓기를 받지 못하므로, 호출자는 이때 창을 숨겨 둔다.
    /// </summary>
    public bool PassingThrough
    {
        get
        {
            if (_passedVk != 0 && (Native.GetAsyncKeyState(_passedVk) & 0x8000) == 0)
            {
                _passedVk = 0;
            }

            return _passedVk != 0;
        }
    }

    public void Hide()
    {
        if (_shown && !Holding)
        {
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            _shown = false;
        }
    }

    /// <summary>잡고 있으면 놓는다(onRelease가 불린다).</summary>
    public void Cancel()
    {
        if (Holding)
        {
            Native.ReleaseCapture();
        }
    }

    public void Dispose()
    {
        Cancel();
        Native.DestroyWindow(_hwnd);
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private nint Handle(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE:
                return Native.MA_NOACTIVATE;

            case Native.WM_LBUTTONDOWN:
                if (Holding)
                {
                    return 0;
                }

                if (_onPress())
                {
                    Holding = true;
                    Native.SetCapture(_hwnd);
                }
                else
                {
                    PassThrough(msg, wParam, lParam); // 창이 따라가기 전에 눈덩이가 비켜났다
                }

                return 0;

            case Native.WM_RBUTTONDOWN:
            case Native.WM_MBUTTONDOWN:
            case Native.WM_XBUTTONDOWN:
            case Native.WM_MOUSEWHEEL:
            case Native.WM_MOUSEHWHEEL:
                if (!Holding)
                {
                    PassThrough(msg, wParam, lParam);
                }

                return msg == Native.WM_XBUTTONDOWN ? 1 : 0; // WM_XBUTTONDOWN은 처리했으면 TRUE

            case Native.WM_LBUTTONUP:
                if (Holding)
                {
                    Native.ReleaseCapture(); // → WM_CAPTURECHANGED
                }

                return 0;

            case Native.WM_CAPTURECHANGED:
                if (Holding)
                {
                    Holding = false;
                    _onRelease();
                }

                return 0;
        }

        return Native.DefWindowProcW(_hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// 창을 숨기고 같은 입력을 다시 보내 아래 창이 받게 한다. 메시지는 프레임마다 한 번 꺼내므로 그사이 커서가
    /// 움직였을 수 있다. 그때는 누른 자리로 커서를 옮겨 입력을 보내고 지금 자리로 되돌린다(한 번의 SendInput이라
    /// 사용자 입력이 끼어들지 않는다).
    /// </summary>
    private void PassThrough(uint msg, nint wParam, nint lParam)
    {
        bool swapped = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0;
        if (PassThroughFor(msg, wParam, swapped) is not { } input)
        {
            return;
        }

        var (px, py, isScreen) = MessagePoint(msg, lParam);
        var pressed = new Native.POINT { X = px, Y = py };
        if (!isScreen && !Native.ClientToScreen(_hwnd, ref pressed))
        {
            pressed = new Native.POINT { X = _x + px, Y = _y + py }; // 테두리 없는 팝업이라 창 위치가 곧 클라이언트 원점
        }

        if (_shown)
        {
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            _shown = false;
        }

        // 이 메시지를 늦게 꺼냈다면 단추를 이미 놓았을 수 있다. 그때는 놓기까지 보내 아래 창에 단추가 눌린 채로 남지 않게 한다.
        bool stillDown = input.PhysicalVk != 0 && (Native.GetAsyncKeyState(input.PhysicalVk) & 0x8000) != 0;
        bool moved = Native.GetCursorPos(out var now) && (now.X != pressed.X || now.Y != pressed.Y);
        var screen = new VirtualScreen(
            Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

        var inputs = new List<Native.INPUT>(4);
        if (moved)
        {
            inputs.Add(MoveTo(pressed.X, pressed.Y, screen));
        }

        inputs.Add(MouseInput(input.DownFlags, input.Data));
        if (!stillDown && input.UpFlags != 0)
        {
            inputs.Add(MouseInput(input.UpFlags, input.Data));
        }

        if (moved)
        {
            inputs.Add(MoveTo(now.X, now.Y, screen)); // 단추를 누르고 있으면 아래 창에는 누른 자리에서 끈 것으로 보인다
        }

        var array = inputs.ToArray();
        if (Native.SendInput((uint)array.Length, array, Marshal.SizeOf<Native.INPUT>()) == 0)
        {
            SnowWindow.App.Log.Warn($"눈덩이 위 입력을 아래 창으로 넘기지 못했습니다 (메시지 0x{msg:X4}, 오류 {Marshal.GetLastPInvokeError()})");
        }

        _passedVk = stillDown ? input.PhysicalVk : 0;
    }

    private static Native.INPUT MoveTo(int x, int y, VirtualScreen screen)
    {
        var (dx, dy) = ToAbsolute(x, y, screen);
        return new Native.INPUT
        {
            type = Native.INPUT_MOUSE,
            mi = new Native.MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                dwFlags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK,
            },
        };
    }

    /// <summary>가상 데스크톱(모든 모니터를 덮는 사각형). Per-Monitor V2라 물리 픽셀이다.</summary>
    internal readonly record struct VirtualScreen(int Left, int Top, int Width, int Height);

    /// <summary>
    /// 마우스 메시지의 lParam 좌표. 단추 메시지는 클라이언트 좌표, 휠 메시지는 화면 좌표다(<paramref name="IsScreen"/>).
    /// 왼쪽·위 모니터에서는 음수일 수 있어 부호 있는 16비트로 읽는다.
    /// </summary>
    internal static (int X, int Y, bool IsScreen) MessagePoint(uint msg, nint lParam)
    {
        int x = (short)((long)lParam & 0xFFFF);
        int y = (short)(((long)lParam >> 16) & 0xFFFF);
        return (x, y, msg is Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL);
    }

    /// <summary>
    /// 화면 좌표(물리 픽셀)를 MOUSEEVENTF_VIRTUALDESK 절대 좌표(0~65535)로 바꾼다.
    /// 시스템은 절대 좌표 n을 left + n × width / 65536(내림)으로 되돌리므로, 올림으로 나눠야 정확히 그 픽셀로 간다.
    /// </summary>
    internal static (int Dx, int Dy) ToAbsolute(int x, int y, VirtualScreen screen)
    {
        static int Axis(int value, int origin, int size)
        {
            if (size <= 0)
            {
                return 0;
            }

            long k = Math.Clamp((long)value - origin, 0, size - 1);
            return (int)Math.Min(65535, (k * 65536 + size - 1) / size);
        }

        return (Axis(x, screen.Left, screen.Width), Axis(y, screen.Top, screen.Height));
    }

    private static Native.INPUT MouseInput(uint flags, uint data) => new()
    {
        type = Native.INPUT_MOUSE,
        mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = data },
    };

    /// <summary>아래 창으로 다시 보낼 입력. SendInput은 물리 단추 기준이라 버튼 바꾸기 설정이면 왼쪽·오른쪽을 바꿔 보낸다.</summary>
    /// <param name="PhysicalVk">누르는 단추의 물리 VK. 휠이면 0.</param>
    /// <param name="UpFlags">단추를 놓는 입력. 휠이면 0.</param>
    internal readonly record struct ReplayInput(uint DownFlags, uint UpFlags, uint Data, int PhysicalVk);

    internal static ReplayInput? PassThroughFor(uint msg, nint wParam, bool swappedButtons)
    {
        var physicalLeft = new ReplayInput(Native.MOUSEEVENTF_LEFTDOWN, Native.MOUSEEVENTF_LEFTUP, 0, Native.VK_LBUTTON);
        var physicalRight = new ReplayInput(Native.MOUSEEVENTF_RIGHTDOWN, Native.MOUSEEVENTF_RIGHTUP, 0, Native.VK_RBUTTON);
        int high = (short)((long)wParam >> 16); // HIWORD: 휠 회전량(부호 있음) 또는 X 단추 번호
        return msg switch
        {
            Native.WM_LBUTTONDOWN => swappedButtons ? physicalRight : physicalLeft,
            Native.WM_RBUTTONDOWN => swappedButtons ? physicalLeft : physicalRight,
            Native.WM_MBUTTONDOWN => new ReplayInput(Native.MOUSEEVENTF_MIDDLEDOWN, Native.MOUSEEVENTF_MIDDLEUP, 0, Native.VK_MBUTTON),
            Native.WM_XBUTTONDOWN when high is Native.XBUTTON1 or Native.XBUTTON2 => new ReplayInput(
                Native.MOUSEEVENTF_XDOWN, Native.MOUSEEVENTF_XUP, (uint)high,
                high == Native.XBUTTON1 ? Native.VK_XBUTTON1 : Native.VK_XBUTTON2),
            Native.WM_MOUSEWHEEL => new ReplayInput(Native.MOUSEEVENTF_WHEEL, 0, unchecked((uint)high), 0),
            Native.WM_MOUSEHWHEEL => new ReplayInput(Native.MOUSEEVENTF_HWHEEL, 0, unchecked((uint)high), 0),
            _ => null,
        };
    }

    private static void EnsureRegistered()
    {
        if (s_registered)
        {
            return;
        }

        nint name = Marshal.StringToHGlobalUni(ClassName); // 클래스가 살아 있는 동안 유지(프로세스 수명)
        var wc = new Native.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = Native.GetModuleHandleW(null),
            hCursor = Native.LoadCursorW(0, Native.IDC_HAND), // 눈덩이 위에서는 손 모양: 잡을 수 있다는 표시
            hbrBackground = Native.GetStockObject(Native.WHITE_BRUSH),
            lpszClassName = name,
        };
        if (Native.RegisterClassExW(ref wc) == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "눈덩이 잡기 창 클래스를 등록하지 못했습니다.");
        }

        s_registered = true;
    }

    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = s_instance;
        return self != null && self._hwnd == hwnd
            ? self.Handle(msg, wParam, lParam)
            : Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
