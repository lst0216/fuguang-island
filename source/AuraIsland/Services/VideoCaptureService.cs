using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;

namespace AuraIsland.Services;

/// <summary>
/// 浏览器视频小窗的画面抓取（GDI PrintWindow）：被遮挡但未最小化的浏览器仍能抓到实时画面；
/// 真正最小化后系统不再提供窗口画面（PrintWindow 返回空/纯色），此时返回 false 让上层保留最后一帧。
/// 只在 VideoMiniWindow / 岛内预览可见且媒体播放时调用；每次抓帧复用位图，把整窗裁剪到视频区域并缩放成小尺寸，控制 CPU。
/// </summary>
public sealed class VideoCaptureSession : IDisposable
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    /// <summary>
    /// 最小化窗口的 GetWindowRect 会变成 (-32000,-32000,199×34)，用 WINDOWPLACEMENT.rcNormalPosition 取回正常尺寸与位置，
    /// 这样 PrintWindow 仍能抓到最小化前最后一帧，视频小窗与岛内预览不会一最小化就黑屏。
    /// </summary>
    private static bool GetCaptureWindowRect(IntPtr hwnd, out RECT wr, out bool iconic)
    {
        iconic = IsIconic(hwnd);
        if (!iconic) return GetWindowRect(hwnd, out wr);
        wr = default;
        try
        {
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(hwnd, ref wp))
            {
                wr = wp.rcNormalPosition;
                return wr.Right - wr.Left >= 80 && wr.Bottom - wr.Top >= 80;
            }
        }
        catch { }
        return false;
    }

    private IntPtr _hwnd;
    private int _winW, _winH;
    private readonly WgcWindowCapture _wgc = new();
    private Bitmap? _shot;
    private Graphics? _shotG;
    private Bitmap? _frame;
    private Graphics? _frameG;
    private byte[] _buffer = Array.Empty<byte>();

    public int Width { get; private set; }
    public int Height { get; private set; }
    public byte[] Buffer => _buffer;
    public bool LastWasBlack { get; private set; }
    public bool LastWasBlank { get; private set; }
    public bool SourceMinimized { get; private set; }
    /// <summary>浏览器原为最小化，无法直接从主窗口抓帧（1.2.6 起由 BrowserPipRelay 接管后台画面，这里仅保留诊断标记）。</summary>
    public bool SourceBackgroundKept { get; private set; }
    /// <summary>旧版「后台续播保活」开关（已停用，保留字段兼容旧设置/旧调用；现在由浏览器原生画中画中继提供后台画面）。</summary>
    public bool AllowBackgroundKeepAlive { get; set; } = true;

    /// <summary>返回窗口客户区里居中的 16:9 默认视频区域（屏幕物理像素），用于 UIA 没识别出播放器区域时的兜底。</summary>
    public static Int32Rect? GetDefaultVideoRect(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return null;
            if (IsIconic(hwnd))
            {
                if (!GetCaptureWindowRect(hwnd, out var nwr, out _)) return null;
                int nww = nwr.Right - nwr.Left, nwh = nwr.Bottom - nwr.Top;
                double nw = nww * 0.94, nh = nw * 9.0 / 16.0;
                if (nh > nwh * 0.86) { nh = nwh * 0.86; nw = nh * 16.0 / 9.0; }
                int nx = nwr.Left + (int)Math.Round((nww - nw) / 2);
                int ny = nwr.Top + (int)Math.Round((nwh - nh) * 0.45);
                return new Int32Rect(nx, ny, (int)Math.Round(nw), (int)Math.Round(nh));
            }
            if (!GetClientRect(hwnd, out var cr)) return null;
            int cw = cr.Right - cr.Left, ch = cr.Bottom - cr.Top;
            if (cw < 160 || ch < 100) return null;
            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref pt)) return null;
            double w = cw * 0.94, h = w * 9.0 / 16.0;
            if (h > ch * 0.88) { h = ch * 0.88; w = h * 16.0 / 9.0; }
            int x = pt.X + (int)Math.Round((cw - w) / 2);
            int y = pt.Y + (int)Math.Round((ch - h) * 0.38);
            return new Int32Rect(x, y, (int)Math.Round(w), (int)Math.Round(h));
        }
        catch { return null; }
    }

    /// <summary>
    /// 抓取一帧到 Buffer（BGR32，Width×Height）。被遮挡但仍渲染的窗口可实时抓帧；
    /// 最小化窗口 PrintWindow 拿不到内容（只返回纯色），直接返回 false 由上层保留最后一帧 / 显示挂起占位。
    /// </summary>
    public bool Capture(IntPtr hwnd, Int32Rect? region, int outW, int outH)
    {
        SourceMinimized = false;
        SourceBackgroundKept = false;
        LastWasBlack = false;
        LastWasBlank = false;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        try { BackgroundKeepAlive.CheckForeground(); } catch { }
        if (!GetCaptureWindowRect(hwnd, out var wr, out bool iconic)) return false;
        if (iconic)
        {
            // Chromium 最小化后主窗口不再输出合成帧；1.2.6 起改由 BrowserPipRelay 用浏览器原生画中画在后台提供实时帧。
            // 这里直接返回失败，不再偷偷把浏览器窗口恢复/透明化，也不空等 WGC 超时（省 CPU、不干扰浏览器窗口）。
            SourceMinimized = true;
            return false;
        }
        int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
        if (ww < 80 || wh < 80) return false;
        outW = Math.Clamp(outW, 160, 960);
        outH = Math.Clamp(outH, 90, 540);
        // UIA 记录的视频区域可能来自窗口最大化时；窗口还原/缩放后旧坐标会越界，此时回退到按当前窗口计算的 16:9 默认区域
        if (region is { } rv && rv.Width > 30 && rv.Height > 30)
        {
            bool fits = rv.X >= wr.Left - 8 && rv.Y >= wr.Top - 8
                && rv.X + rv.Width <= wr.Right + 8 && rv.Y + rv.Height <= wr.Bottom + 8
                && rv.Width >= ww * 0.16 && rv.Height >= wh * 0.10;
            if (!fits) region = null;
        }

        // 1.2.6：优先用 Windows Graphics Capture 抓取 DWM 合成表面；被遮挡/切后台（未最小化）时仍能拿到硬件视频层实时画面。
        try
        {
            if (_wgc.TryCapture(hwnd, new Rectangle(wr.Left, wr.Top, ww, wh), region, outW, outH, out var wgcBuf) && wgcBuf.Length == outW * outH * 4)
            {
                Width = outW; Height = outH;
                _buffer = wgcBuf;
                if (!IsBlankFrame(_buffer, out bool wb, out bool wwht))
                {
                    LastWasBlack = wb; LastWasBlank = false;
                    return true;
                }
                LastWasBlack = wb; LastWasBlank = true;
                TryLogWgcBlank($"WGC 返回空白帧（宽={outW} 高={outH} 黑={wb}）");
                // WGC 黑/白空帧时继续走下面 GDI 兜底（如浏览器渲染异常，PrintWindow/屏幕抓取仍有机会拿到画面）
            }
            else
            {
                TryLogWgcBlank("WGC 未返回可用画面，尝试 GDI 兜底");
            }
        }
        catch (Exception ex) { TryLogWgcBlank("WGC 异常：" + ex.Message); }

        if (hwnd != _hwnd || ww != _winW || wh != _winH)
        {
            _hwnd = hwnd; _winW = ww; _winH = wh;
            _shotG?.Dispose(); _shot?.Dispose();
            _shot = new Bitmap(ww, wh, PixelFormat.Format32bppArgb);
            _shotG = Graphics.FromImage(_shot);
        }
        if (_frame == null || Width != outW || Height != outH)
        {
            _frameG?.Dispose(); _frame?.Dispose();
            Width = outW; Height = outH;
            _frame = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            _frameG = Graphics.FromImage(_frame);
            _buffer = new byte[outW * outH * 4];
        }
        if (_shot == null || _shotG == null || _frame == null || _frameG == null) return false;

        _shotG.CompositingMode = CompositingMode.SourceCopy;
        _shotG.Clear(Color.Black);
        bool captured = false;
        IntPtr hdc = _shotG.GetHdc();
        try { captured = PrintWindow(hwnd, hdc, 2); }
        catch { captured = false; }
        finally { _shotG.ReleaseHdc(hdc); }

        if (!captured)
        {
            // PrintWindow 失败且窗口在前台（非最小化）时，用屏幕抓取兜底
            if (!iconic && GetForegroundWindow() == hwnd)
            {
                try
                {
                    _shotG.CopyFromScreen(wr.Left, wr.Top, 0, 0, new System.Drawing.Size(ww, wh), CopyPixelOperation.SourceCopy);
                    captured = true;
                }
                catch { captured = false; }
            }
        }
        if (!captured) return false;

        // 计算裁剪区域（屏幕物理坐标 → 窗口相对坐标）
        Rectangle src;
        if (region is { } r && r.Width > 30 && r.Height > 30)
        {
            int sx = Math.Clamp(r.X - wr.Left, 0, ww - 1);
            int sy = Math.Clamp(r.Y - wr.Top, 0, wh - 1);
            int sw = Math.Clamp(r.Width, 1, ww - sx);
            int sh = Math.Clamp(r.Height, 1, wh - sy);
            src = new Rectangle(sx, sy, sw, sh);
        }
        else
        {
            var def = GetDefaultVideoRect(hwnd);
            if (def is { } d)
            {
                int sx = Math.Clamp(d.X - wr.Left, 0, ww - 1);
                int sy = Math.Clamp(d.Y - wr.Top, 0, wh - 1);
                int sw = Math.Clamp(d.Width, 1, ww - sx);
                int sh = Math.Clamp(d.Height, 1, wh - sy);
                src = new Rectangle(sx, sy, sw, sh);
            }
            else src = new Rectangle(0, 0, ww, wh);
        }
        if (src.Width < 40 || src.Height < 30) return false;

        _frameG.CompositingMode = CompositingMode.SourceCopy;
        _frameG.InterpolationMode = InterpolationMode.Bilinear;
        _frameG.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _frameG.SmoothingMode = SmoothingMode.None;
        _frameG.DrawImage(_shot, new Rectangle(0, 0, outW, outH), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);

        CopyFrameToBuffer();
        if (IsBlankFrame(_buffer, out bool mostlyBlack, out bool mostlyWhite))
        {
            // 硬件覆盖的视频层 PrintWindow 可能是黑帧/白帧；若窗口在前台，直接屏幕抓取兜底
            if (!iconic && GetForegroundWindow() == hwnd)
            {
                try
                {
                    _shotG.CopyFromScreen(wr.Left, wr.Top, 0, 0, new System.Drawing.Size(ww, wh), CopyPixelOperation.SourceCopy);
                    _frameG.DrawImage(_shot, new Rectangle(0, 0, outW, outH), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
                    CopyFrameToBuffer();
                    IsBlankFrame(_buffer, out mostlyBlack, out mostlyWhite);
                }
                catch { }
            }
            if (IsBlankFrame(_buffer, out mostlyBlack, out mostlyWhite))
            {
                LastWasBlack = mostlyBlack;
                LastWasBlank = true;
                return false; // 不要把纯白/纯黑/纯色空帧写进岛内缩略图（会变成一坨白块）
            }
        }
        return true;
    }

    private void CopyFrameToBuffer()
    {
        if (_frame == null) return;
        var data = _frame.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = Width * 4;
            if (data.Stride == rowBytes)
                Marshal.Copy(data.Scan0, _buffer, 0, rowBytes * Height);
            else
            {
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, _buffer, y * rowBytes, rowBytes);
            }
        }
        finally { _frame.UnlockBits(data); }
    }

    private static bool IsBlankFrame(byte[] buf, out bool mostlyBlack, out bool mostlyWhite)
    {
        // 抽样检查，避免每帧扫描全图；同时识别「全黑」「全白」「纯色」空帧
        mostlyBlack = false; mostlyWhite = false;
        int pixels = buf.Length / 4;
        if (pixels <= 0) { mostlyBlack = true; return true; }
        int step = Math.Max(1, pixels / 512);
        int n = 0, black = 0, white = 0;
        double sum = 0, sum2 = 0;
        for (int i = 0; i < pixels; i += step)
        {
            int o = i * 4;
            int b = buf[o], g = buf[o + 1], r = buf[o + 2];
            double lum = (r + g + b) / 3.0;
            sum += lum; sum2 += lum * lum; n++;
            if (r <= 5 && g <= 5 && b <= 5) black++;
            else if (r >= 246 && g >= 246 && b >= 246) white++;
        }
        if (n == 0) { mostlyBlack = true; return true; }
        double mean = sum / n;
        double std = Math.Sqrt(Math.Max(0, sum2 / n - mean * mean));
        mostlyBlack = black >= n * 0.78; // 被遮挡的 Chromium 视频层会被 PrintWindow 画成大片纯黑（仅弹幕/底栏可见），按空帧处理保留上一帧
        mostlyWhite = white >= n * 0.92 && std < 12;
        bool uniform = std < 3.0;
        return mostlyBlack || mostlyWhite || uniform;
    }

    private static long _lastBlankLogTicks;
    private static void TryLogWgcBlank(string msg)
    {
        if (Environment.TickCount64 - _lastBlankLogTicks < 2500) return;
        _lastBlankLogTicks = Environment.TickCount64;
        try { Log.Write("抓帧诊断：" + msg); } catch { }
    }

    public void ReleaseDynamicCapture()
    {
        try { _wgc.StopSession(); } catch { }
    }

    public void Dispose()
    {
        try { _wgc.Dispose(); } catch { }
        try { _frameG?.Dispose(); } catch { }
        try { _frame?.Dispose(); } catch { }
        try { _shotG?.Dispose(); } catch { }
        try { _shot?.Dispose(); } catch { }
        _frameG = null; _frame = null; _shotG = null; _shot = null;
        _hwnd = IntPtr.Zero; _winW = _winH = 0;
    }
}