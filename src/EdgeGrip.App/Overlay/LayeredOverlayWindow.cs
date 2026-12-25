using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using EdgeGrip.Core;

namespace EdgeGrip.App.Overlay;

/// <summary>
/// Native borderless topmost layered window rendered via UpdateLayeredWindow (per-pixel premultiplied ARGB).
/// Never activates or steals focus from the foreground window, and sets native Windows resize cursors via WM_SETCURSOR.
/// </summary>
internal sealed class LayeredOverlayWindow : NativeWindow, IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int WM_SETCURSOR = 0x0020;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_LBUTTONDOWN = 0x0201;

    private const int MA_NOACTIVATE = 3;
    private const int HTTRANSPARENT = -1;

    private const int SW_HIDE = 0;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private static readonly nint HWND_TOPMOST = new(-1);

    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x00000002;

    private const int IDC_ARROW = 32512;
    private const int IDC_SIZENWSE = 32642;
    private const int IDC_SIZENESW = 32643;
    private const int IDC_SIZEWE = 32644;
    private const int IDC_SIZENS = 32645;

    private readonly bool _isClickThrough;
    private bool _isVisible;
    private bool _isDisposed;

    public bool IsVisible => _isVisible;

    public ResizeEdge CursorEdge { get; set; } = ResizeEdge.None;

    public event Action<PointI>? LeftButtonDown;

    public LayeredOverlayWindow(bool isClickThrough)
    {
        _isClickThrough = isClickThrough;

        var cp = new CreateParams
        {
            Caption = string.Empty,
            Style = WS_POPUP,
            ExStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED
                      | (isClickThrough ? WS_EX_TRANSPARENT : 0),
            X = 0,
            Y = 0,
            Width = 1,
            Height = 1
        };

        CreateHandle(cp);
    }

    /// <summary>
    /// Renders a premultiplied 32bpp ARGB bitmap onto the layered window at the given screen coordinates
    /// and ensures it is visible without activating. All temporary GDI handles are deterministically released.
    /// </summary>
    public void RenderBitmap(Bitmap premultipliedArgbBitmap, int screenX, int screenY, byte masterAlpha = 255)
    {
        if (_isDisposed || Handle == IntPtr.Zero)
            return;

        if (premultipliedArgbBitmap.PixelFormat != PixelFormat.Format32bppPArgb)
        {
            throw new ArgumentException("LayeredOverlayWindow requires Format32bppPArgb bitmap.", nameof(premultipliedArgbBitmap));
        }

        nint screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return;

        nint memDc = IntPtr.Zero;
        nint hBitmap = IntPtr.Zero;
        nint oldBitmap = IntPtr.Zero;

        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                return;

            hBitmap = premultipliedArgbBitmap.GetHbitmap(Color.FromArgb(0));
            if (hBitmap == IntPtr.Zero)
                return;

            oldBitmap = SelectObject(memDc, hBitmap);

            var size = new SIZE(premultipliedArgbBitmap.Width, premultipliedArgbBitmap.Height);
            var pointSource = new POINT(0, 0);
            var topPos = new POINT(screenX, screenY);
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = masterAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };

            UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        if (!_isVisible)
        {
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            _isVisible = true;
        }
    }

    /// <summary>
    /// Ultra-fast synchronous same-thread hide (~0.02ms, zero GDI allocation).
    /// Called directly inside WH_MOUSE_LL for first-try wheel/right/middle click pass-through.
    /// </summary>
    public void HideImmediate()
    {
        if (!_isDisposed && Handle != IntPtr.Zero && _isVisible)
        {
            ShowWindow(Handle, SW_HIDE);
            _isVisible = false;
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = new nint(MA_NOACTIVATE);
                return;

            case WM_NCHITTEST:
                if (_isClickThrough)
                {
                    m.Result = new nint(HTTRANSPARENT);
                    return;
                }
                break;

            case WM_SETCURSOR:
                if (!_isClickThrough)
                {
                    int cursorId = GetCursorResourceId(CursorEdge);
                    nint hCursor = LoadCursor(IntPtr.Zero, new nint(cursorId));
                    if (hCursor != IntPtr.Zero)
                    {
                        SetCursor(hCursor);
                    }
                    m.Result = new nint(1);
                    return;
                }
                break;

            case WM_LBUTTONDOWN:
                if (!_isClickThrough)
                {
                    if (GetCursorPos(out var pt))
                    {
                        LeftButtonDown?.Invoke(new PointI(pt.X, pt.Y));
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                break;
        }

        base.WndProc(ref m);
    }

    private static int GetCursorResourceId(ResizeEdge edge) => edge switch
    {
        ResizeEdge.Left or ResizeEdge.Right => IDC_SIZEWE,
        ResizeEdge.Top or ResizeEdge.Bottom => IDC_SIZENS,
        ResizeEdge.TopLeft or ResizeEdge.BottomRight => IDC_SIZENWSE,
        ResizeEdge.TopRight or ResizeEdge.BottomLeft => IDC_SIZENESW,
        _ => IDC_ARROW
    };

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        _isVisible = false;

        if (Handle != IntPtr.Zero)
        {
            DestroyHandle();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;

        public POINT(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int CX;
        public int CY;

        public SIZE(int cx, int cy)
        {
            CX = cx;
            CY = cy;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        nint hwnd,
        nint hdcDst,
        ref POINT pptDst,
        ref SIZE psize,
        nint hdcSrc,
        ref POINT pptSrc,
        int crKey,
        ref BLENDFUNCTION pblend,
        uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint hDC, nint hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint LoadCursor(nint hInstance, nint lpCursorName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);
}
