using System;
using System.Runtime.InteropServices;

namespace Jelly3D.Platform.Windows
{
    /// <summary>
    /// Windows Imaging Component 后台解码 + 高质量缩放（Fant），输出从上到下的 RGBA32。
    /// 支持 JPG/PNG/WebP/BMP/GIF/TIFF/HEIC/JXR 等格式。
    /// </summary>
    public sealed class WicImageDecoder : IImageDecoder
    {
        public bool IsSupported => true;
        public string[] Extensions { get; } =
            { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".jfif", ".jxr" };

        static readonly Guid CLSID_WICImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
        static readonly Guid IID_IWICImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
        static Guid PixelFormat32bppRGBA = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");

        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coinit);
        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int ctx, ref Guid iid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CreateDecoderFromFilenameFn(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string file, IntPtr vendor, uint access, int options, out IntPtr decoder);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateFn(IntPtr self, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetFrameFn(IntPtr self, uint index, out IntPtr frame);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetSizeFn(IntPtr self, out uint w, out uint h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CopyPixelsFn(IntPtr self, IntPtr rect, uint stride, uint size, IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ScalerInitFn(IntPtr self, IntPtr source, uint w, uint h, int mode);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ConverterInitFn(IntPtr self, IntPtr source, ref Guid dstFormat, int dither, IntPtr palette, double alpha, int paletteType);

        static T Fn<T>(IntPtr obj, int index) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size));

        static void Release(IntPtr p) { if (p != IntPtr.Zero) Fn<ReleaseFn>(p, 2)(p); }
        static void Check(int hr, string what) { if (hr < 0) throw new COMException("WIC " + what + " failed", hr); }

        [ThreadStatic] static IntPtr _factory;

        static IntPtr Factory()
        {
            if (_factory != IntPtr.Zero) return _factory;
            CoInitializeEx(IntPtr.Zero, 0x0);
            var clsid = CLSID_WICImagingFactory; var iid = IID_IWICImagingFactory;
            Check(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out _factory), "factory");
            return _factory;
        }

        public DecodedImage Decode(string path, int maxSize)
        {
            var f = Factory();
            IntPtr decoder = IntPtr.Zero, frame = IntPtr.Zero, scaler = IntPtr.Zero, conv = IntPtr.Zero;
            try
            {
                Check(Fn<CreateDecoderFromFilenameFn>(f, 3)(f, path, IntPtr.Zero, 0x80000000, 0, out decoder), "open");
                Check(Fn<GetFrameFn>(decoder, 13)(decoder, 0, out frame), "frame");
                Check(Fn<GetSizeFn>(frame, 3)(frame, out var w, out var h), "size");
                IntPtr source = frame;
                float s = Math.Min(1f, maxSize / (float)Math.Max(w, h));
                uint ow = Math.Max(1u, (uint)Math.Round(w * s)), oh = Math.Max(1u, (uint)Math.Round(h * s));
                if (ow != w || oh != h)
                {
                    Check(Fn<CreateFn>(f, 11)(f, out scaler), "scaler");
                    Check(Fn<ScalerInitFn>(scaler, 8)(scaler, frame, ow, oh, 3 /* Fant */), "scale");
                    source = scaler;
                }
                Check(Fn<CreateFn>(f, 10)(f, out conv), "converter");
                var fmt = PixelFormat32bppRGBA;
                Check(Fn<ConverterInitFn>(conv, 8)(conv, source, ref fmt, 0, IntPtr.Zero, 0.0, 0), "convert");

                var bytes = new byte[ow * oh * 4];
                var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try { Check(Fn<CopyPixelsFn>(conv, 7)(conv, IntPtr.Zero, ow * 4, (uint)bytes.Length, handle.AddrOfPinnedObject()), "copy"); }
                finally { handle.Free(); }
                return new DecodedImage { Width = (int)ow, Height = (int)oh, Rgba = bytes, Orientation = Exif.ReadOrientation(path) };
            }
            finally
            {
                Release(conv); Release(scaler); Release(frame); Release(decoder);
            }
        }
    }
}
