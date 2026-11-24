using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Jelly3D.Desktop.Services;

namespace Jelly3D.Desktop.Views
{
    /// <summary>
    /// 参考原 Unity GalleryPanel.cs 与 ImageGlass 缩略图架构：
    /// 四个标签页（当前 / 收藏 / 相册 / 最近），支持异步缩略图网格 + 磁盘缓存 + 3D/收藏徽章 + 排序 + 搜索。
    /// </summary>
    public partial class GalleryWindow : Window
    {
        public enum Tab { Current, Favorites, Albums, Recent }

        static readonly SortMode[] SortModes = { SortMode.Name, SortMode.Taken, SortMode.Modified, SortMode.Size };

        readonly MainWindow _owner;
        readonly ThumbnailService _thumbs;
        CancellationTokenSource _loadCts = new();
        Tab _tab = Tab.Current;
        bool _silent;

        public GalleryWindow() { InitializeComponent(); }

        public GalleryWindow(MainWindow owner)
        {
            _owner = owner;
            _thumbs = owner.Thumbnails;
            InitializeComponent();

            HeaderBar.PointerPressed += (_, e) =>
            {
                if (e.Source is not Button && e.Source is not TextBox && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    BeginMoveDrag(e);
            };

            _silent = true;
            SortBox.ItemsSource = new[] { "文件名", "拍摄时间", "修改时间", "文件大小" };
            SortBox.SelectedIndex = Math.Max(0, Array.IndexOf(SortModes, _owner.Settings.sortMode));
            DescCheck.IsChecked = _owner.Settings.sortDesc;
            _silent = false;

            TabCurrent.Click += (_, _) => SetTab(Tab.Current);
            TabFavorites.Click += (_, _) => SetTab(Tab.Favorites);
            TabAlbums.Click += (_, _) => SetTab(Tab.Albums);
            TabRecent.Click += (_, _) => SetTab(Tab.Recent);

            SearchBox.TextChanged += (_, _) => Rebuild();
            SortBox.SelectionChanged += (_, _) => { if (!_silent) ApplySort(); };
            DescCheck.IsCheckedChanged += (_, _) => { if (!_silent) ApplySort(); };

            NewAlbumBtn.Click += (_, _) =>
            {
                NewAlbumRow.IsVisible = true;
                SortBar.IsVisible = false;
                NewAlbumInput.Text = "";
                NewAlbumInput.Focus();
            };
            CancelAlbumBtn.Click += (_, _) => { NewAlbumRow.IsVisible = false; };
            ConfirmAlbumBtn.Click += (_, _) => CreateAlbum();
            NewAlbumInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) CreateAlbum(); };

            ClearRecentBtn.Click += (_, _) =>
            {
                _owner.History.Clear();
                _owner.History.Save();
                Rebuild();
            };

