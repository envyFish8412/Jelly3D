using System;
using System.IO;

namespace Jelly3D
{
    /// <summary>
    /// 统一的数据与资源路径。桌面版与未来的 Steam VR DLC 启动项共享同一数据目录，
    /// 保证设置、收藏、相册、历史记录和已算好的深度缓存无缝互通。
    /// </summary>
    public static class AppPaths
    {
        public static string DataDir
        {
            get
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Jelly3D");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string AssetsDir => Path.Combine(AppContext.BaseDirectory, "assets");
        public static string StringsFile => Path.Combine(AssetsDir, "strings.json");
        public static string ModelsDir => Path.Combine(AssetsDir, "models");
        public static string DefaultOnnxModel => Path.Combine(ModelsDir, "depth_anything_v2_small.onnx");
    }

    public static class AppLog
    {
        public static Action<string> Sink;
        public static void Info(string msg) => Sink?.Invoke("[INFO] " + msg);
        public static void Warn(string msg) => Sink?.Invoke("[WARN] " + msg);
        public static void Error(string msg) => Sink?.Invoke("[ERR] " + msg);
    }
}
