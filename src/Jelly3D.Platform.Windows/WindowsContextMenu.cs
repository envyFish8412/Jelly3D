using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Jelly3D.Platform.Windows
{
    /// <summary>Windows 原生右键菜单（支持深色模式、可超出小浮窗边界）。</summary>
    public sealed class WindowsContextMenu : IContextMenu
    {
        const uint MF_STRING = 0x0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
        const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();
        static bool _themed;

        public bool IsSupported => true;

        public void Show(IntPtr ownerHwnd, IList<ContextMenuItem> items)
        {
            if (!_themed)
            {
                _themed = true;
                try { SetPreferredAppMode(1 /* AllowDark */); FlushMenuThemes(); } catch { }
            }
            var actions = new List<Action>();
            var root = Build(items, actions);
            try
            {
                GetCursorPos(out var p);
                if (ownerHwnd != IntPtr.Zero) SetForegroundWindow(ownerHwnd);
                int id = TrackPopupMenuEx(root, TPM_RIGHTBUTTON | TPM_RETURNCMD, p.X, p.Y, ownerHwnd, IntPtr.Zero);
                if (ownerHwnd != IntPtr.Zero) PostMessage(ownerHwnd, 0, IntPtr.Zero, IntPtr.Zero);
                if (id > 0 && id <= actions.Count) actions[id - 1]?.Invoke();
            }
            finally { DestroyMenu(root); }
        }

        static IntPtr Build(IList<ContextMenuItem> items, List<Action> actions)
        {
            var h = CreatePopupMenu();
            foreach (var it in items)
            {
                if (it == null) continue;
                if (it.Separator) { AppendMenuW(h, MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                var text = (it.Text ?? "").Replace("&", "&&");
                uint flags = (it.Enabled ? 0 : MF_GRAYED) | (it.Checked ? MF_CHECKED : 0);
                if (it.Children != null)
                {
                    var sub = Build(it.Children, actions);
                    AppendMenuW(h, flags | MF_POPUP, (UIntPtr)(ulong)sub.ToInt64(), text);
                }
                else
                {
                    actions.Add(it.OnClick);
                    AppendMenuW(h, flags | MF_STRING, (UIntPtr)(uint)actions.Count, text);
                }
            }
            return h;
        }
    }
}
