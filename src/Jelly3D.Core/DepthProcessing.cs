using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jelly3D
{
    public enum ModelState { Checking, Missing, Downloading, Loading, Ready, Error }

    /// <summary>
    /// 深度估算器抽象。Windows 桌面版使用 ONNX Runtime + DirectML (GPU 优先)，
    /// 输出 0..255 的相对深度（越大越近），行顺序 = 从上到下。
    /// </summary>
    public interface IDepthEstimator : IDisposable
    {
        ModelState State { get; }
        string DeviceName { get; }
        float DownloadProgress { get; }
        string Error { get; }
        event Action StateChanged;

        Task InitializeAsync(CancellationToken ct = default);
        Task<DepthMap> EstimateAsync(DecodedImage image, CancellationToken ct, bool urgent);

        Func<bool> Paused { get; set; }
        int Speed { get; set; }
    }

    /// <summary>8 位灰度深度图，行顺序从上到下。</summary>
    public sealed class DepthMap
    {
        public int Width, Height;
        public byte[] Pixels;
        public DepthMap(int w, int h, byte[] px) { Width = w; Height = h; Pixels = px; }
    }

    /// <summary>
    /// 深度后处理：1%–99% 拉伸 + 直方图均衡（对比度），再做两次盒式模糊（柔化）。
    /// 纯 C#，后台线程运行。算法与网页版 / VR 版完全一致。
    /// </summary>
    public static class DepthProcessing
    {
        public static byte[] FromFloats(float[] src)
        {
            float mn = float.MaxValue, mx = float.MinValue;
            foreach (var v in src) { if (v < mn) mn = v; if (v > mx) mx = v; }
            float k = mx > mn ? 255f / (mx - mn) : 0f;
            var dst = new byte[src.Length];
            for (int i = 0; i < src.Length; i++)
                dst[i] = (byte)Math.Clamp((int)MathF.Round((src[i] - mn) * k), 0, 255);
            return dst;
        }

        public static Task<DepthMap> ProcessAsync(DepthMap raw, float contrast, float blur, CancellationToken ct = default) =>
            Task.Run(() => Process(raw, contrast, blur), ct);

        public static DepthMap Process(DepthMap raw, float contrast, float blur)
        {
            int w = raw.Width, h = raw.Height, n = w * h;
            var src = raw.Pixels;
            var hist = new int[256];
            for (int i = 0; i < n; i++) hist[src[i]]++;
            var cdf = new float[256];
            long acc = 0;
            for (int v = 0; v < 256; v++) { acc += hist[v]; cdf[v] = acc / (float)n; }
            int lo = 0, hi = 255;
            while (lo < 255 && cdf[lo] < 0.01f) lo++;
            while (hi > 0 && cdf[hi] > 0.99f) hi--;
            if (hi <= lo) { lo = 0; hi = 255; }
            var lut = new float[256];
            for (int v = 0; v < 256; v++)
            {
                float s = Math.Clamp((v - lo) / (float)(hi - lo), 0f, 1f);
                lut[v] = s * (1f - contrast) + cdf[v] * contrast;
            }
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = lut[src[i]];
            int r = (int)MathF.Round(blur * Math.Max(w, h) / 1000f * 1.2f);
            if (r > 0) { a = BoxBlur(a, w, h, r); a = BoxBlur(a, w, h, r); }
            var outPx = new byte[n];
            for (int i = 0; i < n; i++)
                outPx[i] = (byte)Math.Clamp((int)MathF.Round(a[i] * 255f), 0, 255);
            return new DepthMap(w, h, outPx);
        }

        static float[] BoxBlur(float[] src, int w, int h, int r)
        {
            var tmp = new float[w * h];
            var dst = new float[w * h];
            float d = 2 * r + 1;
            for (int y = 0; y < h; y++)
            {
                int o = y * w; float s = 0;
                for (int k = -r; k <= r; k++) s += src[o + Math.Clamp(k, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[o + x] = s / d;
                    s += src[o + Math.Min(w - 1, x + r + 1)] - src[o + Math.Max(0, x - r)];
                }
            }
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int k = -r; k <= r; k++) s += tmp[Math.Clamp(k, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = s / d;
                    s += tmp[Math.Min(h - 1, y + r + 1) * w + x] - tmp[Math.Max(0, y - r) * w + x];
                }
            }
            return dst;
        }

        /// <summary>从已解码的 RGBA 图片取红色通道作为自定义深度图。</summary>
        public static DepthMap FromDecodedImage(DecodedImage img)
        {
            int w = img.Width, h = img.Height;
            var bytes = new byte[w * h];
            var src = img.Rgba;
            for (int i = 0; i < w * h; i++) bytes[i] = src[i * 4];
            return new DepthMap(w, h, bytes);
        }
    }
}
