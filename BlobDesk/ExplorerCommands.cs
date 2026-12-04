using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BlobDesk
{
    internal sealed partial class Window
    {
        private void SetupExplorerCommands()
        {
            Color blue = Color.FromArgb(24, 104, 168);
            Color teal = Color.FromArgb(9, 120, 110);
            Color ink = SystemColors.WindowText;
            Func<bool> any = () => Ready() && view.SelectedItems.Count > 0;
            Func<bool> one = () => Ready() && view.SelectedItems.Count == 1;

            tools.Font = Font;
            tools.BackColor = SystemColors.Window;
            int iconSize = Math.Max(28, Font.Height * 7 / 4);
            tools.ImageScalingSize = new Size(iconSize, iconSize);
            int inset = Math.Max(3, Font.Height / 4);
            tools.Padding = new Padding(inset * 2, inset, inset * 2, inset);
            var paste = RibbonButton("貼り付け", '\uE77F', teal, Paste, Ready, "現在のフォルダーに貼り付け (Ctrl+V)");
            var cutButton = RibbonButton("切り取り", '\uE8C6', ink, () => Copy(true), any, "選択項目を切り取り (Ctrl+X)");
            var copy = RibbonButton("コピー", '\uE8C8', blue, () => Copy(false), any, "選択項目をコピー (Ctrl+C)");
            tools.Items.Add(new ToolStripSeparator());
            var folder = RibbonButton("新しいフォルダー", '\uE8F4', Color.DarkGoldenrod, NewFolder, Ready, "現在の場所にフォルダーを作成");
            var rename = RibbonButton("名前の変更", '\uE8AC', blue, Rename, one, "選択項目の名前を変更 (F2)");
            var delete = RibbonButton("削除", '\uE74D', Color.Firebrick, Delete, any, "選択項目を削除 (Delete)");
            tools.Items.Add(new ToolStripSeparator());
            var import = RibbonButton("持ち込み", '\uE898', blue, ImportDialog, Ready, "端末からこのフォルダーへアップロード");
            var export = RibbonButton("持ち出し", '\uE896', teal, ExportDialog, any, "選択項目を端末へダウンロード");
            tools.Items.Add(new ToolStripSeparator());
            RibbonButton("操作ログ", '\uE81C', ink, () => OpenDir(Local.Area("logs")), () => true, "端末の操作ログを開く");
            view.SelectedIndexChanged += (s,e) => RefreshRibbon();
            RefreshRibbon();

            int menuIconSize = Math.Max(20, Font.Height + inset);
            var menu = new ContextMenuStrip { Font = Font, ImageScalingSize = new Size(menuIconSize, menuIconSize) };
            var open = MenuAction(menu, "開く", '\uED25', OpenSelection, "Enter");
            var openDivider = new ToolStripSeparator();
            menu.Items.Add(openDivider);
            var cutMenu = MenuButton(menu, cutButton, "Ctrl+X");
            var copyMenu = MenuButton(menu, copy, "Ctrl+C");
            var pasteHere = MenuButton(menu, paste, "Ctrl+V");
            var pasteInside = MenuButton(menu, paste, label: "このフォルダーに貼り付け", action: () =>
            {
                var items = Selected();
                if (items.Length == 1 && items[0].Folder) PasteTo(items[0].Key);
            });
            menu.Items.Add(new ToolStripSeparator());
            var createMenu = MenuButton(menu, folder);
            var importMenu = MenuButton(menu, import);
            var refresh = MenuAction(menu, "最新の情報に更新", '\uE72C', RefreshList, "F5");
            var renameMenu = MenuButton(menu, rename, "F2");
            var deleteMenu = MenuButton(menu, delete, "Delete");
            var exportMenu = MenuButton(menu, export);
            var lockDivider = new ToolStripSeparator();
            menu.Items.Add(lockDivider);
            var unlock = MenuAction(menu, "強制ロック解除…", '\uE785', ForceUnlock);
            foreach (ToolStripItem entry in menu.Items)
            {
                if (entry is ToolStripMenuItem)
                    entry.Padding = new Padding(entry.Padding.Left, inset, entry.Padding.Right, inset);
            }
            menu.Opening += (s,e) =>
            {
                if (!Ready()) { e.Cancel = true; return; }
                var selected = Selected();
                bool background = selected.Length == 0;
                open.Available = openDivider.Available = renameMenu.Available = selected.Length == 1;
                cutMenu.Available = copyMenu.Available = deleteMenu.Available = exportMenu.Available = !background;
                pasteHere.Available = createMenu.Available = importMenu.Available = refresh.Available = background;
                pasteInside.Available = selected.Length == 1 && selected[0].Folder;
                lockDivider.Available = unlock.Available = CanBreakLease(selected);
            };
            view.MouseDown += (s,e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var target = view.GetItemAt(e.X, e.Y);
                if (target != null && target.Selected) return;
                view.SelectedItems.Clear();
                if (target != null) { target.Selected = true; target.Focused = true; }
            };
            view.ContextMenuStrip = menu;
            view.Disposed += (s,e) => menu.Dispose();
        }

        private static Bitmap CommandImage(char glyph, int size, Color color)
        {
            // Center the visible outline, independent of each glyph's font bearings.
            var image = new Bitmap(size, size);
            using (var g = Graphics.FromImage(image))
            using (var face = new FontFamily("Segoe MDL2 Assets"))
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText : color))
            {
                path.AddString(glyph.ToString(), face, (int)FontStyle.Regular, 64, Point.Empty, StringFormat.GenericTypographic);
                var bounds = path.GetBounds();
                float inner = size - 2 * Math.Max(2, (int)Math.Ceiling(size * 0.12));
                float scale = inner / Math.Max(bounds.Width, bounds.Height);
                float x = (size - bounds.Width * scale) / 2 - bounds.X * scale;
                float y = (size - bounds.Height * scale) / 2 - bounds.Y * scale;
                using (var transform = new Matrix(scale, 0, 0, scale, x, y)) path.Transform(transform);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
            }
            return image;
        }

        private ToolStripButton RibbonButton(string label, char glyph, Color color, Action action, Func<bool> enabled, string hint)
        {
            var image = CommandImage(glyph, tools.ImageScalingSize.Height, color);
            var button = new ToolStripButton(label, image, (s,e) => action()) {
                Tag = enabled, DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                TextImageRelation = TextImageRelation.ImageAboveText, ToolTipText = hint,
                AutoToolTip = false, Padding = new Padding(Font.Height / 2, Font.Height / 4, Font.Height / 2, Font.Height / 4)
            };
            tools.Items.Add(button);
            button.Disposed += (s,e) => image.Dispose();
            return button;
        }

        private void RefreshRibbon()
        {
            foreach (ToolStripItem item in tools.Items)
            {
                var enabled = item.Tag as Func<bool>;
                if (enabled != null) item.Enabled = enabled();
            }
        }

        private static ToolStripMenuItem MenuButton(ContextMenuStrip menu, ToolStripButton button, string shortcut = "",
            string label = null, Action action = null)
        {
            var image = new Bitmap(button.Image, menu.ImageScalingSize);
            return AddMenuItem(menu, label ?? button.Text, image, action ?? button.PerformClick, shortcut);
        }

        private static ToolStripMenuItem MenuAction(ContextMenuStrip menu, string label, char glyph, Action action, string shortcut = "")
        {
            var image = CommandImage(glyph, menu.ImageScalingSize.Height, SystemColors.MenuText);
            return AddMenuItem(menu, label, image, action, shortcut);
        }

        private static ToolStripMenuItem AddMenuItem(ContextMenuStrip menu, string label, Bitmap image, Action action, string shortcut)
        {
            var item = new ToolStripMenuItem(label, image, (s,e) => action()) {
                ShortcutKeyDisplayString = shortcut, ImageScaling = ToolStripItemImageScaling.None
            };
            item.Disposed += (s,e) => image.Dispose();
            menu.Items.Add(item);
            return item;
        }
    }
}