            Closing += (_, _) => CancelPendingLoads();
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    if (NewAlbumRow.IsVisible) NewAlbumRow.IsVisible = false;
                    else Close();
                }
            }, RoutingStrategies.Tunnel);
            SetTab(Tab.Current);
        }

        void CreateAlbum()
        {
            var name = (NewAlbumInput.Text ?? "").Trim();
            if (name.Length > 0)
            {
                _owner.Albums.Create(name);
                NewAlbumRow.IsVisible = false;
                Rebuild();
            }
        }

        void ApplySort()
        {
            if (SortBox.SelectedIndex < 0) return;
            _owner.Settings.sortMode = SortModes[SortBox.SelectedIndex];
            _owner.Settings.sortDesc = DescCheck.IsChecked == true;
            _owner.OnSettingsChanged(false);

            var curPath = _owner.Gallery.Current?.Item.FilePath;
            var items = _owner.Gallery.Entries.Select(e => e.Item).ToList();
            if (_owner.Settings.sortMode is SortMode.Taken or SortMode.Modified or SortMode.Size)
                foreach (var it in items) ImageCollector.LoadMeta(it);

            ImageSorter.Sort(items, _owner.Settings.sortMode, _owner.Settings.sortDesc);
            int newIdx = curPath != null
                ? Math.Max(0, items.FindIndex(i => string.Equals(i.FilePath, curPath, StringComparison.OrdinalIgnoreCase)))
                : 0;
            _owner.Gallery.SetItems(items, newIdx);
            Rebuild();
        }

        void SetTab(Tab tab)
        {
            _tab = tab;
            TabCurrent.Classes.Set("active", tab == Tab.Current);
            TabFavorites.Classes.Set("active", tab == Tab.Favorites);
            TabAlbums.Classes.Set("active", tab == Tab.Albums);
            TabRecent.Classes.Set("active", tab == Tab.Recent);

            NewAlbumRow.IsVisible = false;
            SortBar.IsVisible = tab == Tab.Current;
            NewAlbumBtn.IsVisible = tab == Tab.Albums;
            ClearRecentBtn.IsVisible = tab == Tab.Recent;
            SubBar.IsVisible = tab is Tab.Current or Tab.Albums;

            TabCurrent.Content = _owner.Gallery.Count > 0 ? $"当前 ({_owner.Gallery.Count})" : "当前";
            Rebuild();
        }

        void CancelPendingLoads()
        {
            try { _loadCts.Cancel(); _loadCts.Dispose(); } catch { }
            _loadCts = new CancellationTokenSource();
        }

        void Rebuild()
        {
            CancelPendingLoads();
            var ct = _loadCts.Token;
            TilePanel.Children.Clear();
            string q = (SearchBox.Text ?? "").Trim();
            bool Match(string s) => string.IsNullOrEmpty(q) || (s != null && s.Contains(q, StringComparison.OrdinalIgnoreCase));

            int shown = 0;

            switch (_tab)
            {
                case Tab.Current:
                {
                    var entries = _owner.Gallery.Entries;
                    int curIdx = _owner.Gallery.ShownIndex;
                    for (int i = 0; i < Math.Min(entries.Count, 1200); i++)
                    {
                        var e = entries[i];
                        if (!Match(e.Item.DisplayName)) continue;
                        int idx = i;
                        bool isReady = e.State == DepthState.Ready || (e.CacheKey != null && _owner.Cache.Has(e.CacheKey));
                        bool isFav = _owner.Albums.IsFavorite(e.Item.FilePath);
                        var tile = CreateTile(
                            e.Item.DisplayName,
                            e.Item.FilePath,
                            e.CacheKey,
                            e.Item.Rotation,
                            isCurrent: i == curIdx,
                            isReady: isReady,
                            isFav: isFav,
                            subtitle: null,
                            onClick: () => _ = _owner.Gallery.ShowAsync(idx, 0),
                            ct: ct);
                        TilePanel.Children.Add(tile);
                        shown++;
                    }
                    break;
                }

                case Tab.Favorites:
                {
                    foreach (var path in _owner.Albums.Favorites.Where(File.Exists).Take(800))
                    {
                        var name = Path.GetFileName(path);
                        if (!Match(name)) continue;
                        var p = path;
                        int rot = _owner.Albums.RotationOf(p);
                        var key = DepthCache.KeyFor(p, rot);
                        var tile = CreateTile(
                            name, p, key, rot,
                            isCurrent: string.Equals(_owner.Gallery.Current?.Item.FilePath, p, StringComparison.OrdinalIgnoreCase),
                            isReady: _owner.Cache.Has(key),
                            isFav: true,
                            subtitle: null,
                            onClick: () => _owner.OpenPaths(new[] { p }),
                            ct: ct);
                        TilePanel.Children.Add(tile);
                        shown++;
                    }
                    break;
                }

                case Tab.Albums:
                {
                    foreach (var album in _owner.Albums.Albums)
                    {
                        if (!Match(album.Name)) continue;
                        var a = album;
                        var cover = a.Paths.FirstOrDefault(File.Exists);
                        int rot = cover != null ? _owner.Albums.RotationOf(cover) : 0;
                        var key = cover != null ? DepthCache.KeyFor(cover, rot) : null;
                        var tile = CreateTile(
                            a.Name, cover, key, rot,
                            isCurrent: false,
                            isReady: false,
                            isFav: false,
                            subtitle: $"{a.Paths.Count} 张",
                            onClick: () =>
                            {
                                var valid = a.Paths.Where(File.Exists).ToList();
                                if (valid.Count > 0) _owner.OpenPaths(valid);
                                else _owner.ShowToast("该相册暂无图片");
                            },
                            ct: ct);
                        TilePanel.Children.Add(tile);
                        shown++;
                    }
                    break;
                }

                case Tab.Recent:
                {
                    foreach (var h in _owner.History.Items.Where(x => File.Exists(x.Path)).Take(400))
                    {
                        var name = h.Name ?? Path.GetFileName(h.Path);
                        if (!Match(name)) continue;
                        var p = h.Path;
                        int rot = _owner.Albums.RotationOf(p);
                        var key = h.Key ?? DepthCache.KeyFor(p, rot);
                        var tile = CreateTile(
                            name, p, key, rot,
                            isCurrent: string.Equals(_owner.Gallery.Current?.Item.FilePath, p, StringComparison.OrdinalIgnoreCase),
                            isReady: _owner.Cache.Has(key),
                            isFav: _owner.Albums.IsFavorite(p),
                            subtitle: h.Time.ToString("MM-dd HH:mm"),
                            onClick: () => _owner.OpenPaths(new[] { p }),
                            ct: ct);
                        TilePanel.Children.Add(tile);
                        shown++;
                    }
                    break;
                }
            }

            EmptyText.IsVisible = shown == 0;
            CountText.Text = $"共 {shown} 项";
        }

        Control CreateTile(
            string title, string filePath, string cacheKey, int rotation,
            bool isCurrent, bool isReady, bool isFav, string subtitle,
            Action onClick, CancellationToken ct)
        {
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var imgContainer = new Border
            {
                Width = 164,
                Height = 128,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.Parse("#FF1B202C")),
                Child = img,
            };

            var imgGrid = new Grid();
            imgGrid.Children.Add(imgContainer);

            // 左上角 3D 就绪徽章
            if (isReady)
            {
                imgGrid.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#CC10B981")),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(6),
                    Child = new TextBlock { Text = "3D", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Brushes.White }
                });
            }

            // 右上角收藏星标
            if (isFav)
            {
                imgGrid.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#AA11131A")),
                    CornerRadius = new CornerRadius(10),
                    Width = 22,
                    Height = 22,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(6),
                    Child = new TextBlock
                    {
                        Text = "★",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Color.Parse("#FFFBBF24")),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    }
                });
            }

            var labelStack = new StackPanel { Spacing = 2, Margin = new Thickness(2, 7, 2, 0) };
            labelStack.Children.Add(new TextBlock
            {
                Text = title ?? "",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#E6ECF8")),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 160,
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                labelStack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.Parse("#7C87A2")),
                });
            }

            var content = new StackPanel();
            content.Children.Add(imgGrid);
            content.Children.Add(labelStack);

            var card = new Border
            {
                Width = 178,
                Padding = new Thickness(7),
                Margin = new Thickness(0, 0, 12, 12),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.Parse(isCurrent ? "#FF1D2942" : "#FF171B25")),
                BorderBrush = new SolidColorBrush(Color.Parse(isCurrent ? "#FF3B82F6" : "#1CFFFFFF")),
                BorderThickness = new Thickness(isCurrent ? 1.5 : 1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = content,
            };

            if (!string.IsNullOrEmpty(filePath))
                ToolTip.SetTip(card, filePath);

            card.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                {
                    onClick?.Invoke();
                    // 点当前图后立刻刷新高亮
                    if (_tab == Tab.Current)
                        Dispatcher.UIThread.Post(Rebuild, DispatcherPriority.Background);
                }
            };

            // 异步加载缩略图
            if (!string.IsNullOrEmpty(filePath))
            {
                if (_thumbs.TryGetCached(cacheKey ?? filePath, out var cached))
                {
                    img.Source = cached;
                }
                else
                {
                    _ = Task.Run(async () =>
                    {
                        var bmp = await _thumbs.GetAsync(filePath, cacheKey, rotation, ct);
                        if (bmp != null && !ct.IsCancellationRequested)
                            Dispatcher.UIThread.Post(() => img.Source = bmp);
                    }, ct);
                }
            }

            return card;
        }
    }
}
