using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Jelly3D.AI;
using Jelly3D.Desktop.Services;
using Jelly3D.Platform.Windows;

namespace Jelly3D.Desktop.Views
{
    public partial class MainWindow : Window
    {
        readonly JsonFileSettingsStore _settingsStore = JsonFileSettingsStore.Default();
        readonly DepthCache _cache = DepthCache.Default();
        readonly HistoryStore _history = HistoryStore.Default();
        readonly AlbumStore _albums = AlbumStore.Default();
        readonly WicImageDecoder _decoder = new();
        readonly WindowsContextMenu _contextMenu = new();
        readonly WindowsFileOps _fileOps = new();
        readonly WindowsClipboard _clipboard = new();
        readonly OnnxDepthEstimator _estimator = new();

        public AppSettings Settings { get; }
        public GalleryController Gallery { get; }
        public ThumbnailService Thumbnails { get; }
        public OnnxDepthEstimator Estimator => _estimator;
        public DepthCache Cache => _cache;
        public AlbumStore Albums => _albums;
        public HistoryStore History => _history;

        readonly ParallaxMotion _motion = new();
        readonly JellySpring _jelly = new();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Random _rng = new();

        bool _running = true;
        double _lastTickSec;
        double _fpsWindowStart;
        float _blend = 1f;
        bool _blendFading;
        bool _isFullscreen;
        bool _isDragging;
        PixelPoint _savedPos;
        Size _savedSize;

        public static readonly float[] SlideSpeeds = { 0.1f, 0.5f, 1f, 3f, 5f, 10f, 30f };
        bool _slidePlaying;
        float _slideElapsed;
        double _toastUntil;

        // 长按方向键 0.1s 极速连切状态
        int _holdDir;          // -1 上一张, +1 下一张, 0 无
        Key _holdKey;
        float _holdElapsed;
        bool _holdBurst;

        Vector2 _lastOff;
        float _lastZoom, _lastPad, _lastFocus, _lastQ;
        bool _lastInv, _lastShow, _dirty = true;

        SettingsWindow _settingsWin;
        GalleryWindow _galleryWin;
        readonly string[] _startupArgs;

        public MainWindow() : this(Array.Empty<string>()) { }

        public MainWindow(string[] startupArgs)
        {
            _startupArgs = startupArgs ?? Array.Empty<string>();
            InitializeComponent();

            ImageCollector.Extensions = _decoder.Extensions;
            Settings = _settingsStore.Load() ?? new AppSettings();
            Localization.SetLanguage(Settings.lang);
            _jelly.SetPreset(Presets.FindAnim(Settings.animKey));
            _estimator.Speed = Settings.aiSpeed;
            _estimator.Paused = () => _isDragging;
            Topmost = Settings.topmost;

            Thumbnails = new ThumbnailService(_decoder, _cache);
            Gallery = new GalleryController(_decoder, _estimator, _cache, _albums, () => Settings);
            Gallery.CurrentChanged += OnCurrentChanged;
            Gallery.CurrentDepthReady += OnCurrentDepthReady;
            _estimator.StateChanged += () => Dispatcher.UIThread.Post(UpdateModelStatus);

            WireEvents();
            ApplyLocalization();
            UpdateModelStatus();

            if (Settings.winW >= 160 && Settings.winH >= 160)
            {
                Width = Settings.winW;
                Height = Settings.winH;
            }
            if (Settings.winX != int.MinValue && Settings.winY != int.MinValue)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(Settings.winX, Settings.winY);
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            Program.OnGlobalError = msg => Dispatcher.UIThread.Post(() => ShowToast($"操作异常：{msg}", 2.5));
            Opened += OnWindowOpened;
            Closing += OnWindowClosing;
        }

        async void SafeRun(Func<Task> action, string label = null)
        {
            try { await action(); }
            catch (Exception ex)
            {
                AppLog.Error($"{label ?? "操作"}失败：{ex}");
                ShowToast($"{label ?? "操作"}失败：{ex.Message}", 2.5);
            }
        }

        IntPtr Hwnd => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        string CurrentPath => Gallery.Current?.Item.FilePath;
        bool HasImage => Gallery.Current?.ColorImage != null;

