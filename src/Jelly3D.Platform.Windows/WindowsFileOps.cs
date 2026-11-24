using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Jelly3D.Platform.Windows
{
    public sealed class WindowsFileOps : IFileOps
    {
        public bool IsSupported => true;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegCreateKeyEx(IntPtr hKey, string subKey, int reserved, string cls, int options, int sam, IntPtr sec, out IntPtr result, out int disposition);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegSetValueEx(IntPtr hKey, string name, int reserved, int type, byte[] data, int size);
        [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr hKey);

        static readonly IntPtr HKEY_CURRENT_USER = new(unchecked((int)0x80000001));

        public bool MoveToRecycleBin(IntPtr ownerHwnd, string path)
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = ownerHwnd,
                wFunc = 3,          // FO_DELETE
                pFrom = path + "\0\0",
                fFlags = 0x40,      // FOF_ALLOWUNDO
            };
            int r = SHFileOperation(ref op);
            return r == 0 && !op.fAnyOperationsAborted && !System.IO.File.Exists(path);
        }

        public void Reveal(string path)
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
            catch (Exception e) { AppLog.Warn("打开资源管理器失败：" + e.Message); }
        }

        static void SetString(string subKey, string name, string value)
        {
            if (RegCreateKeyEx(HKEY_CURRENT_USER, subKey, 0, null, 0, 0x20006, IntPtr.Zero, out var key, out _) != 0) return;
            try
            {
                var data = Encoding.Unicode.GetBytes(value + "\0");
                RegSetValueEx(key, name, 0, 1, data, data.Length);
            }
            finally { RegCloseKey(key); }
        }

        public void RegisterOpenWith(string[] extensions)
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                var name = System.IO.Path.GetFileName(exe);
                var root = @"Software\Classes\Applications\" + name;
                SetString(root, "FriendlyAppName", "Jelly3D");
                SetString(root + @"\shell\open\command", null, $"\"{exe}\" \"%1\"");
                foreach (var ext in extensions) SetString(root + @"\SupportedTypes", ext, "");
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception e) { AppLog.Warn("登记打开方式失败：" + e.Message); }
        }
    }
}
