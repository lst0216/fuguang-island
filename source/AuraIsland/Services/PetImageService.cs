using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Media.Imaging;

namespace AuraIsland.Services;

/// <summary>
/// 小灵宠素材加载与用户自定义图片处理（抠图贴纸 / 圆徽章 / 圆角卡片）。
/// 处理结果只写入本机 data\pet\，绝不进入分享包。
/// </summary>
public static class PetImageService
{
    private static readonly ConcurrentDictionary<string, BitmapImage> Cache = new();

    public static readonly (string Key, string Name, string Emoji)[] BuiltInSpecies =
    {
        ("cat", "奶油橘猫", "🐱"),
        ("blue", "蓝色圆宝", "🐳"),
        ("shiba", "柴犬团子", "🐶"),
        ("bunny", "草莓垂耳兔", "🐰"),
        ("panda", "小熊猫", "🦝"),
        ("penguin", "企鹅嘟嘟", "🐧"),
    };

    public static string BuiltInPath(string species, string state)
    {
        string file = $"{species}_{state}.png";
        string p1 = Path.Combine(AppContext.BaseDirectory, "Assets", "Pets", file);
        if (File.Exists(p1)) return p1;
        string p2 = Path.Combine(AppPaths.Root, "Assets", "Pets", file);
        return p2;
    }

    public static BitmapImage? LoadFrozen(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return Cache.GetOrAdd(path, p =>
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(p, UriKind.Absolute);
                bmp.DecodePixelWidth = 384; // 舞台最大约 220px，384 解码足够清晰又省内存
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            });
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 处理用户选中的图片并输出 512x512 PNG 到 data\pet\，返回冻结的 BitmapImage 与保存路径。
    /// mode: sticker(边缘洪泛抠图+白描边) / badge(圆徽章) / card(圆角卡片)
    /// </summary>
    public static (BitmapImage? Image, string SavedPath, string Error) ProcessCustomImage(string sourcePath, string mode)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return (null, "", "找不到选中的图片文件");

