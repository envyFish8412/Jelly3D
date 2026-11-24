using System;
using System.Collections.Generic;

namespace Jelly3D
{
    public sealed class ContextMenuItem
    {
        public string Text;
        public bool Checked, Separator;
        public bool Enabled = true;
        public Action OnClick;
        public List<ContextMenuItem> Children;

        public static ContextMenuItem Sep() => new() { Separator = true };
        public static ContextMenuItem Of(string text, Action click, bool isChecked = false, bool enabled = true) =>
            new() { Text = text, OnClick = click, Checked = isChecked, Enabled = enabled };
        public static ContextMenuItem Sub(string text, List<ContextMenuItem> children) => new() { Text = text, Children = children };
    }

    public interface IContextMenu
    {
        bool IsSupported { get; }
        void Show(IntPtr ownerHwnd, IList<ContextMenuItem> items);
    }

    public interface IClipboardSource
    {
        IList<string> GetFiles(IntPtr ownerHwnd);
        DecodedImage GetImage(IntPtr ownerHwnd);
    }

    public interface IFileOps
    {
        bool IsSupported { get; }
        bool MoveToRecycleBin(IntPtr ownerHwnd, string path);
        void Reveal(string path);
        void RegisterOpenWith(string[] extensions);
    }
}
