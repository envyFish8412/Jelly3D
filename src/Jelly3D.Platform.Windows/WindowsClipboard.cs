using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Jelly3D.Platform.Windows
{
    public sealed class WindowsClipboard : IClipboardSource
    {
        const uint CF_DIB = 8, CF_HDROP = 15;

        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint fmt);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint fmt);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder sb, uint cch);

        public IList<string> GetFiles(IntPtr ownerHwnd)
        {
            if (!IsClipboardFormatAvailable(CF_HDROP) || !OpenClipboard(ownerHwnd)) return null;
            try
            {
                var h = GetClipboardData(CF_HDROP);
                if (h == IntPtr.Zero) return null;
                uint count = DragQueryFileW(h, 0xFFFFFFFF, null, 0);
                var list = new List<string>((int)count);
                var sb = new StringBuilder(1024);
                for (uint i = 0; i < count; i++)
                {
                    sb.Clear();
                    DragQueryFileW(h, i, sb, (uint)sb.Capacity);
                    if (sb.Length > 0) list.Add(sb.ToString());
                }
                return list;
            }
            finally { CloseClipboard(); }
        }

        public DecodedImage GetImage(IntPtr ownerHwnd)
        {
            if (!IsClipboardFormatAvailable(CF_DIB) || !OpenClipboard(ownerHwnd)) return null;
            try
            {
                var h = GetClipboardData(CF_DIB);
                if (h == IntPtr.Zero) return null;
                var p = GlobalLock(h);
                try
                {
                    int size = (int)GlobalSize(h).ToUInt64();
                    var data = new byte[size];
                    Marshal.Copy(p, data, 0, size);
                    return DibToDecoded(data);
                }
                finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }

        static DecodedImage DibToDecoded(byte[] d)
        {
            if (d.Length < 40) return null;
            int hdr = BitConverter.ToInt32(d, 0);
            int w = BitConverter.ToInt32(d, 4);
            int hRaw = BitConverter.ToInt32(d, 8);
            int bpp = BitConverter.ToInt16(d, 14);
            int compression = BitConverter.ToInt32(d, 16);
            int clrUsed = BitConverter.ToInt32(d, 32);
            if (bpp != 24 && bpp != 32) return null;
            bool bottomUp = hRaw > 0;
            int h = Math.Abs(hRaw);
            int offset = hdr + (compression == 3 && hdr == 40 ? 12 : 0) + clrUsed * 4;
            int stride = ((w * bpp + 31) / 32) * 4;
            if (offset + stride * h > d.Length) return null;

            bool anyAlpha = false;
            if (bpp == 32)
                for (int i = 0; i < w * h && !anyAlpha; i++)
                    anyAlpha = d[offset + (i / w) * stride + (i % w) * 4 + 3] != 0;

            var rgba = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
            {
                int src = offset + row * stride;
                // 目标为从上到下，bottomUp 的 DIB 需要上下翻转
                int dstRow = bottomUp ? h - 1 - row : row;
                for (int x = 0; x < w; x++)
                {
                    int s = src + x * (bpp / 8);
                    int di = (dstRow * w + x) * 4;
                    rgba[di] = d[s + 2];
                    rgba[di + 1] = d[s + 1];
                    rgba[di + 2] = d[s];
                    rgba[di + 3] = bpp == 32 && anyAlpha ? d[s + 3] : (byte)255;
                }
            }
            return new DecodedImage { Width = w, Height = h, Rgba = rgba, Orientation = 1 };
        }
    }

    public static class WindowsShellHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);

        public static (int X, int Y) GetCursorPos()
        {
            GetCursorPos(out var p);
            return (p.X, p.Y);
        }
    }
}
