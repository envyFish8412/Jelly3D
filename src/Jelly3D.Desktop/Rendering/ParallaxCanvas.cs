using System;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Jelly3D.Desktop.Rendering
{
    /// <summary>
    /// 参考 ImageGlass 10 的 SkiaSharp Custom Draw 架构：
    /// 直接在 Avalonia 的 GPU 管线里执行 SkSL 视差着色器，无 Airspace 遮挡、无缩放闪烁、天然逐像素透明。
    /// </summary>
    public sealed class ParallaxCanvas : Control
    {
        static readonly SKImage FlatDepth = ParallaxShader.CreateFlatDepth();

        // GPU 显存纹理缓存：每张图只上传一次显存，避免每帧从内存重复拷贝导致掉帧
        readonly GpuTextureCache _gpuCache = new();

        public SKImage ColorImage { get; set; }
        public SKImage DepthImage { get; set; }
        public Vector2 Offset { get; set; }
        public float FocusPlane { get; set; } = 0.5f;
        public float Zoom { get; set; }
        public float Pad { get; set; } = 0.02f;
        public bool Invert { get; set; }
        public bool ShowDepth { get; set; }
        public float JellyQ { get; set; }
        public bool FitAspect { get; set; }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var img = ColorImage;
            if (img == null || Bounds.Width < 2 || Bounds.Height < 2) return;

            Rect dst = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (FitAspect)
            {
                double imgAspect = img.Width / (double)img.Height;
                double boxAspect = Bounds.Width / Bounds.Height;
                if (imgAspect > boxAspect)
                {
                    double h = Bounds.Width / imgAspect;
                    dst = new Rect(0, (Bounds.Height - h) * 0.5, Bounds.Width, h);
                }
                else
                {
                    double w = Bounds.Height * imgAspect;
                    dst = new Rect((Bounds.Width - w) * 0.5, 0, w, Bounds.Height);
                }
            }

            double dpiScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            var fullBounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            context.Custom(new ParallaxDrawOp(
                fullBounds, dst, dpiScale, img, DepthImage ?? FlatDepth, _gpuCache,
                Offset, FocusPlane, Zoom, Pad, Invert ? 1f : 0f, ShowDepth ? 1f : 0f, JellyQ));
        }

        sealed class GpuTextureCache
        {
            SKImage _srcColor, _gpuColor, _mipColor;
            int _mipW, _mipH;
            SKImage _srcDepth, _gpuDepth;
            bool _loggedBackend;

            public (SKImage color, SKImage depth) Resolve(GRContext gr, SKImage color, SKImage depth, int targetPhysW, int targetPhysH)
            {
                if (gr == null)
                {
                    if (!_loggedBackend) { _loggedBackend = true; AppLog.Info("Skia 渲染后端：CPU 软件光栅化"); }
                    return (color, depth);
                }

                if (!ReferenceEquals(_srcColor, color))
                {
                    _mipColor?.Dispose(); _mipColor = null; _mipW = _mipH = 0;
                    _gpuColor?.Dispose();
                    _srcColor = color;
                    _gpuColor = color?.ToTextureImage(gr) ?? color;
                }
                if (!ReferenceEquals(_srcDepth, depth))
                {
                    _gpuDepth?.Dispose();
                    _srcDepth = depth;
                    // 把 518x518 深度图用双三次滤波平滑放大到 1024x1024 再上传显存，消除大屏视差边缘阶梯锯齿
                    if (depth != null && depth.Width > 1 && depth.Width < 1024)
                        _gpuDepth = BuildFilteredMip(gr, depth, 1024, 1024) ?? depth.ToTextureImage(gr) ?? depth;
                    else
                        _gpuDepth = depth?.ToTextureImage(gr) ?? depth;
                }
                if (!_loggedBackend && _gpuColor != null)
                {
                    _loggedBackend = true;
                    AppLog.Info($"Skia 渲染后端：GPU 硬件加速 (GRContext), ColorTextureBacked={_gpuColor.IsTextureBacked}, DepthTextureBacked={_gpuDepth?.IsTextureBacked}");
                }

                // 当原图明显大于当前显示物理尺寸时，在 GPU 上用 High 质量（含 Mipmap/双三次滤波）预生成匹配尺寸的纹理，
                // 彻底消除缩小时的高频摩尔纹/斑点（等价于 Unity tex2Dgrad 的硬件 Mipmap 效果）
                var activeColor = _gpuColor ?? color;
                if (activeColor != null && targetPhysW >= 32 && targetPhysH >= 32 &&
                    (activeColor.Width > targetPhysW * 1.25 || activeColor.Height > targetPhysH * 1.25))
                {
                    // 目标尺寸留 15% 余量给视差裁剪，按 64px 阶梯量化避免缩放窗口时频繁重建
                    int wantW = Math.Min(activeColor.Width, ((int)(targetPhysW * 1.15) + 63) & ~63);
                    int wantH = Math.Min(activeColor.Height, ((int)(targetPhysH * 1.15) + 63) & ~63);
                    if (_mipColor == null || Math.Abs(wantW - _mipW) > 64 || Math.Abs(wantH - _mipH) > 64)
                    {
                        _mipColor?.Dispose();
                        // 用 CPU 源图 _srcColor 做高质量降采样，再上传到显存
                        _mipColor = BuildFilteredMip(gr, _srcColor ?? activeColor, wantW, wantH);
                        _mipW = wantW;
                        _mipH = wantH;
                    }
                    if (_mipColor != null) activeColor = _mipColor;
                }
                else if (_mipColor != null)
                {
                    _mipColor.Dispose();
                    _mipColor = null;
                    _mipW = _mipH = 0;
                }

                return (activeColor, _gpuDepth ?? depth);
            }

            static SKImage BuildFilteredMip(GRContext gr, SKImage src, int w, int h)
            {
                try
                {
                    // 在独立的栅格 SKSurface 上做 High 质量（双三次/Mipmap）缩图，避免在 Avalonia Lease 中切换 GPU RenderTarget 导致画面丢失
                    var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using var surface = SKSurface.Create(info);
                    if (surface == null) return null;
                    var c = surface.Canvas;
                    c.Clear(SKColors.Transparent);
                    using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                    c.DrawImage(src, new SKRect(0, 0, w, h), paint);
                    using var cpuSnap = surface.Snapshot();
                    return cpuSnap?.ToTextureImage(gr) ?? surface.Snapshot();
                }
                catch { return null; }
            }
        }

        sealed class ParallaxDrawOp : ICustomDrawOperation
        {
            readonly Rect _dst;
            readonly double _dpiScale;
            readonly SKImage _img, _depth;
            readonly GpuTextureCache _gpuCache;
            readonly Vector2 _off;
            readonly float _focus, _zoom, _pad, _inv, _show, _q;

            public Rect Bounds { get; }

            public ParallaxDrawOp(Rect bounds, Rect dst, double dpiScale, SKImage img, SKImage depth, GpuTextureCache gpuCache,
                Vector2 off, float focus, float zoom, float pad, float inv, float show, float q)
            {
                Bounds = bounds;
                _dst = dst;
                _dpiScale = dpiScale;
                _img = img;
                _depth = depth;
                _gpuCache = gpuCache;
                _off = off;
                _focus = focus;
                _zoom = zoom;
                _pad = pad;
                _inv = inv;
                _show = show;
                _q = q;
            }

            public void Dispose() { }
            public bool HitTest(Point p) => Bounds.Contains(p);
            public bool Equals(ICustomDrawOperation other) => false;

            public void Render(ImmediateDrawingContext context)
            {
                try
                {
                    if (_img == null || _img.Handle == IntPtr.Zero) return;
                    var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                    if (leaseFeature == null) return;
                    using var lease = leaseFeature.Lease();
                    var canvas = lease.SkCanvas;
                    var effect = ParallaxShader.Effect;

                    int physW = Math.Max(1, (int)Math.Ceiling(_dst.Width * _dpiScale));
                    int physH = Math.Max(1, (int)Math.Ceiling(_dst.Height * _dpiScale));
                    var depthSrc = (_depth != null && _depth.Handle != IntPtr.Zero) ? _depth : FlatDepth;
                    var (gpuImg, gpuDepth) = _gpuCache.Resolve(lease.GrContext, _img, depthSrc, physW, physH);
                    if (gpuImg == null || gpuImg.Handle == IntPtr.Zero) return;
                    if (gpuDepth == null || gpuDepth.Handle == IntPtr.Zero) gpuDepth = FlatDepth;

                    float w = (float)_dst.Width;
                    float h = (float)_dst.Height;
                    if (w < 1 || h < 1) return;

                    canvas.Save();
                    canvas.Translate((float)_dst.X, (float)_dst.Y);
                    canvas.ClipRect(new SKRect(0, 0, w, h));

                    if (MathF.Abs(_q) > 1e-4f)
                    {
                        float sx = 1f + _q;
                        float sy = 1f - _q;
                        canvas.Translate(w * 0.5f, h * 0.5f);
                        canvas.Scale(sx, sy);
                        canvas.Translate(-w * 0.5f, -h * 0.5f);
                    }

                    if (effect == null)
                    {
                        using var fallbackPaint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                        canvas.DrawImage(gpuImg, new SKRect(0, 0, w, h), fallbackPaint);
                        canvas.Restore();
                        return;
                    }

                    using var imgShader = gpuImg.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
                    using var depthShader = gpuDepth.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);

                    var uniforms = new SKRuntimeEffectUniforms(effect)
                    {
                        ["uSize"] = new[] { w, h },
                        ["uImgSize"] = new[] { (float)gpuImg.Width, (float)gpuImg.Height },
                        ["uDepthSize"] = new[] { (float)gpuDepth.Width, (float)gpuDepth.Height },
                        ["uOff"] = new[] { _off.X, _off.Y },
                        ["uFocus"] = _focus,
                        ["uInv"] = _inv,
                        ["uShow"] = _show,
                        ["uPad"] = _pad,
                        ["uZoom"] = _zoom,
                    };
                    var children = new SKRuntimeEffectChildren(effect)
                    {
                        ["uImage"] = imgShader,
                        ["uDepth"] = depthShader,
                    };

                    using var shader = effect.ToShader(false, uniforms, children);
                    using var paint = new SKPaint { Shader = shader, IsAntialias = true, IsDither = false };
                    canvas.DrawRect(0, 0, w, h, paint);
                    canvas.Restore();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("渲染帧异常已忽略：" + ex.Message);
                }
            }
        }
    }
}
