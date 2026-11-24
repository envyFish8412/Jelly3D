using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Jelly3D.Desktop.Rendering;
using SkiaSharp;

namespace Jelly3D.Desktop.Services
{
    public enum DepthState { Pending, Computing, Ready, Error }

    public sealed class GalleryEntry : IDisposable
    {
        public ImageItem Item;
        public string CacheKey;
        public DecodedImage Decoded;
        public SKImage ColorImage;
        public DepthMap RawDepth;
        public DepthMap ProcessedDepth;
        public SKImage DepthImage;
        public DepthState State = DepthState.Pending;
        public string Error;

        public int Width => Decoded?.Width ?? ColorImage?.Width ?? 0;
        public int Height => Decoded?.Height ?? ColorImage?.Height ?? 0;

        public void DisposeImages()
        {
            ColorImage?.Dispose(); ColorImage = null;
            DepthImage?.Dispose(); DepthImage = null;
            Decoded = null;
        }

        public void Dispose() => DisposeImages();
    }

    /// <summary>
    /// 后台解码（WIC）+ 磁盘深度缓存 + ONNX DirectML 深度估算 + 邻近预加载队列。
    /// </summary>
    public sealed class GalleryController : IDisposable
    {
        public const int MaxImageSize = 2048;

        readonly IImageDecoder _decoder;
        readonly IDepthEstimator _estimator;
        readonly DepthCache _cache;
        readonly AlbumStore _albums;
        readonly Func<AppSettings> _getSettings;

        readonly List<GalleryEntry> _entries = new();
        CancellationTokenSource _listCts = new();
        CancellationTokenSource _showCts = new();
        CancellationTokenSource _bgCts = new();

        public int Count => _entries.Count;
        public int ShownIndex { get; private set; } = -1;
        public GalleryEntry Current => ShownIndex >= 0 && ShownIndex < _entries.Count ? _entries[ShownIndex] : null;
        public IReadOnlyList<GalleryEntry> Entries => _entries;

        public event Action<GalleryEntry, int> CurrentChanged;      // (entry, kickDir)
        public event Action<GalleryEntry> CurrentDepthReady;
        public event Action ListChanged;

        public GalleryController(IImageDecoder decoder, IDepthEstimator estimator, DepthCache cache, AlbumStore albums, Func<AppSettings> getSettings)
        {
            _decoder = decoder;
            _estimator = estimator;
            _cache = cache;
            _albums = albums;
            _getSettings = getSettings;
        }

        public void SetItems(List<ImageItem> items, int startIndex = 0)
        {
            CancelAll();
            foreach (var e in _entries) e.Dispose();
            _entries.Clear();

            foreach (var it in items)
            {
                it.Rotation = _albums.RotationOf(it.FilePath);
                _entries.Add(new GalleryEntry
                {
                    Item = it,
                    CacheKey = it.FilePath != null ? DepthCache.KeyFor(it.FilePath, it.Rotation) : null,
                });
            }

            ShownIndex = -1;
            ListChanged?.Invoke();

            if (_entries.Count > 0)
            {
                int idx = Math.Clamp(startIndex, 0, _entries.Count - 1);
                _ = ShowAsync(idx, 0);
                StartBackgroundPreload();
            }
        }

        public void Prev(int kickDir = -1) { if (_entries.Count > 1) _ = ShowAsync(PreloadPlanner.Wrap(ShownIndex - 1, _entries.Count), kickDir); }
        public void Next(int kickDir = 1) { if (_entries.Count > 1) _ = ShowAsync(PreloadPlanner.Wrap(ShownIndex + 1, _entries.Count), kickDir); }

        public DepthState StateOf(int index) =>
            index >= 0 && index < _entries.Count ? _entries[index].State : DepthState.Pending;

