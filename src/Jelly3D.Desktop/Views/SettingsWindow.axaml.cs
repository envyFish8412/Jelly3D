using System;
using System.Linq;
using Avalonia.Controls;

namespace Jelly3D.Desktop.Views
{
    public partial class SettingsWindow : Window
    {
        readonly MainWindow _owner;
        bool _loading;

        public SettingsWindow() { InitializeComponent(); }

        public SettingsWindow(MainWindow owner)
        {
            _owner = owner;
            InitializeComponent();

            DepthPresetBox.ItemsSource = Presets.Depth.Select(p => $"{Localization.PresetName("D", p.Key)} ({p.Key})").ToList();
            AnimPresetBox.ItemsSource = Presets.Anim.Select(p => $"{Localization.PresetName("P", p.Key)} ({p.Key})").ToList();
            LangBox.ItemsSource = Localization.Languages.Select(l => Localization.NativeNames[l]).ToList();

            LoadValues();
            WireEvents();
        }

        void LoadValues()
        {
            _loading = true;
            var s = _owner.Settings;

            DepthPresetBox.SelectedIndex = Math.Max(0, Array.FindIndex(Presets.Depth, p => p.Key == s.depthKey));
            AnimPresetBox.SelectedIndex = Math.Max(0, Array.FindIndex(Presets.Anim, p => p.Key == s.animKey));
            LangBox.SelectedIndex = Math.Max(0, Array.IndexOf(Localization.Languages, Localization.Current));

            StrengthSlider.Value = s.strength;
            ZoomSlider.Value = s.zoom;
            FocusSlider.Value = s.focus;
            ContrastSlider.Value = s.contrast;
            BlurSlider.Value = s.blur;
            InvertCheck.IsChecked = s.invert;
            AutoCheck.IsChecked = s.auto;
            FlatCheck.IsChecked = s.flat;
            ShowDepthCheck.IsChecked = s.showDepth;

            JellySlider.Value = s.jelly;
            SmoothSlider.Value = s.smooth;
            SlideSlider.Value = s.slideInterval;
            SlideRandomCheck.IsChecked = s.slideRandom;
            SlideLoopCheck.IsChecked = s.slideLoop;
            SlideTransCheck.IsChecked = s.slideTransition;

            TopmostCheck.IsChecked = s.topmost;
            RestoreCheck.IsChecked = s.restoreSession;
            BgAllCheck.IsChecked = s.backgroundAll;
            AiSpeedSlider.Value = s.aiSpeed;

            UpdateLabels();
            UpdateCacheText();
            AboutText.Text = $"Jelly3D Windows Native\n渲染：Avalonia + SkiaSharp SkSL\nAI：{_owner.Estimator.DeviceName} (Depth Anything V2 Small)";
            _loading = false;
        }

        void UpdateLabels()
        {
            var s = _owner.Settings;
            StrengthLabel.Text = $"视差强度：{s.strength:0.000}";
            ZoomLabel.Text = $"推拉深度：{s.zoom:0.00}";
            FocusLabel.Text = $"焦点平面：{s.focus:0.00}";
            ContrastLabel.Text = $"深度对比度：{s.contrast:0.00}";
            BlurLabel.Text = $"深度柔化：{s.blur:0.#}";
            JellyLabel.Text = $"果冻幅度：{s.jelly:0.00}";
            SmoothLabel.Text = $"视角跟随速度：{s.smooth:0.00}";
            SlideLabel.Text = $"幻灯片间隔：{s.slideInterval:0.#} 秒";
        }

        void UpdateCacheText()
        {
            double mb = _owner.Cache.SizeBytes() / (1024.0 * 1024.0);
            CacheInfoText.Text = $"磁盘深度缓存：{mb:0.1} MB ({_owner.Cache.Directory})";
        }

        void WireEvents()
        {
            DepthPresetBox.SelectionChanged += (_, _) =>
            {
                if (_loading || DepthPresetBox.SelectedIndex < 0) return;
                bool reprocess = Presets.ApplyDepth(_owner.Settings, Presets.Depth[DepthPresetBox.SelectedIndex]);
                LoadValues();
                _owner.OnSettingsChanged(reprocess);
            };
            AnimPresetBox.SelectionChanged += (_, _) =>
            {
                if (_loading || AnimPresetBox.SelectedIndex < 0) return;
                _owner.Settings.animKey = Presets.Anim[AnimPresetBox.SelectedIndex].Key;
                _owner.OnSettingsChanged(false);
            };
            LangBox.SelectionChanged += (_, _) =>
            {
                if (_loading || LangBox.SelectedIndex < 0) return;
                var code = Localization.Languages[LangBox.SelectedIndex];
                _owner.Settings.lang = code;
                Localization.SetLanguage(code);
                _owner.ApplyLocalization();
                _owner.OnSettingsChanged(false);
            };

            StrengthSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.strength = (float)StrengthSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            ZoomSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.zoom = (float)ZoomSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            FocusSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.focus = (float)FocusSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            ContrastSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.contrast = (float)ContrastSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(true); } };
            BlurSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.blur = (float)BlurSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(true); } };

            InvertCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.invert = InvertCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            AutoCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.auto = AutoCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            FlatCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.flat = FlatCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            ShowDepthCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.showDepth = ShowDepthCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };

            JellySlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.jelly = (float)JellySlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            SmoothSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.smooth = (float)SmoothSlider.Value; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            SlideSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.slideInterval = MathF.Round((float)SlideSlider.Value * 10f) / 10f; UpdateLabels(); _owner.OnSettingsChanged(false); } };
            SlideRandomCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideRandom = SlideRandomCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            SlideLoopCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideLoop = SlideLoopCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            SlideTransCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.slideTransition = SlideTransCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };

            TopmostCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.topmost = TopmostCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            RestoreCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.restoreSession = RestoreCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            BgAllCheck.IsCheckedChanged += (_, _) => { if (!_loading) { _owner.Settings.backgroundAll = BgAllCheck.IsChecked == true; _owner.OnSettingsChanged(false); } };
            AiSpeedSlider.PropertyChanged += (_, e) => { if (!_loading && e.Property == Slider.ValueProperty) { _owner.Settings.aiSpeed = (int)AiSpeedSlider.Value; _owner.OnSettingsChanged(false); } };

            ClearCacheBtn.Click += (_, _) =>
            {
                _owner.Cache.Clear();
                UpdateCacheText();
                _owner.ShowToast("已清除深度缓存");
            };
        }
    }
}
