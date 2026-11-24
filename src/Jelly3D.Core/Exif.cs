using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Jelly3D
{
    public static class Exif
    {
        public sealed class Info
        {
            public int Orientation = 1;
            public DateTime? Taken;
        }

        public static Info Read(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var buf = new byte[Math.Min(fs.Length, 128 * 1024)];
                int n = fs.Read(buf, 0, buf.Length);
                return Read(buf, n);
            }
            catch { return new Info(); }
        }

        public static int ReadOrientation(string path) => Read(path).Orientation;
        public static int ReadOrientation(byte[] d, int len) => Read(d, len).Orientation;

        public static Info Read(byte[] d, int len)
        {
            var info = new Info();
            if (len < 4 || d[0] != 0xFF || d[1] != 0xD8) return info;
            int p = 2;
            while (p + 4 < len)
            {
                if (d[p] != 0xFF) return info;
                byte marker = d[p + 1];
                int size = (d[p + 2] << 8) | d[p + 3];
                if (marker == 0xE1 && p + 10 < len &&
                    d[p + 4] == 'E' && d[p + 5] == 'x' && d[p + 6] == 'i' && d[p + 7] == 'f')
                {
                    ParseTiff(d, p + 10, Math.Min(len, p + 2 + size), info);
                    return info;
                }
                if (marker == 0xDA) return info;
                p += 2 + size;
            }
            return info;
        }

        static void ParseTiff(byte[] d, int start, int end, Info info)
        {
            if (start + 8 > end) return;
            bool le = d[start] == 'I';
            int U16(int o) => le ? d[o] | (d[o + 1] << 8) : (d[o] << 8) | d[o + 1];
            int U32(int o) => le ? d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24)
                                 : (d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3];
            string Ascii(int e)
            {
                int count = U32(e + 4);
                int off = count <= 4 ? e + 8 : start + U32(e + 8);
                if (off < 0 || off + count > end) return null;
                return Encoding.ASCII.GetString(d, off, Math.Max(0, count - 1)).Trim('\0', ' ');
            }

            int exifIfd = -1;
            string dateTime = null, original = null;
            void Walk(int ifd, bool isExif)
            {
                if (ifd < start || ifd + 2 > end) return;
                int count = U16(ifd);
                for (int i = 0; i < count; i++)
                {
                    int e = ifd + 2 + i * 12;
                    if (e + 12 > end) break;
                    int tag = U16(e);
                    if (!isExif && tag == 0x0112) { int v = U16(e + 8); info.Orientation = v is >= 1 and <= 8 ? v : 1; }
                    else if (!isExif && tag == 0x0132) dateTime = Ascii(e);
                    else if (!isExif && tag == 0x8769) exifIfd = start + U32(e + 8);
                    else if (isExif && tag == 0x9003) original = Ascii(e);
                }
            }
            Walk(start + U32(start + 4), false);
            if (exifIfd > 0) Walk(exifIfd, true);
            var s = original ?? dateTime;
            if (s != null && DateTime.TryParseExact(s, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                info.Taken = t;
        }

        public static bool SwapsAxes(int orientation) => orientation >= 5;
    }
}
