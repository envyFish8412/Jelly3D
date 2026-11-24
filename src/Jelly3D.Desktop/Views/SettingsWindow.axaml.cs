using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Jelly3D.Desktop.Views
{
    public partial class SettingsWindow : Window
    {
        readonly MainWindow _owner;
        readonly List<(Button btn, string key)> _depthBtns = new();
        readonly List<(Button btn, string key)> _animBtns = new();
        readonly List<(Button btn, float sec)> _speedBtns = new();
        readonly List<(Button btn, int speed)> _aiSpeedBtns = new();
        readonly Dictionary<string, Button> _shortcutBtns = new();
        string _recordingId;
        bool _loading;

        public SettingsWindow() { InitializeComponent(); }

        public SettingsWindow(MainWindow owner)
        {
            _owner = owner;
            InitializeComponent();

            BuildPillGroups();
            BuildShortcutRows();
            LangBox.ItemsSource = Localization.Languages.Select(l => Localization.NativeNames[l]).ToList();

            WireNav();
            LoadValues();
            WireEvents();

            SizeChanged += (_, e) =>
            {
                ParallaxSliderGrid.Columns = e.NewSize.Width >= 900 ? 3 : 2;
            };

            DragTitleBar.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
            };
            SidebarBorder.PointerPressed += (_, e) =>
            {
                if (e.Source is not Button && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
            };
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (_recordingId != null)
                {
                    e.Handled = true;
                    if (e.Key == Key.Escape)
                    {
                        _recordingId = null;
                        RefreshShortcutButtons();
                        return;
                    }
                    var gesture = MainWindow.FormatKeyGesture(e.Key, e.KeyModifiers);
                    if (!string.IsNullOrEmpty(gesture))
                    {
                        _owner.Settings.SetShortcut(_recordingId, gesture);
                        _owner.OnSettingsChanged(false);
                        _recordingId = null;
                        RefreshShortcutButtons();
                    }
                    return;
                }
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            }, RoutingStrategies.Tunnel);
        }

        void BuildShortcutRows()
        {
            ShortcutListPanel.Children.Clear();
            _shortcutBtns.Clear();

            foreach (var def in ShortcutCatalog.All)
            {
                var id = def.Id;
                var row = new Border
                {
                    Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF131722")),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 7),
                    BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#14FFFFFF")),
                    BorderThickness = new Thickness(1),
                };

                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                grid.Children.Add(new TextBlock
                {
                    Text = def.Label,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#DCE3F2")),
                    FontSize = 13,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                });

                var bindBtn = new Button
                {
                    MinWidth = 110,
                    MinHeight = 30,
                    Padding = new Thickness(12, 4),
                    Margin = new Thickness(8, 0, 6, 0),
                };
                bindBtn.Classes.Add("pill");
                Grid.SetColumn(bindBtn, 1);
                bindBtn.Click += (_, _) =>
                {
                    _recordingId = _recordingId == id ? null : id;
                    RefreshShortcutButtons();
                };
                _shortcutBtns[id] = bindBtn;
                grid.Children.Add(bindBtn);

                var delBtn = new Button
                {
                    Content = "✕",
                    Width = 30,
                    Height = 30,
                    MinHeight = 30,
                    Padding = new Thickness(0),
                };
                delBtn.Classes.Add("pill");
                Grid.SetColumn(delBtn, 2);
                delBtn.Click += (_, _) =>
                {
                    if (_recordingId == id) _recordingId = null;
                    _owner.Settings.SetShortcut(id, "");
                    _owner.OnSettingsChanged(false);
                    RefreshShortcutButtons();
                };
                grid.Children.Add(delBtn);

                row.Child = grid;
                ShortcutListPanel.Children.Add(row);
            }

            ResetShortcutsBtn.Click += (_, _) =>
            {
                _recordingId = null;
                _owner.Settings.ResetShortcuts();
                _owner.OnSettingsChanged(false);
                RefreshShortcutButtons();
            };

            RefreshShortcutButtons();
        }

        void RefreshShortcutButtons()
        {
            foreach (var (id, btn) in _shortcutBtns)
            {
                bool rec = _recordingId == id;
                var val = _owner.Settings.GetShortcut(id);
                btn.Content = rec ? "请按新快捷键..." : (string.IsNullOrEmpty(val) ? "未设置" : val);
                btn.Classes.Set("selected", rec);
            }
        }

        void BuildPillGroups()
        {
            foreach (var p in Presets.Depth)
            {
                var key = p.Key;
                var btn = new Button { Content = Localization.PresetName("D", key), Margin = new Thickness(0, 0, 8, 8) };
                btn.Classes.Add("pill");
                btn.Click += (_, _) =>
                {
                    if (_loading) return;
                    bool reprocess = Presets.ApplyDepth(_owner.Settings, p);
                    LoadValues();
                    _owner.OnSettingsChanged(reprocess);
                };
                _depthBtns.Add((btn, key));
                DepthPresetPanel.Children.Add(btn);
            }

            foreach (var p in Presets.Anim)
            {
                var key = p.Key;
                var btn = new Button { Content = Localization.PresetName("P", key), Margin = new Thickness(0, 0, 8, 8) };
                btn.Classes.Add("pill");
                btn.Click += (_, _) =>
                {
                    if (_loading) return;
                    _owner.Settings.animKey = key;
                    RefreshPills();
                    _owner.OnSettingsChanged(false);
                };
                _animBtns.Add((btn, key));
                AnimPresetPanel.Children.Add(btn);
            }

            foreach (var sec in MainWindow.SlideSpeeds)
            {
                var v = sec;
                var btn = new Button { Content = v < 0.6f ? $"{v:0.#}s 连播" : $"{v:0.#}s", Margin = new Thickness(0, 0, 8, 8) };
                btn.Classes.Add("pill");
                btn.Click += (_, _) =>
                {
                    if (_loading) return;
                    _owner.Settings.slideInterval = v;
                    LoadValues();
                    _owner.OnSettingsChanged(false);
                };
                _speedBtns.Add((btn, v));
                SlideSpeedPanel.Children.Add(btn);
            }

            var aiLabels = new[] { (1, "省电（静音）"), (2, "均衡（推荐）"), (3, "最快（全速）") };
            foreach (var (spd, label) in aiLabels)
            {
                var v = spd;
                var btn = new Button { Content = label };
                btn.Classes.Add("pill");
                btn.Click += (_, _) =>
                {
                    if (_loading) return;
                    _owner.Settings.aiSpeed = v;
                    RefreshPills();
                    _owner.OnSettingsChanged(false);
                };
                _aiSpeedBtns.Add((btn, v));
                AiSpeedPanel.Children.Add(btn);
            }
        }

        void WireNav()
        {
            var navs = new (Button btn, Control page)[]
            {
                (Nav3D, Page3D),
                (NavAnim, PageAnim),
                (NavGeneral, PageGeneral),
                (NavAbout, PageAbout),
            };
            foreach (var (btn, page) in navs)
            {
                btn.Click += (_, _) =>
                {
                    foreach (var (b, p) in navs)
                    {
                        b.Classes.Set("active", b == btn);
                        p.IsVisible = p == page;
                    }
                };
            }
        }

        void LoadValues()
        {
            _loading = true;
            var s = _owner.Settings;

            LangBox.SelectedIndex = Math.Max(0, Array.IndexOf(Localization.Languages, Localization.Current));

            StrengthSlider.Value = s.strength;
            ZoomSlider.Value = s.zoom;
            FocusSlider.Value = s.focus;
            ContrastSlider.Value = s.contrast;
            BlurSlider.Value = s.blur;
            InvertToggle.IsChecked = s.invert;
            AutoToggle.IsChecked = s.auto;
            FlatToggle.IsChecked = s.flat;
            ShowDepthToggle.IsChecked = s.showDepth;

            JellySlider.Value = s.jelly;
            SmoothSlider.Value = s.smooth;
            SlideSlider.Value = s.slideInterval;
            SlideRandomToggle.IsChecked = s.slideRandom;
            SlideLoopToggle.IsChecked = s.slideLoop;
            SlideTransToggle.IsChecked = s.slideTransition;
            SlideOrbitToggle.IsChecked = s.slideOrbit;

            TopmostToggle.IsChecked = s.topmost;
            RestoreToggle.IsChecked = s.restoreSession;
            BgAllToggle.IsChecked = s.backgroundAll;

            RefreshPills();
            UpdateLabels();
            UpdateCacheText();

            var dev = string.IsNullOrEmpty(_owner.Estimator.DeviceName) ? "初始化中..." : _owner.Estimator.DeviceName;
            SidebarAiBadge.Text = dev;
            AboutDetailText.Text =
                $"渲染架构：Avalonia UI + SkiaSharp SkSL GPU 硬件加速\n" +
                $"AI 深度模型：Depth Anything V2 Small (ONNX Runtime · {dev})\n" +
                $"数据共享目录：{AppPaths.DataDir}（桌面版与未来 Steam VR DLC 互通）";
            _loading = false;
        }

        void RefreshPills()
        {
            var s = _owner.Settings;
            foreach (var (b, k) in _depthBtns) b.Classes.Set("selected", s.depthKey == k);
            foreach (var (b, k) in _animBtns) b.Classes.Set("selected", s.animKey == k);
            foreach (var (b, v) in _speedBtns) b.Classes.Set("selected", MathF.Abs(s.slideInterval - v) < 0.02f);
            foreach (var (b, v) in _aiSpeedBtns) b.Classes.Set("selected", s.aiSpeed == v);
        }

        void UpdateLabels()
        {
            var s = _owner.Settings;
            StrengthVal.Text = $"{s.strength:0.000}";
            ZoomVal.Text = $"{s.zoom:0.00}";
            FocusVal.Text = $"{s.focus:0.00}";
            ContrastVal.Text = $"{s.contrast:0.00}";
            BlurVal.Text = $"{s.blur:0.#}";
            JellyVal.Text = $"{s.jelly:0.00}";
            SmoothVal.Text = $"{s.smooth:0.00}";
            SlideVal.Text = $"{s.slideInterval:0.#}s";
        }

        void UpdateCacheText()
        {
            double mb = _owner.Cache.SizeBytes() / (1024.0 * 1024.0);
            CacheSizeText.Text = $"磁盘深度缓存：{mb:0.1} MB";
            CachePathText.Text = _owner.Cache.Directory;
        }

        void WireEvents()
        {
            LangBox.SelectionChanged += (_, _) =>
            {
                if (_loading || LangBox.SelectedIndex < 0) return;
                var code = Localization.Languages[LangBox.SelectedIndex];
                _owner.Settings.lang = code;
                Localization.SetLanguage(code);
                _owner.ApplyLocalization();
                _owner.OnSettingsChanged(false);
            };

            StrengthSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.strength = (float)StrengthSlider.Value; _owner.Settings.depthKey = Presets.Custom; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(false); } };
            ZoomSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.zoom = (float)ZoomSlider.Value; _owner.Settings.depthKey = Presets.Custom; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(false); } };
            FocusSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.focus = (float)FocusSlider.Value; _owner.Settings.depthKey = Presets.Custom; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(false); } };
            ContrastSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.contrast = (float)ContrastSlider.Value; _owner.Settings.depthKey = Presets.Custom; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(true); } };
            BlurSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.blur = (float)BlurSlider.Value; _owner.Settings.depthKey = Presets.Custom; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(true); } };

            InvertToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.invert = InvertToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            AutoToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.auto = AutoToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            FlatToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.flat = FlatToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            ShowDepthToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.showDepth = ShowDepthToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };

            JellySlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.jelly = (float)JellySlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            SmoothSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.smooth = (float)SmoothSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            SlideSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.slideInterval = MathF.Round((float)SlideSlider.Value * 10f) / 10f; RefreshPills(); UpdateLabels(); _owner.OnSettingsChanged(false); } };

            SlideRandomToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideRandom = SlideRandomToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            SlideLoopToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideLoop = SlideLoopToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            SlideTransToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideTransition = SlideTransToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            SlideOrbitToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideOrbit = SlideOrbitToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };

            TopmostToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.topmost = TopmostToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            RestoreToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.restoreSession = RestoreToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };
            BgAllToggle.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.backgroundAll = BgAllToggle.IsChecked == true; _owner.OnSettingsChanged(false); } };

            ClearCacheBtn.Click += (_, _) =>
            {
                _owner.Cache.Clear();
                UpdateCacheText();
                _owner.ShowToast("已清除深度缓存");
            };
        }
    }
}
