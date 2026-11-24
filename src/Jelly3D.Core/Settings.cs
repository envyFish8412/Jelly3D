using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Newtonsoft.Json;

namespace Jelly3D
{
    /// <summary>用户可调的全部参数。和网页版 / Unity VR 版字段一一对应，序列化成 JSON 保存。</summary>
    [Serializable]
    public class AppSettings
    {
        public string depthKey = "natural";
        public string animKey = "classic";
        public string lang = "";            // 空 = 跟随系统语言

        // 深度
        public float strength = 0.05f;
        public float zoom = 0.12f;
        public float contrast = 0.6f;
        public float focus = 0.5f;
        public float blur = 8f;
        public bool invert;
        public bool auto;

        // 动作
        public float jelly = 0.7f;
        public float smooth = 0.08f;

        // 性能
        public int preload = 2;

        // 桌面版：AI 后台处理
        public bool backgroundAll = true;
        public int aiSpeed = 2;              // 1 = 省电，2 = 均衡，3 = 最快

        // 幻灯片（相框模式）
        public float slideInterval = 5f;     // 秒；0.1 = 超爽连播（最快）
        public bool slideRandom;
        public bool slideLoop = true;
        public bool slideCountdown = true;
        public bool slideTransition = true;
        public bool slideOrbit = true;

        // 外观
        public bool showToolbar = true;
        public bool flat;                    // 关闭 3D（只看原图）

        // 会话：下次打开时回到上次看的图片
        public bool restoreSession = true;

        // 排序（时间线）
        public SortMode sortMode = SortMode.Name;
        public bool sortDesc;
        public List<string> lastPaths = new();
        public string lastImage;

        // 桌面浮窗
        public bool topmost;
        public int winX = int.MinValue, winY = int.MinValue, winW, winH;

        // 自定义快捷键（键 = 命令 ID，值 = 快捷键字符串如 "Ctrl+O" / "Right"；空字符串 = 已删除）
        public Dictionary<string, string> shortcuts = new();

        [JsonIgnore] public bool showDepth;   // 调试用，不保存

        public string GetShortcut(string id)
        {
            if (shortcuts != null && shortcuts.TryGetValue(id, out var custom))
                return custom ?? "";
            return ShortcutCatalog.DefaultOf(id);
        }

        public void SetShortcut(string id, string binding)
        {
            shortcuts ??= new Dictionary<string, string>();
            shortcuts[id] = binding ?? "";
        }

        public void ResetShortcuts()
        {
            shortcuts = new Dictionary<string, string>();
        }

        public AppSettings Clone() => (AppSettings)MemberwiseClone();
    }

    public sealed class ShortcutDef
    {
        public string Id, Label, DefaultKey;
        public ShortcutDef(string id, string label, string defaultKey) { Id = id; Label = label; DefaultKey = defaultKey; }
    }

    public static class ShortcutCatalog
    {
        public static readonly ShortcutDef[] All =
        {
            new("prev",       "上一张（长按 0.1s 连切）", "Left"),
            new("next",       "下一张（长按 0.1s 连切）", "Right"),
            new("first",      "跳到第一张",              "Home"),
            new("last",       "跳到最后一张",            "End"),
            new("slideshow",  "开始 / 暂停幻灯片",       "Space"),
            new("fullscreen", "切换全屏",                "F11"),
            new("gallery",    "打开图库",                "G"),
            new("favorite",   "收藏 / 取消收藏",         "S"),
            new("rotateRight","顺时针旋转 90°",          "R"),
            new("rotateLeft", "逆时针旋转 90°",          "Shift+R"),
            new("flat",       "切换 2D / 3D",            "F"),
            new("openImages", "打开图片",                "Ctrl+O"),
            new("openFolder", "打开文件夹",              "Ctrl+Shift+O"),
            new("paste",      "粘贴图片 / 文件",         "Ctrl+V"),
            new("copyPath",   "复制文件路径",            "Ctrl+Shift+C"),
            new("recycle",    "移至回收站",              "Delete"),
            new("settings",   "打开设置",                "Ctrl+,"),
        };

        public static string DefaultOf(string id)
        {
            var d = Array.Find(All, x => x.Id == id);
            return d?.DefaultKey ?? "";
        }
    }

    public sealed class DepthPreset
    {
        public string Key;
        public float Strength, Zoom, Contrast, Focus, Blur;
        public bool Auto;
    }

