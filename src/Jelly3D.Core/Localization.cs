using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

namespace Jelly3D
{
    /// <summary>多语言表，直接读取 assets/strings.json（与网页版 / VR 版共用同一份翻译）。</summary>
    public static class Localization
    {
        public static readonly string[] Languages = { "en", "zh", "ja", "es", "pt", "ar", "id", "ko" };
        public static readonly Dictionary<string, string> NativeNames = new()
        {
            ["en"] = "English", ["zh"] = "中文", ["ja"] = "日本語", ["es"] = "Español",
            ["pt"] = "Português", ["ar"] = "العربية", ["id"] = "Bahasa Indonesia", ["ko"] = "한국어",
        };

        static JObject _all;
        static string _lang = "en";

        public static event Action Changed;
        public static string Current => _lang;
        public static bool IsRtl => _lang == "ar";

        static JObject All
        {
            get
            {
                if (_all != null) return _all;
                try
                {
                    if (File.Exists(AppPaths.StringsFile))
                        _all = JObject.Parse(File.ReadAllText(AppPaths.StringsFile));
                }
                catch (Exception e) { AppLog.Warn("加载多语言失败：" + e.Message); }
                _all ??= new JObject();
                return _all;
            }
        }

        public static void SetLanguage(string code)
        {
            if (string.IsNullOrEmpty(code)) code = FromSystemCulture();
            if (All[code] == null) code = "en";
            if (code == _lang && _all != null) return;
            _lang = code;
            Changed?.Invoke();
        }

        public static string FromSystemCulture()
        {
            var iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            return Array.IndexOf(Languages, iso) >= 0 ? iso : "en";
        }

        public static string T(string key, params (string name, object value)[] vars)
        {
            var s = (string)All[_lang]?[key] ?? (string)All["en"]?[key] ?? key;
            foreach (var (name, value) in vars) s = s.Replace("{" + name + "}", value?.ToString());
            return s;
        }

        public static string PresetName(string group, string key) => PresetField(group, key, 0);
        public static string PresetDesc(string group, string key) => PresetField(group, key, 1);

        static string PresetField(string group, string key, int i)
        {
            var arr = All[_lang]?[group]?[key] as JArray ?? All["en"]?[group]?[key] as JArray;
            return arr != null && arr.Count > i ? (string)arr[i] : key;
        }
    }
}
