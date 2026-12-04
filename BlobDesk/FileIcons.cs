using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BlobDesk
{
    internal sealed class FileIcons : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellInfo
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        public readonly ImageList Images;
        private readonly Bitmap genericFile;

        public FileIcons(int size)
        {
            Images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(size, size) };
            genericFile = ShellImage("document", false);
        }

        public string For(Item item)
        {
            string extension = Regex.IsMatch(item.Extension, @"^\.[a-zA-Z0-9]{1,16}$") ? item.Extension.ToLowerInvariant() : "";
            string key = item.Folder ? "folder" : "file" + extension;
            if (Images.Images.ContainsKey(key)) return key;
            // Materialize the native list so Add copies the bitmap before it is disposed.
            if (Images.Handle == IntPtr.Zero) return "";
            using (var associated = ShellImage(item.Folder ? "folder" : "document" + extension, item.Folder))
            {
                Color color = BadgeColor(extension);
                if (!item.Folder && !color.IsEmpty && (associated == null || SameIcon(associated, genericFile)))
                {
                    using (var badge = FileBadge(extension.Substring(1).ToUpperInvariant(), color))
                        Images.Images.Add(key, badge);
                }
                else if (associated != null || genericFile != null)
                    Images.Images.Add(key, associated ?? genericFile);
                else return "";
            }
            return key;
        }

        private static Bitmap ShellImage(string name, bool folder)
        {
            ShellInfo info;
            // Ask the shell for the type's large icon using a synthetic filename.
            SHGetFileInfo(name, folder ? 16u : 128u, out info, (uint)Marshal.SizeOf(typeof(ShellInfo)), 0x100 | 0x10);
            if (info.Icon == IntPtr.Zero) return null;
            try
            {
                using (var icon = Icon.FromHandle(info.Icon)) return icon.ToBitmap();
            }
            finally { DestroyIcon(info.Icon); }
        }

        // Distinct registry entries can point at the same blank document artwork.
        private static bool SameIcon(Bitmap left, Bitmap right)
        {
            if (right == null || left.Size != right.Size) return false;
            for (int y = 0; y < left.Height; y++)
                for (int x = 0; x < left.Width; x++)
                    if (left.GetPixel(x, y) != right.GetPixel(x, y)) return false;
            return true;
        }

        private static Color BadgeColor(string extension)
        {
            switch (extension)
            {
                case ".csv": case ".tsv": case ".xls": case ".xlsx": return Color.SeaGreen;
                case ".sql": case ".db": case ".sqlite": return Color.Teal;
                case ".zip": case ".7z": case ".gz": case ".tar": return Color.SaddleBrown;
                case ".pdf": case ".ppt": case ".pptx": return Color.Firebrick;
                case ".json": case ".xml": case ".yaml": case ".yml": case ".ps1": return Color.DarkSlateBlue;
                case ".txt": case ".md": case ".log": case ".doc": case ".docx": return Color.SteelBlue;
                case ".png": case ".jpg": case ".jpeg": case ".gif": case ".bmp": return Color.DarkMagenta;
                default: return Color.Empty;
            }
        }

        private Bitmap FileBadge(string label, Color accent)
        {
            int size = Images.ImageSize.Width;
            var image = new Bitmap(size, size);
            using (var g = Graphics.FromImage(image))
            using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : accent, 1.2f))
            using (var fill = new SolidBrush(pen.Color))
            using (var ink = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window : Color.White))
            using (var font = new Font("Segoe UI", label.Length > 3 ? 7 : 8, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.ScaleTransform(size / 24f, size / 24f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var paper = new Point[]{new Point(5,2), new Point(14,2), new Point(19,7), new Point(19,22), new Point(5,22)};
                g.FillPolygon(SystemBrushes.Window, paper);
                g.DrawPolygon(pen, paper);
                g.DrawLines(pen, new Point[]{new Point(14,2), new Point(14,7), new Point(19,7)});
                g.FillRectangle(fill, 1, 10, 22, 10);
                g.DrawString(label.Length > 4 ? label.Substring(0, 3) : label, font, ink, new RectangleF(0, 9, 24, 12), format);
            }
            return image;
        }

        public void Dispose()
        {
            Images.Dispose();
            if (genericFile != null) genericFile.Dispose();
        }
    }
}