        void WireEvents()
        {
            OpenImgBtn.Click += (_, _) => _ = OpenImagesAsync();
            OpenDirBtn.Click += (_, _) => _ = OpenFolderAsync();
            EmptySettingsBtn.Click += (_, _) => OpenSettings();
            EmptyCloseBtn.Click += (_, _) => Close();
            SettingsBtn.Click += (_, _) => OpenSettings();
            CloseBtn.Click += (_, _) => Close();
            PrevBtn.Click += (_, _) => { Gallery.Prev(); _slideElapsed = 0; };
            NextBtn.Click += (_, _) => { Gallery.Next(); _slideElapsed = 0; };

            TbPrev.Click += (_, _) => { Gallery.Prev(); _slideElapsed = 0; };
            TbNext.Click += (_, _) => { Gallery.Next(); _slideElapsed = 0; };
            TbSlide.Click += (_, _) => ToggleSlideshow();
            TbFav.Click += (_, _) => ToggleFavorite();
            TbRot.Click += (_, _) => _ = RotateCurrentAsync(1);
            TbGallery.Click += (_, _) => OpenGallery();
            TbFull.Click += (_, _) => ToggleFullscreen();
            TbSettings.Click += (_, _) => OpenSettings();

            PointerEntered += (_, _) => { if (HasImage) HoverOverlay.Opacity = 1; };
            PointerExited += (_, _) => { HoverOverlay.Opacity = 0; Cursor = Cursor.Default; };
            PointerMoved += OnPointerMoved;
            PointerPressed += OnPointerPressed;
            PointerReleased += (_, _) => _isDragging = false;
            PointerWheelChanged += OnPointerWheelChanged;
            DoubleTapped += (_, _) => ToggleFullscreen();
            KeyDown += OnKeyDown;
            KeyUp += OnKeyUp;
            Deactivated += (_, _) => { _holdDir = 0; _holdBurst = false; };

            AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
            });
            AddHandler(DragDrop.DropEvent, OnDrop);
        }

        void OnWindowOpened(object sender, EventArgs e)
        {
            _fileOps.RegisterOpenWith(_decoder.Extensions);
            _ = _estimator.InitializeAsync();

            var fileArgs = _startupArgs.Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith("-") && (File.Exists(a) || Directory.Exists(a))).ToList();
            if (fileArgs.Count > 0)
            {
                OpenPaths(fileArgs);
            }
            else if (Settings.restoreSession && Settings.lastPaths?.Count > 0)
            {
                var existing = Settings.lastPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                if (existing.Count > 0)
                    OpenPaths(existing, Settings.lastImage);
            }

            // 挂载到 Avalonia 原生 VSync 帧回调（60/120/144Hz 满帧，告别 WM_TIMER 30fps 上限）
            _fpsWindowStart = _clock.Elapsed.TotalSeconds;
            RequestAnimationFrame(OnAnimationFrame);
        }

        async void OnAnimationFrame(TimeSpan _)
        {
            if (!_running) return;
            bool drew = OnTick();
            if (!drew)
                await Task.Delay(16);
            if (_running)
                RequestAnimationFrame(OnAnimationFrame);
        }

        void OnWindowClosing(object sender, WindowClosingEventArgs e)
        {
            _running = false;
            if (!_isFullscreen)
            {
                Settings.winX = Position.X;
                Settings.winY = Position.Y;
                Settings.winW = (int)Math.Round(Width);
                Settings.winH = (int)Math.Round(Height);
            }
            _settingsStore.Save(Settings);
            _history.Save();
            _settingsWin?.Close();
            _galleryWin?.Close();
            Gallery.Dispose();
            Thumbnails.Dispose();
            _estimator.Dispose();
        }

        void UpdateModelStatus()
        {
            ModelStatusText.Text = _estimator.State switch
            {
                ModelState.Ready => $"AI 就绪 · {_estimator.DeviceName} (Depth Anything V2)",
                ModelState.Loading => "正在加载 Depth Anything V2 模型...",
                ModelState.Missing => "未找到 depth_anything_v2_small.onnx 模型文件",
                ModelState.Error => $"模型加载失败：{_estimator.Error}",
                _ => "正在检查 AI 模型...",
            };
        }

        public void ApplyLocalization()
        {
            OpenImgBtn.Content = Localization.T("openImg");
            OpenDirBtn.Content = Localization.T("openDir");
            FlowDirection = Localization.IsRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        }

        public void OpenPaths(IList<string> paths, string focusFile = null)
        {
            if (paths == null || paths.Count == 0) return;

            List<ImageItem> items;
            int startIndex = 0;

            if (paths.Count == 1 && File.Exists(paths[0]) && ImageCollector.IsSupported(paths[0]))
            {
                var full = Path.GetFullPath(paths[0]);
                items = ImageCollector.Siblings(full);
                startIndex = Math.Max(0, items.FindIndex(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                items = ImageCollector.Collect(paths);
                if (!string.IsNullOrEmpty(focusFile))
                {
                    int idx = items.FindIndex(i => string.Equals(i.FilePath, focusFile, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) startIndex = idx;
                }
            }

            if (items.Count == 0)
            {
                ShowToast("未找到支持的图片文件");
                return;
            }

            Settings.lastPaths = paths.ToList();
            Settings.lastImage = items[startIndex].FilePath;
            _settingsStore.Save(Settings);

            Gallery.SetItems(items, startIndex);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetFiles();
            if (files == null) return;
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count > 0) OpenPaths(paths);
        }

        public async Task OpenImagesAsync()
        {
            var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localization.T("openImg"),
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Images") { Patterns = _decoder.Extensions.Select(e => "*" + e).ToList() }
                }
            });
            var paths = res.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count > 0) OpenPaths(paths);
        }

        public async Task OpenFolderAsync()
        {
            var res = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Localization.T("openDir"),
                AllowMultiple = false,
            });
            var dir = res.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(dir)) OpenPaths(new[] { dir });
        }

        public void PasteFromClipboard()
        {
            var files = _clipboard.GetFiles(Hwnd);
            if (files != null && files.Count > 0) { OpenPaths(files); return; }

            var img = _clipboard.GetImage(Hwnd);
            if (img != null)
            {
                var item = new ImageItem { DisplayName = "Clipboard", RawImage = img };
                Gallery.SetItems(new List<ImageItem> { item }, 0);
                ShowToast("已粘贴剪贴板图片");
            }
        }

        void OnCurrentChanged(GalleryEntry entry, int kickDir)
        {
            EmptyCard.IsVisible = false;
            Canvas.IsVisible = true;
            HoverOverlay.IsVisible = true;
            PrevBtn.IsVisible = Gallery.Count > 1;
            NextBtn.IsVisible = Gallery.Count > 1;

            Canvas.ColorImage = entry.ColorImage;
            Canvas.DepthImage = entry.State == DepthState.Ready ? entry.DepthImage : null;

            if (entry.State == DepthState.Ready)
            {
                _blend = 1f;
                _blendFading = false;
            }
            else
            {
                _blend = 0f;
                _blendFading = false;
            }

            if (kickDir != 0)
                _jelly.Kick(kickDir, Settings.jelly);

            FitWindowToImage(entry.Width, entry.Height);

            if (entry.Item.FilePath != null)
            {
                Settings.lastImage = entry.Item.FilePath;
                _history.Touch(entry.Item.FilePath, Path.GetDirectoryName(entry.Item.FilePath), entry.Item.DisplayName, entry.CacheKey);
                Title = $"Jelly3D · {entry.Item.DisplayName}";
            }

            UpdateToolbarIcons();
            _dirty = true;
        }

        void OnCurrentDepthReady(GalleryEntry entry)
        {
            if (Gallery.Current != entry) return;
            Canvas.DepthImage = entry.DepthImage;
            if (_blend < 0.99f) _blendFading = true;
            _dirty = true;
        }

        void FitWindowToImage(int imgW, int imgH)
        {
            if (_isFullscreen || imgW <= 0 || imgH <= 0) return;

            double aspect = imgW / (double)imgH;
            double curArea = Math.Max(Width * Height, 360 * 360);
            double newH = Math.Sqrt(curArea / aspect);
            double newW = newH * aspect;

            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen != null)
            {
                double scale = screen.Scaling;
                double maxW = screen.WorkingArea.Width / scale * 0.85;
                double maxH = screen.WorkingArea.Height / scale * 0.85;
                double k = Math.Min(1.0, Math.Min(maxW / newW, maxH / newH));
                newW *= k;
                newH *= k;
            }

            newW = Math.Max(160, newW);
            newH = Math.Max(160, newH);

            double scaleFactor = RenderScaling;
            int dx = (int)Math.Round((Width - newW) * 0.5 * scaleFactor);
            int dy = (int)Math.Round((Height - newH) * 0.5 * scaleFactor);
            Width = Math.Round(newW);
            Height = Math.Round(newH);
            Position = new PixelPoint(Position.X + dx, Position.Y + dy);
        }

        bool OnTick()
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Clamp(now - _lastTickSec, 0.001, 0.05);
            _lastTickSec = now;

            if (ToastBanner.IsVisible && now > _toastUntil)
                ToastBanner.IsVisible = false;

            if (!HasImage) return false;

            UpdateHoldSwitch(dt);
            UpdateSlideshow(dt);

            if (_blendFading)
            {
                _blend = Math.Min(1f, _blend + dt * 2.5f);
                if (_blend >= 1f) _blendFading = false;
            }

            var (cx, cy) = WindowsShellHelper.GetCursorPos();
            double scale = RenderScaling;
            double winCx = Position.X + Width * scale * 0.5;
            double winCy = Position.Y + Height * scale * 0.5;
            double halfW = Math.Max(200, Width * scale * 0.65);
            double halfH = Math.Max(200, Height * scale * 0.65);
            _motion.Target = new Vector2(
                Math.Clamp((float)((cx - winCx) / halfW), -1f, 1f),
                Math.Clamp((float)((cy - winCy) / halfH), -1f, 1f));

            bool autoOrbit = Settings.auto || (_slidePlaying && Settings.slideInterval < 0.6f && Settings.slideOrbit);
            _motion.Step(dt, Settings.smooth, autoOrbit, false, 0f);
            _jelly.Step(dt);

            var entry = Gallery.Current;
            float aspect = entry.Width / (float)Math.Max(1, entry.Height);
            float b = Settings.flat ? 0f : Math.Clamp(_blend, 0f, 1f);
            float str = Settings.strength;
            float f = Settings.focus;
            var off = new Vector2(-_motion.Current.X * str * b + _jelly.X, -_motion.Current.Y * str * aspect * b);
            float zoom = -Settings.zoom * _motion.ZoomSignal(autoOrbit, false) * b + _jelly.Z;
            float fm = MathF.Max(f, 1f - f);
            float jPad = Settings.jelly * 0.08f * fm;
            float pad = Settings.flat ? 0f : MathF.Min(0.3f, str * fm * MathF.Max(1f, aspect) * 0.5f + Settings.zoom * fm * 0.5f + jPad + 0.002f);

            const float eps = 0.00004f;
            if (!_dirty &&
                Vector2.DistanceSquared(off, _lastOff) < eps * eps &&
                MathF.Abs(zoom - _lastZoom) < eps &&
                MathF.Abs(pad - _lastPad) < eps &&
                MathF.Abs(f - _lastFocus) < eps &&
                MathF.Abs(_jelly.Q - _lastQ) < eps &&
                Settings.invert == _lastInv &&
                Settings.showDepth == _lastShow)
                return false;

            _dirty = false;
            _lastOff = off; _lastZoom = zoom; _lastPad = pad; _lastFocus = f;
            _lastQ = _jelly.Q; _lastInv = Settings.invert; _lastShow = Settings.showDepth;

            Canvas.Offset = off;
            Canvas.Zoom = zoom;
            Canvas.Pad = pad;
            Canvas.FocusPlane = f;
            Canvas.Invert = Settings.invert;
            Canvas.ShowDepth = Settings.showDepth;
            Canvas.JellyQ = _jelly.Q;
            Canvas.InvalidateVisual();
            return true;
        }

        WindowEdge? HitResizeEdge(Point p)
        {
            if (_isFullscreen) return null;
            const double m = 10;
            double w = ClientSize.Width, h = ClientSize.Height;
            bool left = p.X <= m, right = p.X >= w - m;
            bool top = p.Y <= m, bottom = p.Y >= h - m;
            if (top && left) return WindowEdge.NorthWest;
            if (top && right) return WindowEdge.NorthEast;
            if (bottom && left) return WindowEdge.SouthWest;
            if (bottom && right) return WindowEdge.SouthEast;
            if (left) return WindowEdge.West;
            if (right) return WindowEdge.East;
            if (top) return WindowEdge.North;
            if (bottom) return WindowEdge.South;
            return null;
        }

        void OnPointerMoved(object sender, PointerEventArgs e)
        {
            if (_isFullscreen || _isDragging) return;
            var edge = HitResizeEdge(e.GetPosition(this));
            Cursor = edge switch
            {
                WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
                WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
                WindowEdge.West or WindowEdge.East => new Cursor(StandardCursorType.SizeWestEast),
                WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
                _ => Cursor.Default,
            };
        }

        void OnPointerPressed(object sender, PointerPressedEventArgs e)
        {
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowContextMenu();
                return;
            }
            if (props.IsLeftButtonPressed && !_isFullscreen)
            {
                if (e.Source is Button) return;
                var edge = HitResizeEdge(e.GetPosition(this));
                if (edge.HasValue)
                {
                    _isDragging = true;
                    BeginResizeDrag(edge.Value, e);
                }
                else
                {
                    _isDragging = true;
                    BeginMoveDrag(e);
                }
            }
        }

        void OnPointerWheelChanged(object sender, PointerWheelEventArgs e)
        {
            if (_isFullscreen || !HasImage) return;
            var entry = Gallery.Current;
            if (entry == null || entry.Width <= 0 || entry.Height <= 0) return;

            double curW = ClientSize.Width > 10 ? ClientSize.Width : Width;
            double curH = ClientSize.Height > 10 ? ClientSize.Height : Height;
            double aspect = entry.Width / (double)entry.Height;

            double factor = e.Delta.Y > 0 ? 1.12 : 1.0 / 1.12;
            double newW = Math.Clamp(curW * factor, 160, 2800);
            double newH = newW / aspect;
            if (newH < 160) { newH = 160; newW = newH * aspect; }

            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen != null)
            {
                double maxW = screen.WorkingArea.Width / screen.Scaling * 0.95;
                double maxH = screen.WorkingArea.Height / screen.Scaling * 0.95;
                double k = Math.Min(1.0, Math.Min(maxW / newW, maxH / newH));
                newW *= k;
                newH *= k;
            }

            double scale = RenderScaling;
            int dx = (int)Math.Round((curW - newW) * 0.5 * scale);
            int dy = (int)Math.Round((curH - newH) * 0.5 * scale);
            Width = Math.Round(newW);
            Height = Math.Round(newH);
            Position = new PixelPoint(Position.X + dx, Position.Y + dy);
            e.Handled = true;
            _dirty = true;
        }

        void UpdateHoldSwitch(float dt)
        {
            if (_holdDir == 0 || Gallery.Count < 2) return;
            _holdElapsed += dt;
            float threshold = _holdBurst ? 0.1f : 0.22f;
            if (_holdElapsed < threshold) return;

            _holdElapsed = 0f;
            _holdBurst = true;
            _slideElapsed = 0f;
            if (_holdDir > 0) Gallery.Next(kickDir: 0);
            else Gallery.Prev(kickDir: 0);
        }

        public static string FormatKeyGesture(Key key, KeyModifiers mods)
        {
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                return null;

            var parts = new List<string>();
            if (mods.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
            if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");

            string kName = key switch
            {
                Key.OemComma => ",",
                Key.OemPeriod => ".",
                Key.OemQuestion => "/",
                Key.OemMinus => "-",
                Key.OemPlus => "=",
                Key.Back => "Backspace",
                _ => key.ToString(),
            };
            parts.Add(kName);
            return string.Join("+", parts);
        }

        void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (_holdDir != 0 && e.Key == _holdKey)
            {
                _holdDir = 0;
                _holdBurst = false;
            }
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { HandleEscape(); e.Handled = true; return; }
            if (_slidePlaying && e.Key == Key.Up) { StepSlideSpeed(-1); e.Handled = true; return; }
            if (_slidePlaying && e.Key == Key.Down) { StepSlideSpeed(1); e.Handled = true; return; }

            var gesture = FormatKeyGesture(e.Key, e.KeyModifiers);
            if (string.IsNullOrEmpty(gesture)) return;

            // 查找匹配当前按键的命令
            string matched = null;
            foreach (var def in ShortcutCatalog.All)
            {
                var bind = Settings.GetShortcut(def.Id);
                if (!string.IsNullOrEmpty(bind) && string.Equals(bind, gesture, StringComparison.OrdinalIgnoreCase))
                {
                    matched = def.Id;
                    break;
                }
            }

            // 兼容 PageUp / PageDown 切图
            if (matched == null && e.KeyModifiers == KeyModifiers.None)
            {
                if (e.Key == Key.PageUp) matched = "prev";
                else if (e.Key == Key.PageDown) matched = "next";
            }
            if (matched == null) return;

            // 长按切图防卡死：忽略系统高频重复 KeyDown，交由 0.1s 计时器丝滑连切
            if (matched is "next" or "prev")
            {
                int dir = matched == "next" ? 1 : -1;
                if (_holdDir == dir && _holdKey == e.Key)
                {
                    e.Handled = true;
                    return;
                }
                _holdDir = dir;
                _holdKey = e.Key;
                _holdElapsed = 0f;
                _holdBurst = false;
                _slideElapsed = 0f;
                if (dir > 0) Gallery.Next(); else Gallery.Prev();
                e.Handled = true;
                return;
            }

            e.Handled = true;
            switch (matched)
            {
                case "first": if (Gallery.Count > 1) _ = Gallery.ShowAsync(0, -1); break;
                case "last": if (Gallery.Count > 1) _ = Gallery.ShowAsync(Gallery.Count - 1, 1); break;
                case "slideshow": ToggleSlideshow(); break;
                case "fullscreen": ToggleFullscreen(); break;
                case "gallery": OpenGallery(); break;
                case "favorite": ToggleFavorite(); break;
                case "rotateRight": _ = RotateCurrentAsync(1); break;
                case "rotateLeft": _ = RotateCurrentAsync(-1); break;
                case "flat": Settings.flat = !Settings.flat; OnSettingsChanged(false); break;
                case "openImages": _ = OpenImagesAsync(); break;
                case "openFolder": _ = OpenFolderAsync(); break;
                case "paste": PasteFromClipboard(); break;
                case "copyPath": _ = CopyPathAsync(); break;
                case "recycle": DeleteCurrent(); break;
                case "settings": OpenSettings(); break;
            }
        }

        void HandleEscape()
        {
            if (_galleryWin is { IsVisible: true }) { _galleryWin.Close(); return; }
            if (_settingsWin is { IsVisible: true }) { _settingsWin.Close(); return; }
            if (_slidePlaying) { ToggleSlideshow(); return; }
            if (_isFullscreen) { ToggleFullscreen(); return; }
            if (HasImage) CloseImage();
        }

        void ShowContextMenu()
        {
            string T(string k) => Localization.T(k);
            var recent = _history.Items.Where(h => File.Exists(h.Path)).Take(10)
                .Select(h => { var p = h.Path; return ContextMenuItem.Of(Path.GetFileName(p), () => OpenPaths(new[] { p })); }).ToList();
            if (recent.Count == 0) recent.Add(ContextMenuItem.Of(T("galleryEmpty"), null, enabled: false));

            var items = new List<ContextMenuItem>
            {
                ContextMenuItem.Of(T("openImg") + "…\tCtrl+O", () => _ = OpenImagesAsync()),
                ContextMenuItem.Of(T("openDir") + "…\tCtrl+Shift+O", () => _ = OpenFolderAsync()),
                ContextMenuItem.Of(T("paste") + "\tCtrl+V", PasteFromClipboard),
                ContextMenuItem.Sub(T("recentMenu"), recent),
                ContextMenuItem.Sep(),
            };

            if (HasImage)
            {
                bool fav = _albums.IsFavorite(CurrentPath);
                var albumChildren = _albums.Albums.Select(a =>
                {
                    var album = a;
                    var path = CurrentPath;
                    return ContextMenuItem.Of(album.Name, () => { _albums.Toggle(album, path); ShowToast($"已更新相册：{album.Name}"); }, _albums.Contains(album, path), path != null);
                }).ToList();
                if (albumChildren.Count == 0)
                    albumChildren.Add(ContextMenuItem.Of("（先在图库中新建相册）", OpenGallery));

                items.AddRange(new[]
                {
                    ContextMenuItem.Of((fav ? "★ " : "☆ ") + T("favorite") + "\tS", ToggleFavorite, fav, CurrentPath != null),
                    ContextMenuItem.Sub(T("addToAlbum"), albumChildren),
                    ContextMenuItem.Of(T("rotateRight") + "\tR", () => _ = RotateCurrentAsync(1), enabled: CurrentPath != null),
                    ContextMenuItem.Of(T("rotateLeft") + "\tShift+R", () => _ = RotateCurrentAsync(-1), enabled: CurrentPath != null),
                    ContextMenuItem.Sep(),
                    ContextMenuItem.Of(T("reveal"), () => { if (CurrentPath != null) _fileOps.Reveal(CurrentPath); }, enabled: CurrentPath != null),
                    ContextMenuItem.Of(T("copyPath") + "\tCtrl+Shift+C", () => _ = CopyPathAsync(), enabled: CurrentPath != null),
                    ContextMenuItem.Of(T("recycle") + "\tDel", DeleteCurrent, enabled: CurrentPath != null),
                    ContextMenuItem.Sep(),
                    ContextMenuItem.Of(T(_slidePlaying ? "slideshowPause" : "slideshowPlay") + "\tSpace", ToggleSlideshow, _slidePlaying, Gallery.Count > 1),
                    ContextMenuItem.Of(T("gallery") + "\tG", OpenGallery),
                    ContextMenuItem.Of(T("fullscreen") + "\tF11", ToggleFullscreen, _isFullscreen),
                    ContextMenuItem.Sep(),
                    ContextMenuItem.Of(T("flat"), () => { Settings.flat = !Settings.flat; OnSettingsChanged(false); }, Settings.flat),
                    ContextMenuItem.Sub(T("depthMap"), new List<ContextMenuItem>
                    {
                        ContextMenuItem.Of(T("showDepth"), () => { Settings.showDepth = !Settings.showDepth; _dirty = true; }, Settings.showDepth),
                        ContextMenuItem.Of(T("loadDepth") + "…", () => _ = LoadCustomDepthAsync()),
                    }),
                    ContextMenuItem.Sep(),
                    ContextMenuItem.Of(T("closeImage") + "\tEsc", CloseImage),
                });
            }
            else
            {
                items.Add(ContextMenuItem.Of(T("gallery") + "\tG", OpenGallery));
                items.Add(ContextMenuItem.Of(T("fullscreen") + "\tF11", ToggleFullscreen, _isFullscreen));
                items.Add(ContextMenuItem.Sep());
            }

            items.Add(ContextMenuItem.Of(T("settings") + "…\tCtrl+,", OpenSettings));
            items.Add(ContextMenuItem.Of(T("quit") + "\tAlt+F4", Close));

            _contextMenu.Show(Hwnd, items);
        }

        public void OnSettingsChanged(bool reprocessDepth)
        {
            Topmost = Settings.topmost;
            _estimator.Speed = Settings.aiSpeed;
            _jelly.SetPreset(Presets.FindAnim(Settings.animKey));
            _settingsStore.Save(Settings);
            _dirty = true;
            if (reprocessDepth) _ = Gallery.ReprocessCurrentDepthAsync();
        }

        void ToggleFavorite()
        {
            if (CurrentPath == null) return;
            bool on = _albums.ToggleFavorite(CurrentPath);
            ShowToast(on ? "★ 已收藏" : "☆ 已取消收藏");
            UpdateToolbarIcons();
        }

        async Task RotateCurrentAsync(int quarterTurns)
        {
            try
            {
                var cur = Gallery.Current;
                if (cur == null) return;
                int r;
                if (CurrentPath != null)
                {
                    r = _albums.Rotate(CurrentPath, quarterTurns);
                }
                else
                {
                    r = ((cur.Item.Rotation + quarterTurns) % 4 + 4) % 4;
                }
                await Gallery.ReloadCurrentRotationAsync(r);
            }
            catch (Exception ex)
            {
                AppLog.Error("旋转图片异常：" + ex);
                ShowToast("旋转失败：" + ex.Message);
            }
        }

        async Task CopyPathAsync()
        {
            if (CurrentPath == null || Clipboard == null) return;
            await Clipboard.SetTextAsync(CurrentPath);
            ShowToast(Localization.T("copied"));
        }

        void DeleteCurrent()
        {
            var path = CurrentPath;
            if (path == null) return;
            if (!_fileOps.MoveToRecycleBin(Hwnd, path)) return;
            _albums.OnDeleted(path);
            _history.Remove(path);
            var remaining = Gallery.Entries.Select(e => e.Item).Where(i => !string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (remaining.Count == 0) CloseImage();
            else Gallery.SetItems(remaining, Math.Min(Gallery.ShownIndex, remaining.Count - 1));
        }

        async Task LoadCustomDepthAsync()
        {
            var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localization.T("loadDepth"),
                AllowMultiple = false,
            });
            var f = res.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(f))
            {
                await Gallery.LoadCustomDepthAsync(f);
                ShowToast("已载入自定义深度图");
            }
        }

        void CloseImage()
        {
            if (_slidePlaying) ToggleSlideshow();
            Gallery.SetItems(new List<ImageItem>());
            Canvas.ColorImage = null;
            Canvas.DepthImage = null;
            Canvas.IsVisible = false;
            HoverOverlay.IsVisible = false;
            EmptyCard.IsVisible = true;
            Title = "Jelly3D";
            Settings.lastPaths = null;
            Settings.lastImage = null;
            _settingsStore.Save(Settings);
        }

        void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen)
            {
                _savedPos = Position;
                _savedSize = new Size(ClientSize.Width > 10 ? ClientSize.Width : Width,
                                      ClientSize.Height > 10 ? ClientSize.Height : Height);
                WindowState = WindowState.FullScreen;
                FullscreenBg.IsVisible = true;
                FullscreenToolbar.IsVisible = HasImage;
                Canvas.FitAspect = true;
            }
            else
            {
                FullscreenBg.IsVisible = false;
                FullscreenToolbar.IsVisible = false;
                Canvas.FitAspect = false;
                WindowState = WindowState.Normal;
                // 等 Windows 完成 Normal 状态切换后再恢复精确尺寸和当前图片比例
                Dispatcher.UIThread.Post(() =>
                {
                    Width = Math.Max(160, _savedSize.Width);
                    Height = Math.Max(160, _savedSize.Height);
                    Position = _savedPos;
                    var cur = Gallery.Current;
                    if (cur != null && cur.Width > 0 && cur.Height > 0)
                        FitWindowToImage(cur.Width, cur.Height);
                    _dirty = true;
                }, DispatcherPriority.Loaded);
            }
            _dirty = true;
        }

        void ToggleSlideshow()
        {
            if (!_slidePlaying && Gallery.Count < 2) return;
            _slidePlaying = !_slidePlaying;
            _slideElapsed = 0;
            ShowToast((_slidePlaying ? "⏵ 幻灯片 " : "⏸ 暂停 ") + $"{Settings.slideInterval:0.#}s");
            UpdateToolbarIcons();
        }

        void StepSlideSpeed(int dir)
        {
            int i = Array.FindIndex(SlideSpeeds, s => s >= Settings.slideInterval - 0.001f);
            if (i < 0) i = SlideSpeeds.Length - 1;
            i = Math.Clamp(i + dir, 0, SlideSpeeds.Length - 1);
            Settings.slideInterval = SlideSpeeds[i];
            _settingsStore.Save(Settings);
            ShowToast($"幻灯片间隔：{Settings.slideInterval:0.#}s");
        }

        void UpdateSlideshow(float dt)
        {
            if (!_slidePlaying || Gallery.Count < 2) return;
            float interval = Math.Max(0.1f, Settings.slideInterval);
            _slideElapsed += dt;
            if (_slideElapsed < interval) return;

            int cur = Gallery.ShownIndex, n = Gallery.Count, next;
            if (Settings.slideRandom)
            {
                next = _rng.Next(n - 1);
                if (next >= cur) next++;
            }
            else
            {
                next = cur + 1;
                if (next >= n)
                {
                    if (!Settings.slideLoop) { ToggleSlideshow(); return; }
                    next = 0;
                }
            }
            if (Gallery.StateOf(next) != DepthState.Ready) return;
            _slideElapsed = 0;
            _ = Gallery.ShowAsync(next, Settings.slideTransition ? 1 : 0);
        }

        void UpdateToolbarIcons()
        {
            TbSlide.Content = _slidePlaying ? "⏸" : "⏵";
            TbFav.Content = _albums.IsFavorite(CurrentPath) ? "★" : "☆";
        }

        public void ShowToast(string msg, double seconds = 1.8)
        {
            ToastText.Text = msg;
            ToastBanner.IsVisible = true;
            _toastUntil = _clock.Elapsed.TotalSeconds + seconds;
        }

        void OpenSettings()
        {
            if (_settingsWin is { IsVisible: true }) { _settingsWin.Activate(); return; }
            _settingsWin = new SettingsWindow(this);
            _settingsWin.Closed += (_, _) => _settingsWin = null;
            _settingsWin.Show(this);
        }

        void OpenGallery()
        {
            if (_galleryWin is { IsVisible: true }) { _galleryWin.Activate(); return; }
            _galleryWin = new GalleryWindow(this);
            _galleryWin.Closed += (_, _) => _galleryWin = null;
            _galleryWin.Show(this);
        }
    }
}