            Directory.CreateDirectory(AppPaths.PetDir);
            using var srcImg = Image.FromFile(sourcePath);
            using var work = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
            work.SetResolution(96, 96);
            using (var g = Graphics.FromImage(work))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                if (mode == "badge")
                {
                    // 原图居中方形裁剪填满圆徽章，外圈白色高光圆环
                    int side = Math.Min(srcImg.Width, srcImg.Height);
                    int sx = (srcImg.Width - side) / 2, sy = (srcImg.Height - side) / 2;
                    using var clipPath = new GraphicsPath();
                    clipPath.AddEllipse(14, 14, 484, 484);
                    g.SetClip(clipPath);
                    g.DrawImage(srcImg, new System.Drawing.Rectangle(14, 14, 484, 484), sx, sy, side, side, GraphicsUnit.Pixel);
                    g.ResetClip();
                    using var ringPen = new Pen(System.Drawing.Color.FromArgb(245, 255, 255, 255), 11);
                    g.DrawEllipse(ringPen, 20, 20, 472, 472);
                    using var innerPen = new Pen(System.Drawing.Color.FromArgb(60, 120, 200, 255), 3);
                    g.DrawEllipse(innerPen, 32, 32, 448, 448);
                }
                else if (mode == "card")
                {
                    using var rr = RoundedRect(new System.Drawing.Rectangle(22, 22, 468, 468), 96);
                    g.SetClip(rr);
                    float scale = Math.Max(468f / srcImg.Width, 468f / srcImg.Height);
                    float dw = srcImg.Width * scale, dh = srcImg.Height * scale;
                    g.DrawImage(srcImg, new System.Drawing.RectangleF(256 - dw / 2, 256 - dh / 2, dw, dh));
                    g.ResetClip();
                    using var pen = new Pen(System.Drawing.Color.FromArgb(160, 255, 255, 255), 5);
                    g.DrawPath(pen, rr);
                }
                else
                {
                    // sticker：先把主体按比例缩放放进 432x432 安全框，再做背景洪泛抠图
                    float sc = Math.Min(432f / srcImg.Width, 432f / srcImg.Height);
                    float dw = srcImg.Width * sc, dh = srcImg.Height * sc;
                    using var layer = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
                    using (var lg = Graphics.FromImage(layer))
                    {
                        lg.Clear(System.Drawing.Color.Transparent);
                        lg.SmoothingMode = SmoothingMode.AntiAlias;
                        lg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        lg.DrawImage(srcImg, new System.Drawing.RectangleF(256 - dw / 2, 256 - dh / 2, dw, dh));
                    }
                    using var sticker = CutSticker(layer);
                    g.DrawImage(sticker, 0, 0);
                }
            }

            string saved = Path.Combine(AppPaths.PetDir, $"custom_{DateTime.Now:yyyyMMddHHmmss}_{mode}.png");
            work.Save(saved, ImageFormat.Png);
            var bmpResult = LoadFresh(saved);
            CleanupOldCustom(saved);
            return (bmpResult, saved, "");
        }
        catch (Exception ex)
        {
            return (null, "", "图片处理失败：" + ex.Message);
        }
    }

    private static BitmapImage? LoadFresh(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static BitmapImage? LoadRawFrozen(string path, bool bypassCache = false)
    {
        try
        {
            if (!File.Exists(path)) return null;
            if (!bypassCache) return LoadFrozen(path);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.DecodePixelWidth = 384;
            bmp.EndInit();
            bmp.Freeze();
            Cache[path] = bmp;
            return bmp;
        }
        catch { return null; }
    }

    private static void CleanupOldCustom(string keep)
    {
        try
        {
            foreach (var f in Directory.GetFiles(AppPaths.PetDir, "custom_2*.png"))
            {
                if (!string.Equals(f, keep, StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    private static GraphicsPath RoundedRect(System.Drawing.Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// 从四周边缘做 BFS 洪泛背景抠图（双重色距：到种子色 + 到相邻像素色），只对与画布边缘连通的背景像素置透明；
    /// 再用倒角距离场生成柔和白描边，得到高清「贴纸」效果。
    /// </summary>
    private static Bitmap CutSticker(Bitmap src)
    {
        const int W = 512, H = 512;
        var rect = new System.Drawing.Rectangle(0, 0, W, H);
        var data = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = data.Stride;
        var raw = new byte[H * stride];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, raw, 0, raw.Length);
        src.UnlockBits(data);

        var bg = new bool[W * H];
        var q = new Queue<int>(W * 4);
        var seedR = new int[W * H];
        var seedG = new int[W * H];
        var seedB = new int[W * H];

        void TryPush(int x, int y, int sr, int sg, int sb)
        {
            int idx = y * W + x;
            if (bg[idx]) return;
            int o = y * stride + x * 4;
            byte b = raw[o], g = raw[o + 1], r = raw[o + 2], a = raw[o + 3];
            bool alreadyClear = a < 18;
            if (alreadyClear) { bg[idx] = true; q.Enqueue(idx); return; }
            int dr = r - sr, dg = g - sg, db = b - sb;
            // 到种子距离 + 到传入相邻像素距离的双重限制，不越过描边
            if (dr * dr + dg * dg + db * db <= 50 * 50)
            {
                bg[idx] = true;
                seedR[idx] = sr; seedG[idx] = sg; seedB[idx] = sb;
                q.Enqueue(idx);
            }
        }

        for (int x = 0; x < W; x++)
        {
            PushSeedEdge(x, 0); PushSeedEdge(x, H - 1);
        }
        for (int y = 0; y < H; y++)
        {
            PushSeedEdge(0, y); PushSeedEdge(W - 1, y);
        }

        void PushSeedEdge(int x, int y)
        {
            int o = y * stride + x * 4;
            TryPushSeed(x, y, raw[o + 2], raw[o + 1], raw[o]);
        }

        void TryPushSeed(int x, int y, int r, int g, int b)
        {
            int idx = y * W + x;
            if (bg[idx]) return;
            TryPush(x, y, r, g, b);
        }

        while (q.Count > 0)
        {
            int cur = q.Dequeue();
            int cx = cur % W, cy = cur / W;
            int sr = seedR[cur], sg = seedG[cur], sb = seedB[cur];
            if (cx > 0) FloodStep(cx - 1, cy, cur, sr, sg, sb);
            if (cx < W - 1) FloodStep(cx + 1, cy, cur, sr, sg, sb);
            if (cy > 0) FloodStep(cx, cy - 1, cur, sr, sg, sb);
            if (cy < H - 1) FloodStep(cx, cy + 1, cur, sr, sg, sb);
        }

        void FloodStep(int x, int y, int parentIdx, int sr, int sg, int sb)
        {
            int idx = y * W + x;
            if (bg[idx]) return;
            int o = y * stride + x * 4;
            int b = raw[o], g = raw[o + 1], r = raw[o + 2], a = raw[o + 3];
            if (a < 18)
            {
                bg[idx] = true; seedR[idx] = sr; seedG[idx] = sg; seedB[idx] = sb; q.Enqueue(idx);
                return;
            }
            int d1r = r - sr, d1g = g - sg, d1b = b - sb;
            if (d1r * d1r + d1g * d1g + d1b * d1b > 54 * 54) return;
            // 相邻像素局部步长约束：一次跨不过明显的颜色台阶（角色描边/内部色块）
            int po = (parentIdx / W) * stride + (parentIdx % W) * 4;
            int pr = raw[po + 2], pg = raw[po + 1], pb = raw[po];
            int nr = r - pr, ng = g - pg, nb = b - pb;
            if (nr * nr + ng * ng + nb * nb > 34 * 34) return;
            bg[idx] = true; seedR[idx] = sr; seedG[idx] = sg; seedB[idx] = sb; q.Enqueue(idx);
        }

        // 两次传播局部色距约束（收紧 anti-alias 边缘过渡，避免白边锯齿）
        // 计算每个非背景像素到最近背景像素的距离（近似 chamfer，两次扫描）
        var dist = new float[W * H];
        for (int i = 0; i < dist.Length; i++) dist[i] = bg[i] ? 0f : 1e6f;
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (dist[i] == 0) continue;
                float best = dist[i];
                if (x > 0) best = Math.Min(best, dist[i - 1] + 1f);
                if (y > 0)
                {
                    best = Math.Min(best, dist[i - W] + 1f);
                    if (x > 0) best = Math.Min(best, dist[i - W - 1] + 1.414f);
                    if (x < W - 1) best = Math.Min(best, dist[i - W + 1] + 1.414f);
                }
                dist[i] = best;
            }
        }
        for (int y = H - 1; y >= 0; y--)
        {
            for (int x = W - 1; x >= 0; x--)
            {
                int i = y * W + x;
                if (dist[i] == 0) continue;
                float best = dist[i];
                if (x < W - 1) best = Math.Min(best, dist[i + 1] + 1f);
                if (y < H - 1)
                {
                    best = Math.Min(best, dist[i + W] + 1f);
                    if (x < W - 1) best = Math.Min(best, dist[i + W + 1] + 1.414f);
                    if (x > 0) best = Math.Min(best, dist[i + W - 1] + 1.414f);
                }
                dist[i] = best;
            }
        }

        using var dst = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        var outRect = new System.Drawing.Rectangle(0, 0, W, H);
        var outData = dst.LockBits(outRect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int ostride = outData.Stride;
        var output = new byte[H * ostride];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int idx = y * W + x;
                int o = y * ostride + x * 4;
                float d = dist[idx];
                if (!bg[idx])
                {
                    int s = y * stride + x * 4;
                    byte a = raw[s + 3];
                    if (d < 1.4f) a = (byte)(a * 0.88); // 极细边缘柔化
                    output[o] = raw[s]; output[o + 1] = raw[s + 1]; output[o + 2] = raw[s + 2]; output[o + 3] = a;
                }
                else
                {
                    // 贴纸白描边：外扩约 7px，边缘平滑过渡
                    float alpha = d <= 5.5f ? 255f : (d < 7.5f ? (7.5f - d) / 2f * 255f : 0f);
                    if (alpha > 0)
                    {
                        output[o] = 255; output[o + 1] = 255; output[o + 2] = 255; output[o + 3] = (byte)alpha;
                    }
                }
            }
        }
        System.Runtime.InteropServices.Marshal.Copy(output, 0, outData.Scan0, output.Length);
        dst.UnlockBits(outData);

        var ret = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(ret))
        {
            g.DrawImageUnscaled(dst, 0, 0);
        }
        return ret;
    }
}
