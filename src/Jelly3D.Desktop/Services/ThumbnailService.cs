using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Jelly3D.Desktop.Rendering;
using SkiaSharp;

namespace Jelly3D.Desktop.Services
{
    /// <summary>
    /// 参考 ImageGlass 异步缩略图管道：
    /// 1) 优先命中内存缓存；
    /// 2) 其次直接读磁盘缓存（cache/{key}.jpg）；
    /// 3) 没有则后台线程用 WIC 快速缩放到 256px，写盘缓存后返回 Avalonia Bitmap。
    /// </summary>
    public sealed class ThumbnailService : IDisposable
    {
        const int ThumbSize = 256;
        readonly IImageDecoder _decoder;
        readonly DepthCache _cache;
        readonly SemaphoreSlim _gate = new(4, 4);
        readonly ConcurrentDictionary<string, Bitmap> _mem = new();

        public ThumbnailService(IImageDecoder decoder, DepthCache cache)
        {
            _decoder = decoder;
            _cache = cache;
        }

        public bool TryGetCached(string key, out Bitmap bmp)
        {
            if (key != null && _mem.TryGetValue(key, out bmp)) return true;
            bmp = null;
            return false;
        }

        public async Task<Bitmap> GetAsync(string filePath, string cacheKey, int rotation, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            string memKey = cacheKey ?? filePath;
            if (_mem.TryGetValue(memKey, out var cached)) return cached;

            await _gate.WaitAsync(ct);
            try
            {
                if (_mem.TryGetValue(memKey, out cached)) return cached;
                ct.ThrowIfCancellationRequested();

                var bmp = await Task.Run(() => LoadOrGenerate(filePath, cacheKey, rotation), ct);
                if (bmp != null)
                {
                    if (_mem.Count > 400) _mem.Clear();
                    _mem[memKey] = bmp;
                }
                return bmp;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex)
            {
                AppLog.Warn($"缩略图生成失败 {Path.GetFileName(filePath)}: {ex.Message}");
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        Bitmap LoadOrGenerate(string filePath, string cacheKey, int rotation)
        {
            // 1) 磁盘缩略图缓存
            if (cacheKey != null)
            {
                var thumbPath = _cache.ThumbPath(cacheKey);
                if (File.Exists(thumbPath))
                {
                    try
                    {
                        using var fs = File.OpenRead(thumbPath);
                        return new Bitmap(fs);
                    }
                    catch { }
                }
            }

            // 2) WIC 后台解码缩放到 256px + EXIF/旋转摆正
            var decoded = _decoder.Decode(filePath, ThumbSize).ApplyOrientation(rotation);
            using var skImg = ParallaxShader.FromDecoded(decoded);
            if (skImg == null) return null;

            using var data = skImg.Encode(SKEncodedImageFormat.Jpeg, 82);
            if (data == null) return null;
            var bytes = data.ToArray();

            if (cacheKey != null)
            {
                try { _cache.SaveThumb(cacheKey, bytes); } catch { }
            }

            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }

        public void Dispose()
        {
            foreach (var kv in _mem)
                try { kv.Value?.Dispose(); } catch { }
            _mem.Clear();
            _gate.Dispose();
        }
    }
}