    /// <summary>
    /// 果冻弹簧预设：起始位移/速度 (x,vx, z,vz, q,vq) + 三个弹簧的 (刚度, 阻尼比)。
    /// x = 按深度左右甩，z = 按深度前后弹，q = 整体压扁/拉长。
    /// </summary>
    public sealed class AnimPreset
    {
        public string Key;
        public bool Enabled = true;
        public float X, VX, Z, VZ, Q, VQ;
        public Vector2 SX, SZ, SQ;
    }

    public static class Presets
    {
        public const string Custom = "custom";

        public static readonly DepthPreset[] Depth =
        {
            new() { Key = "natural",  Strength = 0.05f,  Zoom = 0.12f, Contrast = 0.6f, Focus = 0.5f,  Blur = 8 },
            new() { Key = "pop",      Strength = 0.06f,  Zoom = 0.25f, Contrast = 0.7f, Focus = 0.2f,  Blur = 8 },
            new() { Key = "strong",   Strength = 0.10f,  Zoom = 0.22f, Contrast = 0.9f, Focus = 0.45f, Blur = 8 },
            new() { Key = "scenic",   Strength = 0.06f,  Zoom = 0.10f, Contrast = 0.5f, Focus = 0.8f,  Blur = 8 },
            new() { Key = "subtle",   Strength = 0.025f, Zoom = 0.06f, Contrast = 0.5f, Focus = 0.5f,  Blur = 8 },
            new() { Key = "showcase", Strength = 0.06f,  Zoom = 0.15f, Contrast = 0.7f, Focus = 0.5f,  Blur = 8, Auto = true },
        };

        public static readonly AnimPreset[] Anim =
        {
            new() { Key = "classic", X = 0.07f, VX = 0,    Z = 0,     VZ = -2.2f, Q = 0,      VQ = 0.9f,  SX = new(160, 0.16f), SZ = new(200, 0.18f), SQ = new(320, 0.14f) },
            new() { Key = "snappy",  X = 0.06f, VX = 0.4f, Z = -0.09f, VZ = -1.0f, Q = 0.035f, VQ = 0.5f,  SX = new(230, 0.20f), SZ = new(260, 0.22f), SQ = new(420, 0.17f) },
            new() { Key = "bouncy",  X = 0.08f, VX = 0,    Z = -0.03f, VZ = -2.0f, Q = 0.01f,  VQ = 1.2f,  SX = new(180, 0.08f), SZ = new(220, 0.09f), SQ = new(380, 0.07f) },
            new() { Key = "pudding", X = 0.08f, VX = 0,    Z = 0,     VZ = -1.3f, Q = 0,      VQ = 0.55f, SX = new(70, 0.12f),  SZ = new(80, 0.12f),  SQ = new(120, 0.10f) },
            new() { Key = "soft",    X = 0.05f, VX = 0,    Z = 0,     VZ = -1.6f, Q = 0,      VQ = 0.4f,  SX = new(90, 0.45f),  SZ = new(110, 0.50f), SQ = new(160, 0.50f) },
            new() { Key = "off", Enabled = false },
        };

        public static DepthPreset FindDepth(string key) => Array.Find(Depth, p => p.Key == key);
        public static AnimPreset FindAnim(string key) => Array.Find(Anim, p => p.Key == key) ?? Anim[0];

        public static bool ApplyDepth(AppSettings s, DepthPreset p)
        {
            bool reprocess = MathF.Abs(s.contrast - p.Contrast) > 1e-4f || MathF.Abs(s.blur - p.Blur) > 1e-4f;
            s.strength = p.Strength; s.zoom = p.Zoom; s.contrast = p.Contrast; s.focus = p.Focus; s.blur = p.Blur;
            s.auto = p.Auto;
            s.depthKey = p.Key;
            return reprocess;
        }
    }

    public interface ISettingsStore
    {
        AppSettings Load();
        void Save(AppSettings s);
        void Clear();
    }

    public sealed class JsonFileSettingsStore : ISettingsStore
    {
        readonly string _path;
        public JsonFileSettingsStore(string path) => _path = path;
        public static JsonFileSettingsStore Default() => new(Path.Combine(AppPaths.DataDir, "settings.json"));

        public AppSettings Load()
        {
            try
            {
                if (File.Exists(_path))
                {
                    var s = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(_path));
                    if (s != null) return s;
                }
            }
            catch (Exception e) { AppLog.Warn($"读取设置失败：{e.Message}"); }
            return null;
        }

        public void Save(AppSettings s)
        {
            try { File.WriteAllText(_path, JsonConvert.SerializeObject(s, Formatting.Indented)); }
            catch (Exception e) { AppLog.Warn($"保存设置失败：{e.Message}"); }
        }

        public void Clear()
        {
            try { if (File.Exists(_path)) File.Delete(_path); } catch { }
        }
    }
}
