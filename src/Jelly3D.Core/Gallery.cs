using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jelly3D
{
    public sealed class ImageItem
    {
        public string DisplayName;
        public string FilePath;
        public byte[] Bytes;
        public DecodedImage RawImage;

        public DateTime? Taken;
        public DateTime Modified;
        public long Size;
        public int Rotation;         // 用户旋转（0..3 个 90°，顺时针）
        public bool MetaLoaded;

        public DateTime When => Taken ?? Modified;

        public static ImageItem FromFile(string path, string display = null) =>
            new() { FilePath = path, DisplayName = display ?? Path.GetFileName(path) };
    }

    public sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string a, string b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    var na = a.Substring(si, i - si).TrimStart('0');
                    var nb = b.Substring(sj, j - sj).TrimStart('0');
                    if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                    int c = string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                else
                {
                    int c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    public static class ImageCollector
    {
        public static string[] Extensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".jfif" };

        public static bool IsSupported(string path) =>
            Extensions.Contains(Path.GetExtension(path)?.ToLowerInvariant());

        public static List<ImageItem> Siblings(string file)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            var list = new List<ImageItem>();
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                    if (IsSupported(f)) list.Add(ImageItem.FromFile(f));
            }
            catch (Exception e) { AppLog.Warn($"读取文件夹失败 {dir}：{e.Message}"); }
            list.Sort((x, y) => NaturalComparer.Instance.Compare(x.DisplayName, y.DisplayName));
            return list;
        }

        public static void LoadMeta(ImageItem it)
        {
            if (it.MetaLoaded || it.FilePath == null) return;
            try
            {
                var fi = new FileInfo(it.FilePath);
                it.Modified = fi.LastWriteTime;
                it.Size = fi.Length;
                var ext = Path.GetExtension(it.FilePath).ToLowerInvariant();
                if (ext is ".jpg" or ".jpeg" or ".jfif") it.Taken = Exif.Read(it.FilePath).Taken;
            }
            catch { }
            it.MetaLoaded = true;
        }

        public static List<ImageItem> Collect(IEnumerable<string> paths)
        {
            var list = new List<ImageItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var p = raw.Trim();
                try
                {
                    if (Directory.Exists(p))
                    {
                        var root = Path.GetFullPath(p).TrimEnd('\\', '/');
                        var rootName = Path.GetFileName(root);
                        foreach (var f in SafeEnumerate(root))
                        {
                            if (!IsSupported(f) || !seen.Add(f)) continue;
                            var rel = f.Substring(root.Length).TrimStart('\\', '/');
                            list.Add(ImageItem.FromFile(f, Path.Combine(rootName, rel).Replace('\\', '/')));
                        }
                    }
                    else if (File.Exists(p) && IsSupported(p) && seen.Add(Path.GetFullPath(p)))
                    {
                        list.Add(ImageItem.FromFile(Path.GetFullPath(p)));
                    }
                }
                catch (Exception e) { AppLog.Warn($"跳过 {p}：{e.Message}"); }
            }
            list.Sort((x, y) => NaturalComparer.Instance.Compare(x.DisplayName, y.DisplayName));
            return list;
        }

        static IEnumerable<string> SafeEnumerate(string dir)
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
                try { files = Directory.GetFiles(d); } catch { }
                try { subs = Directory.GetDirectories(d); } catch { }
                foreach (var f in files) yield return f;
                foreach (var s in subs) stack.Push(s);
            }
        }
    }

    public enum SortMode { Name, Taken, Modified, Size }

    public static class ImageSorter
    {
        public static void Sort(List<ImageItem> items, SortMode mode, bool descending)
        {
            Comparison<ImageItem> cmp = mode switch
            {
                SortMode.Taken => (a, b) => a.When.CompareTo(b.When),
                SortMode.Modified => (a, b) => a.Modified.CompareTo(b.Modified),
                SortMode.Size => (a, b) => a.Size.CompareTo(b.Size),
                _ => (a, b) => NaturalComparer.Instance.Compare(a.DisplayName, b.DisplayName),
            };
            items.Sort((a, b) =>
            {
                int c = cmp(a, b);
                if (c == 0) c = NaturalComparer.Instance.Compare(a.DisplayName, b.DisplayName);
                return descending ? -c : c;
            });
        }
    }

    public static class PreloadPlanner
    {
        public static int Wrap(int i, int count) => count == 0 ? 0 : ((i % count) + count) % count;

        public static List<int> Wanted(int index, int radius, int count)
        {
            var list = new List<int>();
            if (count == 0) return list;
            void Add(int i) { i = Wrap(i, count); if (!list.Contains(i)) list.Add(i); }
            Add(index);
            for (int k = 1; k <= radius; k++) { Add(index + k); Add(index - k); }
            return list;
        }
    }
}
