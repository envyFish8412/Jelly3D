using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace Jelly3D
{
    /// <summary>后台线程解码出的图片：RGBA32，行顺序从上到下，已应用 EXIF/用户旋转并缩放到 maxSize。</summary>
    public sealed class DecodedImage
    {
        public int Width, Height;
        public byte[] Rgba;
        public int Orientation = 1;

        /// <summary>应用 EXIF 方向（1..8）和额外的顺时针 90° 旋转次数（0..3），返回正向的新图。</summary>
        public DecodedImage ApplyOrientation(int extraQuarterTurns = 0)
        {
            int o = Orientation is >= 1 and <= 8 ? Orientation : 1;
            int rot = ((extraQuarterTurns % 4) + 4) % 4;
            if (o == 1 && rot == 0) return this;

            var cur = ApplyExif(this, o);
            for (int i = 0; i < rot; i++) cur = Rotate90CW(cur);
            cur.Orientation = 1;
            return cur;
        }

        static DecodedImage ApplyExif(DecodedImage src, int o)
        {
            if (o == 1) return src;
            int w = src.Width, h = src.Height;
            bool swap = o >= 5;
            int dw = swap ? h : w, dh = swap ? w : h;
            var dst = new byte[dw * dh * 4];
            var s = src.Rgba;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int dx, dy;
                switch (o)
                {
                    case 2: dx = w - 1 - x; dy = y; break;
                    case 3: dx = w - 1 - x; dy = h - 1 - y; break;
                    case 4: dx = x; dy = h - 1 - y; break;
                    case 5: dx = y; dy = x; break;
                    case 6: dx = h - 1 - y; dy = x; break;
                    case 7: dx = h - 1 - y; dy = w - 1 - x; break;
                    case 8: dx = y; dy = w - 1 - x; break;
                    default: dx = x; dy = y; break;
                }
                int si = (y * w + x) * 4;
                int di = (dy * dw + dx) * 4;
                dst[di] = s[si]; dst[di + 1] = s[si + 1]; dst[di + 2] = s[si + 2]; dst[di + 3] = s[si + 3];
            }
            return new DecodedImage { Width = dw, Height = dh, Rgba = dst, Orientation = 1 };
        }

        static DecodedImage Rotate90CW(DecodedImage src)
        {
            int w = src.Width, h = src.Height;
            int dw = h, dh = w;
            var dst = new byte[dw * dh * 4];
            var s = src.Rgba;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int dx = h - 1 - y, dy = x;
                int si = (y * w + x) * 4, di = (dy * dw + dx) * 4;
                dst[di] = s[si]; dst[di + 1] = s[si + 1]; dst[di + 2] = s[si + 2]; dst[di + 3] = s[si + 3];
            }
            return new DecodedImage { Width = dw, Height = dh, Rgba = dst, Orientation = 1 };
        }
    }

    public interface IImageDecoder
    {
        bool IsSupported { get; }
        string[] Extensions { get; }
        DecodedImage Decode(string path, int maxSize);
    }

    public sealed class DepthCache
    {
        const int Magic = 0x3144334A;   // "J3D1"
        public string Directory { get; }

        public DepthCache(string dir)
        {
            Directory = dir;
            System.IO.Directory.CreateDirectory(dir);
        }

        public static DepthCache Default() => new(Path.Combine(AppPaths.DataDir, "cache"));

        public static string KeyFor(string path, int rotation = 0)
        {
            try
            {
                var fi = new FileInfo(path);
                var s = path.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + (rotation != 0 ? "|r" + rotation : "");
                using var sha = SHA1.Create();
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 12; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
            catch { return null; }
        }

        string DepthPath(string key) => Path.Combine(Directory, key + ".depth");
        public string ThumbPath(string key) => Path.Combine(Directory, key + ".jpg");
        public bool Has(string key) => key != null && File.Exists(DepthPath(key));

        public DepthMap Load(string key)
        {
            try
            {
                var b = File.ReadAllBytes(DepthPath(key));
                if (b.Length < 8 || BitConverter.ToInt32(b, 0) != Magic) return null;
                int w = BitConverter.ToUInt16(b, 4), h = BitConverter.ToUInt16(b, 6);
                if (b.Length != 8 + w * h) return null;
                var px = new byte[w * h];
                Buffer.BlockCopy(b, 8, px, 0, px.Length);
                return new DepthMap(w, h, px);
            }
            catch { return null; }
        }

        public void Save(string key, DepthMap raw)
        {
            if (key == null) return;
            var b = new byte[8 + raw.Pixels.Length];
            BitConverter.GetBytes(Magic).CopyTo(b, 0);
            BitConverter.GetBytes((ushort)raw.Width).CopyTo(b, 4);
            BitConverter.GetBytes((ushort)raw.Height).CopyTo(b, 6);
            Buffer.BlockCopy(raw.Pixels, 0, b, 8, raw.Pixels.Length);
            var tmp = DepthPath(key) + ".tmp";
            File.WriteAllBytes(tmp, b);
            if (File.Exists(DepthPath(key))) File.Delete(DepthPath(key));
            File.Move(tmp, DepthPath(key));
        }

        public void MoveKey(string oldKey, string newKey)
        {
            if (oldKey == null || newKey == null || oldKey == newKey) return;
            try
            {
                foreach (var (from, to) in new[] { (DepthPath(oldKey), DepthPath(newKey)), (ThumbPath(oldKey), ThumbPath(newKey)) })
                    if (File.Exists(from)) { if (File.Exists(to)) File.Delete(to); File.Move(from, to); }
            }
            catch { }
        }

        public void SaveThumb(string key, byte[] jpg)
        {
            if (key != null && jpg != null) File.WriteAllBytes(ThumbPath(key), jpg);
        }

        public long SizeBytes()
        {
            try { return new DirectoryInfo(Directory).EnumerateFiles().Sum(f => f.Length); }
            catch { return 0; }
        }

        public void Clear()
        {
            foreach (var f in System.IO.Directory.GetFiles(Directory))
                try { File.Delete(f); } catch { }
        }
    }

    public sealed class HistoryEntry
    {
        public string Path;
        public string Source;
        public string Name;
        public string Key;
        public DateTime Time;
    }

    public sealed class HistoryStore
    {
        const int Max = 400;
        readonly string _file;
        public List<HistoryEntry> Items { get; private set; } = new();

        public HistoryStore(string file) { _file = file; Load(); }
        public static HistoryStore Default() => new(Path.Combine(AppPaths.DataDir, "history.json"));

        void Load()
        {
            try { if (File.Exists(_file)) Items = JsonConvert.DeserializeObject<List<HistoryEntry>>(File.ReadAllText(_file)) ?? new(); }
            catch { Items = new(); }
        }

        public void Touch(string path, string source, string name, string key)
        {
            if (string.IsNullOrEmpty(path)) return;
            Items.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
            Items.Insert(0, new HistoryEntry { Path = path, Source = source, Name = name, Key = key, Time = DateTime.Now });
            if (Items.Count > Max) Items.RemoveRange(Max, Items.Count - Max);
        }

        public void Remove(string path) => Items.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        public void Clear() => Items.Clear();

        public void Save()
        {
            try { File.WriteAllText(_file, JsonConvert.SerializeObject(Items, Formatting.Indented)); }
            catch (Exception e) { AppLog.Warn("保存历史失败：" + e.Message); }
        }
    }

    public sealed class Album
    {
        public string Name;
        public List<string> Paths = new();
        public DateTime Created = DateTime.Now;
    }

    public sealed class AlbumStore
    {
        sealed class Data
        {
            public List<string> Favorites = new();
            public List<Album> Albums = new();
            public Dictionary<string, int> Rotations = new();
        }

        readonly string _file;
        Data _d = new();
        HashSet<string> _fav = new(StringComparer.OrdinalIgnoreCase);
        public event Action Changed;

        public AlbumStore(string file) { _file = file; Load(); }
        public static AlbumStore Default() => new(Path.Combine(AppPaths.DataDir, "albums.json"));

        public IReadOnlyList<Album> Albums => _d.Albums;
        public IReadOnlyList<string> Favorites => _d.Favorites;

        void Load()
        {
            try { if (File.Exists(_file)) _d = JsonConvert.DeserializeObject<Data>(File.ReadAllText(_file)) ?? new Data(); }
            catch { _d = new Data(); }
            _d.Rotations = new Dictionary<string, int>(_d.Rotations ?? new(), StringComparer.OrdinalIgnoreCase);
            _fav = new HashSet<string>(_d.Favorites, StringComparer.OrdinalIgnoreCase);
        }

        public void Save()
        {
            try { File.WriteAllText(_file, JsonConvert.SerializeObject(_d, Formatting.Indented)); }
            catch (Exception e) { AppLog.Warn("保存相册失败：" + e.Message); }
        }

        void Touch() { Save(); Changed?.Invoke(); }

        public bool IsFavorite(string path) => path != null && _fav.Contains(path);

        public bool ToggleFavorite(string path)
        {
            if (path == null) return false;
            bool on = !_fav.Contains(path);
            if (on) { _fav.Add(path); _d.Favorites.Insert(0, path); }
            else { _fav.Remove(path); _d.Favorites.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)); }
            Touch();
            return on;
        }

        public Album Find(string name) => _d.Albums.Find(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

        public Album Create(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return null;
            var a = Find(name);
            if (a != null) return a;
            a = new Album { Name = name };
            _d.Albums.Add(a);
            Touch();
            return a;
        }

        public bool Contains(Album a, string path) => a.Paths.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

        public void Toggle(Album a, string path)
        {
            if (a == null || path == null) return;
            if (Contains(a, path)) a.Paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            else a.Paths.Add(path);
            Touch();
        }

        public void Rename(Album a, string name)
        {
            name = (name ?? "").Trim();
            if (a == null || name.Length == 0 || Find(name) != null) return;
            a.Name = name;
            Touch();
        }

        public void Delete(Album a) { if (_d.Albums.Remove(a)) Touch(); }

        public int RotationOf(string path) => path != null && _d.Rotations.TryGetValue(path, out var r) ? r : 0;

        public int Rotate(string path, int quarterTurns)
        {
            int r = ((RotationOf(path) + quarterTurns) % 4 + 4) % 4;
            if (r == 0) _d.Rotations.Remove(path); else _d.Rotations[path] = r;
            Touch();
            return r;
        }

        public void OnRenamed(string from, string to)
        {
            bool Same(string p) => string.Equals(p, from, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < _d.Favorites.Count; i++) if (Same(_d.Favorites[i])) _d.Favorites[i] = to;
            foreach (var a in _d.Albums) for (int i = 0; i < a.Paths.Count; i++) if (Same(a.Paths[i])) a.Paths[i] = to;
            if (_d.Rotations.TryGetValue(from, out var r)) { _d.Rotations.Remove(from); _d.Rotations[to] = r; }
            _fav = new HashSet<string>(_d.Favorites, StringComparer.OrdinalIgnoreCase);
            Touch();
        }

        public void OnDeleted(string path)
        {
            bool Same(string p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
            _d.Favorites.RemoveAll(Same);
            foreach (var a in _d.Albums) a.Paths.RemoveAll(Same);
            _d.Rotations.Remove(path);
            _fav.Remove(path);
            Touch();
        }
    }
}
