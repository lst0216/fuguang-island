using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AuraIsland.Services;

/// <summary>
/// Windows Graphics Capture（WGC）窗口抓帧：
/// 相比 GDI PrintWindow，WGC 走 DWM 合成表面，被其它窗口遮挡、切到后台（未最小化）时也能拿到 Chromium 硬件视频层的实时画面；
/// 仅在外部按需请求时取一帧，帧率由上层控制，不做连续录屏，不抓声音、不上传。
/// </summary>
public sealed class WgcWindowCapture : IDisposable
{
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr hstring, ref Guid iid, out IntPtr factory);

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr result);
        [PreserveSig] int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
    }

    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    private IDirect3DDevice? _device;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private IntPtr _hwnd;
    private int _frameW, _frameH;
    private bool _started;
    private bool _closed;
    private int _missCount;

    private readonly object _gate = new();
    private Direct3D11CaptureFrame? _latest;
    private long _latestSeq;
    private AutoResetEvent? _frameSignal;

    private byte[] _raw = Array.Empty<byte>();
    private Bitmap? _frame;
    private Graphics? _frameG;
    private long _lastRequestTicks;
    private long _lastFrameTicks;

    public bool IsReady => _started && _item != null;
    public bool LastFrameWasFresh { get; private set; }
    public string LastError { get; private set; } = "";
    public int CaptureWidth => _frameW;
    public int CaptureHeight => _frameH;

    private void LogOnce(string msg)
    {
        if (LastError == msg) return;
        LastError = msg;
        try { Log.Write("WGC 抓帧：" + msg); } catch { }
    }

    private bool EnsureDevice()
    {
        if (_device != null) return true;
        try
        {
            // BGRA_SUPPORT = 0x20；硬件设备失败时尝试 WARP 软件设备
            int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out var d3d, out _, out _);
            if (hr != 0 || d3d == IntPtr.Zero)
                hr = D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, out _, out _);
            if (hr != 0 || d3d == IntPtr.Zero) { LogOnce("D3D11CreateDevice 失败 hr=" + hr); return false; }
            var iidDxgi = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.QueryInterface(d3d, ref iidDxgi, out var dxgi);
            hr = CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable);
            try { Marshal.Release(dxgi); } catch { }
            try { Marshal.Release(d3d); } catch { }
            if (hr != 0 || inspectable == IntPtr.Zero) { LogOnce("CreateDirect3D11Device 失败 hr=" + hr); return false; }
            _device = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            return true;
        }
        catch (Exception ex) { LogOnce("创建设备异常: " + ex.Message); return false; }
    }

    private GraphicsCaptureItem? CreateItem(IntPtr hwnd)
    {
        try
        {
            Guid iidInterop = typeof(IGraphicsCaptureItemInterop).GUID;
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            int hr = WindowsCreateString(className, className.Length, out var hstr);
            if (hr != 0) { LogOnce("WindowsCreateString 失败 hr=" + hr); return null; }
            try
            {
                hr = RoGetActivationFactory(hstr, ref iidInterop, out var fac);
                if (hr != 0 || fac == IntPtr.Zero) { LogOnce("RoGetActivationFactory 失败 hr=" + hr); return null; }
                try
                {
                    var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(fac);
                    Guid iidItem = IidGraphicsCaptureItem;
                    hr = interop.CreateForWindow(hwnd, ref iidItem, out var itemPtr);
                    if (hr != 0 || itemPtr == IntPtr.Zero) { LogOnce("CreateForWindow 失败 hr=" + hr); return null; }
                    return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
                }
                finally { try { Marshal.Release(fac); } catch { } }
            }
            finally { WindowsDeleteString(hstr); }
        }
        catch (Exception ex) { LogOnce("创建捕获项异常: " + ex.Message); return null; }
    }

    private bool EnsureStarted(IntPtr hwnd)
    {
        if (_started && _hwnd == hwnd && _item != null) return true;
        StopSession();
        if (hwnd == IntPtr.Zero) return false;
        if (!EnsureDevice()) return false;
        _hwnd = hwnd;
        _closed = false;
        try
        {
            _item = CreateItem(hwnd);
            if (_item == null) return false;
            _item.Closed += (_, _) => { _closed = true; };
            int w = Math.Max(2, _item.Size.Width);
            int h = Math.Max(2, _item.Size.Height);
            _frameW = w; _frameH = h;
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _item.Size);
            _frameSignal = new AutoResetEvent(false);
            _pool.FrameArrived += OnFrameArrived;
            _session = _pool.CreateCaptureSession(_item);
            _session.IsCursorCaptureEnabled = false;
            _session.StartCapture();
            _started = true;
            LogOnce("已启用 WGC 实时抓帧（" + w + "×" + h + "，hwnd=" + hwnd + "）");
            return true;
        }
        catch (Exception ex)
        {
            LogOnce("启动捕获失败: " + ex.Message);
            StopSession();
            return false;
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            var fr = sender.TryGetNextFrame();
            if (fr == null) return;
            lock (_gate)
            {
                _latest?.Dispose();
                _latest = fr;
                _latestSeq++;
            }
            _frameSignal?.Set();
        }
        catch { }
    }

    /// <summary>窗口最小化/关闭后 WGC 不再出帧：释放会话，下次有效窗口时重新创建。</summary>
    public void StopSession()
    {
        _started = false;
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null; _pool = null; _item = null;
        lock (_gate) { try { _latest?.Dispose(); } catch { } _latest = null; }
        try { _frameSignal?.Dispose(); } catch { }
        _frameSignal = null;
        _hwnd = IntPtr.Zero;
    }

    /// <summary>
    /// 请求抓一帧并裁剪到 region（屏幕物理像素），输出 BGR32（BGRA 字节序）到 buffer。
    /// 返回 false 表示未拿到新帧（最小化/窗口关闭/超时），上层保留上一帧或显示占位，绝不显示白屏。
    /// </summary>
    public bool TryCapture(IntPtr hwnd, Rectangle windowRect, Int32Rect? region, int outW, int outH, out byte[] buffer)
    {
        buffer = Array.Empty<byte>();
        LastFrameWasFresh = false;
        if (hwnd == IntPtr.Zero) return false;
        if (!EnsureStarted(hwnd)) return false;
        if (_closed) { LogOnce("WGC 捕获项已关闭，将重建会话"); StopSession(); return false; }
        // 画中画/小窗被抓帧期间会被拖动或缩放：捕获项尺寸变了就重建帧池，避免旧帧池尺寸与新帧不一致
        try
        {
            if (_item != null)
            {
                var curSize = _item.Size;
                if (curSize.Width > 0 && curSize.Height > 0 && (curSize.Width != _frameW || curSize.Height != _frameH))
                {
                    StopSession();
                    if (!EnsureStarted(hwnd)) return false;
                }
            }
        }
        catch { }

        // 触发一次新的合成帧：WGC 最小化后不会再有 FrameArrived，超时后快速返回
        _frameSignal?.WaitOne(280);
        Direct3D11CaptureFrame? fr = null;
        lock (_gate)
        {
            if (_latest != null)
            {
                fr = _latest;
                _latest = null;
            }
        }
        if (fr == null)
        {
            // 用最近一次已丢弃的帧不行（已 Dispose），没新帧直接失败
            _missCount++;
            if (_missCount == 6) LogOnce($"等待新帧超时（{_item?.Size.Width}×{_item?.Size.Height}，hwnd={_hwnd}，窗口可能被最小化/隐藏）");
            return false;
        }
        _missCount = 0;
        try
        {
            if (_item == null) return false;
            var size = _item.Size;
            if (size.Width <= 0 || size.Height <= 0) { LogOnce($"捕获项尺寸为空（{size.Width}×{size.Height}）"); return false; }
            int fw = size.Width, fh = size.Height;
            int need = fw * fh * 4;
            // 注意：DataReader.ReadBytes(byte[]) 会读取整个数组长度；_raw 必须恰好等于当前帧字节数，
            // 否则从 1600×850 的主窗口切到 452×295 的画中画窗口时会因旧数组过大抛 ArgumentOutOfRangeException
            if (_raw.Length != need) _raw = new byte[need];

            using var sb = SoftwareBitmap.CreateCopyFromSurfaceAsync(fr.Surface).AsTask().GetAwaiter().GetResult();
            if (sb.PixelWidth != fw || sb.PixelHeight != fh) { fw = sb.PixelWidth; fh = sb.PixelHeight; need = fw * fh * 4; if (_raw.Length != need) _raw = new byte[need]; }
            var wb = new Windows.Storage.Streams.Buffer((uint)need);
            sb.CopyToBuffer(wb);
            using (var dr = DataReader.FromBuffer(wb)) dr.ReadBytes(_raw);

            // 计算裁剪区域（region 是屏幕物理像素，windowRect 是窗口屏幕物理像素 → 映射到捕获帧像素）
            double sxScale = (double)fw / Math.Max(1, windowRect.Width);
            double syScale = (double)fh / Math.Max(1, windowRect.Height);
            Rectangle src;
            if (region is { } r && r.Width > 30 && r.Height > 30)
            {
                int rx = (int)Math.Round((r.X - windowRect.X) * sxScale);
                int ry = (int)Math.Round((r.Y - windowRect.Y) * syScale);
                int rw = (int)Math.Round(r.Width * sxScale);
                int rh = (int)Math.Round(r.Height * syScale);
                int sx = Math.Clamp(rx, 0, fw - 1);
                int sy = Math.Clamp(ry, 0, fh - 1);
                src = new Rectangle(sx, sy, Math.Clamp(rw, 1, fw - sx), Math.Clamp(rh, 1, fh - sy));
            }
            else
            {
                // 默认取窗口中间 16:9 区域（与 GDI 兜底一致）
                double rw = fw * 0.94, rh = rw * 9.0 / 16.0;
                if (rh > fh * 0.88) { rh = fh * 0.88; rw = rh * 16.0 / 9.0; }
                int sx = (int)Math.Round((fw - rw) / 2);
                int sy = (int)Math.Round((fh - rh) * 0.38);
                src = new Rectangle(Math.Clamp(sx, 0, fw - 1), Math.Clamp(sy, 0, fh - 1), Math.Max(1, (int)Math.Round(rw)), Math.Max(1, (int)Math.Round(rh)));
                src.Width = Math.Min(src.Width, fw - src.X);
                src.Height = Math.Min(src.Height, fh - src.Y);
            }
            if (src.Width < 40 || src.Height < 30) { LogOnce($"裁剪区域过小（帧 {fw}×{fh}，窗口 {windowRect}，区域 {region}，裁剪 {src}）"); return false; }

            if (_frame == null || _frame.Width != outW || _frame.Height != outH)
            {
                _frameG?.Dispose(); _frame?.Dispose();
                _frame = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
                _frameG = Graphics.FromImage(_frame);
            }
            if (_frame == null || _frameG == null) return false;

            var handle = GCHandle.Alloc(_raw, GCHandleType.Pinned);
            try
            {
                using var full = new Bitmap(fw, fh, fw * 4, PixelFormat.Format32bppArgb, handle.AddrOfPinnedObject());
                _frameG.CompositingMode = CompositingMode.SourceCopy;
                _frameG.InterpolationMode = InterpolationMode.Bilinear;
                _frameG.PixelOffsetMode = PixelOffsetMode.HighQuality;
                _frameG.DrawImage(full, new Rectangle(0, 0, outW, outH), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            finally { handle.Free(); }

            buffer = new byte[outW * outH * 4];
            var data = _frame.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = outW * 4;
                if (data.Stride == rowBytes) Marshal.Copy(data.Scan0, buffer, 0, rowBytes * outH);
                else
                {
                    for (int y = 0; y < outH; y++)
                        Marshal.Copy(data.Scan0 + y * data.Stride, buffer, y * rowBytes, rowBytes);
                }
            }
            finally { _frame.UnlockBits(data); }
            LastFrameWasFresh = true;
            _lastFrameTicks = Environment.TickCount64;
            return true;
        }
        catch (Exception ex)
        {
            LogOnce("取帧异常: " + ex.GetType().Name + " " + ex.Message.Replace('\n', ' ').Replace('\r', ' ') + " @ " + (ex.StackTrace ?? "").Split('\n')[0].Trim());
            return false;
        }
        finally
        {
            try { fr.Dispose(); } catch { }
        }
    }

    /// <summary>记录调用活跃时间，供空闲自动停用（由上层按需调用）。</summary>
    public void Touch() => _lastRequestTicks = Environment.TickCount64;

    public bool IsIdle => _started && _lastRequestTicks > 0 && Environment.TickCount64 - _lastRequestTicks > 6000;

    public void Dispose()
    {
        StopSession();
        try { _frameG?.Dispose(); } catch { }
        try { _frame?.Dispose(); } catch { }
        _frameG = null; _frame = null;
    }
}