        public async Task ShowAsync(int index, int kickDir)
        {
            if (index < 0 || index >= _entries.Count) return;
            ShownIndex = index;
            var entry = _entries[index];

            // 取消上一张尚未完成的切换任务，防止快速连切时后台堆积卡死
            try { _showCts.Cancel(); _showCts.Dispose(); } catch { }
            _showCts = CancellationTokenSource.CreateLinkedTokenSource(_listCts.Token);
            var ct = _showCts.Token;

            try
            {
                // 1) 立即解码并显示原图（后台线程 WIC）
                if (entry.ColorImage == null)
                {
                    await EnsureDecodedAsync(entry, ct);
                    if (ct.IsCancellationRequested || ShownIndex != index) return;
                }

                Dispatcher.UIThread.Post(() => CurrentChanged?.Invoke(entry, kickDir));

                // 2) 深度图：先查磁盘缓存，没有再跑 ONNX DirectML GPU
                if (entry.State != DepthState.Ready)
                {
                    await EnsureDepthAsync(entry, ct, urgent: true);
                    if (ct.IsCancellationRequested || ShownIndex != index) return;
                }

                if (entry.State == DepthState.Ready && entry.DepthImage != null)
                    Dispatcher.UIThread.Post(() => CurrentDepthReady?.Invoke(entry));

                // 3) 预加载相邻图片
                _ = PreloadNeighborsAsync(index, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                entry.Error = ex.Message;
                entry.State = DepthState.Error;
                AppLog.Warn($"加载图片失败 {entry.Item.DisplayName}: {ex.Message}");
            }
        }

        async Task EnsureDecodedAsync(GalleryEntry entry, CancellationToken ct)
        {
            if (entry.ColorImage != null) return;
            var decoded = await Task.Run(() =>
            {
                DecodedImage raw;
                if (entry.Item.RawImage != null)
                    raw = entry.Item.RawImage;
                else if (entry.Item.FilePath != null)
                    raw = _decoder.Decode(entry.Item.FilePath, MaxImageSize);
                else
                    throw new InvalidOperationException("No image source");

                return raw.ApplyOrientation(entry.Item.Rotation);
            }, ct);

            entry.Decoded = decoded;
            entry.ColorImage = ParallaxShader.FromDecoded(decoded);
        }

        async Task EnsureDepthAsync(GalleryEntry entry, CancellationToken ct, bool urgent)
        {
            if (entry.State == DepthState.Ready && entry.DepthImage != null) return;
            entry.State = DepthState.Computing;

            var s = _getSettings();
            if (entry.RawDepth == null && entry.CacheKey != null && _cache.Has(entry.CacheKey))
                entry.RawDepth = await Task.Run(() => _cache.Load(entry.CacheKey), ct);

            if (entry.RawDepth == null)
            {
                if (entry.Decoded == null) await EnsureDecodedAsync(entry, ct);
                entry.RawDepth = await _estimator.EstimateAsync(entry.Decoded, ct, urgent);
                if (entry.CacheKey != null)
                {
                    var key = entry.CacheKey;
                    var raw = entry.RawDepth;
                    _ = Task.Run(() => _cache.Save(key, raw));
                }
            }

            entry.ProcessedDepth = await DepthProcessing.ProcessAsync(entry.RawDepth, s.contrast, s.blur, ct);
            entry.DepthImage?.Dispose();
            entry.DepthImage = ParallaxShader.FromDepthMap(entry.ProcessedDepth);
            entry.State = DepthState.Ready;
        }

        public async Task ReprocessCurrentDepthAsync()
        {
            var e = Current;
            if (e?.RawDepth == null) return;
            var s = _getSettings();
            e.ProcessedDepth = await DepthProcessing.ProcessAsync(e.RawDepth, s.contrast, s.blur);
            var newImg = ParallaxShader.FromDepthMap(e.ProcessedDepth);
            Dispatcher.UIThread.Post(() =>
            {
                e.DepthImage?.Dispose();
                e.DepthImage = newImg;
                CurrentDepthReady?.Invoke(e);
            });
        }

        public async Task ReloadCurrentRotationAsync(int newRotation)
        {
            var e = Current;
            if (e == null) return;
            var ct = _listCts.Token;

            try
            {
                e.Item.Rotation = newRotation;
                var newKey = e.Item.FilePath != null ? DepthCache.KeyFor(e.Item.FilePath, newRotation) : null;

                // 先在后台解码并生成新纹理，绝不提前 Dispose 正在渲染的旧纹理（避免渲染线程访问已释放 SKImage 闪退）
                var newDecoded = await Task.Run(() =>
                {
                    DecodedImage raw;
                    if (e.Item.RawImage != null)
                        raw = e.Item.RawImage;
                    else if (e.Item.FilePath != null)
                        raw = _decoder.Decode(e.Item.FilePath, MaxImageSize);
                    else
                        throw new InvalidOperationException("No image source");
                    return raw.ApplyOrientation(newRotation);
                }, ct);

                if (ct.IsCancellationRequested || Current != e) return;

                var newColor = ParallaxShader.FromDecoded(newDecoded);
                var oldColor = e.ColorImage;
                var oldDepth = e.DepthImage;

                e.CacheKey = newKey;
                e.Decoded = newDecoded;
                e.ColorImage = newColor;
                e.RawDepth = null;
                e.ProcessedDepth = null;
                e.DepthImage = null;
                e.State = DepthState.Pending;

                // 先通知 UI 切换到新图，再延迟释放旧纹理
                await Dispatcher.UIThread.InvokeAsync(() => CurrentChanged?.Invoke(e, 0));
                _ = Task.Delay(250).ContinueWith(_ =>
                {
                    try { oldColor?.Dispose(); oldDepth?.Dispose(); } catch { }
                });

                await EnsureDepthAsync(e, ct, urgent: true);
                if (ct.IsCancellationRequested || Current != e) return;
                if (e.State == DepthState.Ready && e.DepthImage != null)
                    Dispatcher.UIThread.Post(() => CurrentDepthReady?.Invoke(e));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Error($"旋转图片失败：{ex}");
            }
        }

        public async Task LoadCustomDepthAsync(string depthFile)
        {
            var e = Current;
            if (e == null) return;
            var decoded = await Task.Run(() => _decoder.Decode(depthFile, 1024).ApplyOrientation(0));
            e.RawDepth = DepthProcessing.FromDecodedImage(decoded);
            await ReprocessCurrentDepthAsync();
        }

        async Task PreloadNeighborsAsync(int center, CancellationToken ct)
        {
            int radius = Math.Clamp(_getSettings().preload, 1, 8);
            var wanted = PreloadPlanner.Wanted(center, radius, _entries.Count);
            foreach (int i in wanted)
            {
                if (ct.IsCancellationRequested || i == center) continue;
                var e = _entries[i];
                if (e.State == DepthState.Ready && e.ColorImage != null) continue;
                try
                {
                    await EnsureDecodedAsync(e, ct);
                    await EnsureDepthAsync(e, ct, urgent: false);
                }
                catch (OperationCanceledException) { return; }
                catch { }
            }

            // 释放离当前太远的解码内存，保持低内存占用
            var keep = new HashSet<int>(wanted);
            for (int i = 0; i < _entries.Count; i++)
            {
                if (i != ShownIndex && !keep.Contains(i) && _entries[i].ColorImage != null)
                    _entries[i].DisposeImages();
            }
        }

        void StartBackgroundPreload()
        {
            if (!_getSettings().backgroundAll || _entries.Count <= 1) return;
            var ct = _bgCts.Token;
            _ = Task.Run(async () =>
            {
                await Task.Delay(800, ct);
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (ct.IsCancellationRequested) return;
                    if (!_getSettings().backgroundAll) return;
                    var e = _entries[i];
                    if (e.CacheKey != null && _cache.Has(e.CacheKey)) continue;
                    if (e.State == DepthState.Ready) continue;
                    try
                    {
                        var img = _decoder.Decode(e.Item.FilePath, MaxImageSize).ApplyOrientation(e.Item.Rotation);
                        var raw = await _estimator.EstimateAsync(img, ct, urgent: false);
                        if (e.CacheKey != null) _cache.Save(e.CacheKey, raw);
                    }
                    catch (OperationCanceledException) { return; }
                    catch { }
                }
            }, ct);
        }

        void CancelAll()
        {
            try { _showCts.Cancel(); _showCts.Dispose(); } catch { }
            try { _listCts.Cancel(); _listCts.Dispose(); } catch { }
            try { _bgCts.Cancel(); _bgCts.Dispose(); } catch { }
            _listCts = new CancellationTokenSource();
            _showCts = new CancellationTokenSource();
            _bgCts = new CancellationTokenSource();
        }

        public void Dispose()
        {
            CancelAll();
            foreach (var e in _entries) e.Dispose();
            _entries.Clear();
        }
    }
}
