using System;
using SkiaSharp;

namespace Jelly3D.Desktop.Rendering
{
    /// <summary>
    /// SkSL (SKRuntimeEffect) 版视差着色器：与原 Unity Parallax.shader / 网页版算法完全一致。
    /// 直接跑在 Avalonia 的 Skia GPU 管线里，支持逐像素透明（PNG 透明区域直接透出桌面）。
    /// </summary>
    public static class ParallaxShader
    {
        const string SkslSource = @"
uniform shader uImage;
uniform shader uDepth;
uniform float2 uSize;
uniform float2 uImgSize;
uniform float2 uDepthSize;
uniform float2 uOff;
uniform float uFocus;
uniform float uInv;
uniform float uShow;
uniform float uPad;
uniform float uZoom;

float dep(float2 p) {
    float2 cp = clamp(p, float2(0.0), float2(1.0));
    float d = float(sample(uDepth, cp * uDepthSize).r);
    return mix(d, 1.0 - d, uInv);
}

half4 main(float2 fragCoord) {
    float2 iuv = fragCoord / uSize;
    float2 uv = (iuv - 0.5) * (1.0 - 2.0 * uPad) + 0.5;
    float2 dir = uOff + (uv - 0.5) * uZoom;

    float ta = 1.0;
    float tb = 1.0;
    bool hit = false;
    for (int k = 0; k <= 32; k++) {
        float t = 1.0 - float(k) / 32.0;
        if (dep(uv + dir * (t - uFocus)) >= t) { tb = t; hit = true; break; }
        ta = t;
    }
    if (hit && ta > tb) {
        for (int j = 0; j < 6; j++) {
            float tm = 0.5 * (ta + tb);
            if (dep(uv + dir * (tm - uFocus)) >= tm) { tb = tm; } else { ta = tm; }
        }
    }
    float2 p = clamp(uv + dir * (0.5 * (ta + tb) - uFocus), float2(0.0), float2(1.0));

    // 最终颜色做四点双线性插值（消除最近邻采样的锯齿/网格斑点）
    float2 fc = p * uImgSize - 0.5;
    float2 f = fract(fc);
    float2 p0 = clamp(floor(fc) + 0.5, float2(0.5), uImgSize - 0.5);
    float2 p1 = clamp(p0 + 1.0, float2(0.5), uImgSize - 0.5);
    half4 c00 = sample(uImage, float2(p0.x, p0.y));
    half4 c10 = sample(uImage, float2(p1.x, p0.y));
    half4 c01 = sample(uImage, float2(p0.x, p1.y));
    half4 c11 = sample(uImage, float2(p1.x, p1.y));
    half4 c = mix(mix(c00, c10, half(f.x)), mix(c01, c11, half(f.x)), half(f.y));

    float d = dep(p);
    half3 rgb = mix(c.rgb, half3(half(d)), half(uShow));
    half a = mix(c.a, half(1.0), half(uShow));
    return half4(rgb, a);
}
";

        static SKRuntimeEffect _effect;
        static string _compileError;
        public static string CompileError => _compileError;

        public static SKRuntimeEffect Effect
        {
            get
            {
                if (_effect != null || _compileError != null) return _effect;
                _effect = SKRuntimeEffect.Create(SkslSource, out _compileError);
                if (_effect == null)
                    AppLog.Error("SkSL 编译失败：" + _compileError);
                else
                    AppLog.Info("SkSL 视差着色器编译成功");
                return _effect;
            }
        }

        public static SKImage CreateFlatDepth()
        {
            var info = new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Opaque);
            byte[] px = { 128, 128, 128, 255 };
            return SKImage.FromPixelCopy(info, px, 4);
        }

        public static SKImage FromDecoded(DecodedImage img)
        {
            if (img?.Rgba == null) return null;
            // 转为 Windows Skia 原生预乘 BGRA8888，避免通道转换或半透明边缘伪影
            int n = img.Width * img.Height;
            var bgra = new byte[n * 4];
            var src = img.Rgba;
            for (int i = 0; i < n; i++)
            {
                int o = i * 4;
                byte a = src[o + 3];
                if (a == 255)
                {
                    bgra[o] = src[o + 2];
                    bgra[o + 1] = src[o + 1];
                    bgra[o + 2] = src[o];
                    bgra[o + 3] = 255;
                }
                else if (a == 0)
                {
                    bgra[o] = bgra[o + 1] = bgra[o + 2] = bgra[o + 3] = 0;
                }
                else
                {
                    bgra[o] = (byte)((src[o + 2] * a + 127) / 255);
                    bgra[o + 1] = (byte)((src[o + 1] * a + 127) / 255);
                    bgra[o + 2] = (byte)((src[o] * a + 127) / 255);
                    bgra[o + 3] = a;
                }
            }
            var info = new SKImageInfo(img.Width, img.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            return SKImage.FromPixelCopy(info, bgra, img.Width * 4);
        }

        public static SKImage FromDepthMap(DepthMap map)
        {
            if (map?.Pixels == null) return null;
            int n = map.Width * map.Height;
            var rgba = new byte[n * 4];
            var src = map.Pixels;
            for (int i = 0; i < n; i++)
            {
                byte v = src[i];
                int o = i * 4;
                rgba[o] = v;
                rgba[o + 1] = v;
                rgba[o + 2] = v;
                rgba[o + 3] = 255;
            }
            var info = new SKImageInfo(map.Width, map.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            return SKImage.FromPixelCopy(info, rgba, map.Width * 4);
        }
    }
}
