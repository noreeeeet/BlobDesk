using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BlobDesk
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 32;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var mutex = new Mutex(true, @"Local\BlobDesk-" + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value, out first))
            {
                if (!first) { MessageBox.Show("この Windows セッションでは BlobDesk がすでに起動しています。"); return; }
                Application.Run(new Window());
            }
        }
    }

    internal sealed partial class Window : Form
    {
        private const string ClipFormat = "BlobDesk.Selection.1";
        private readonly ListView view = new ListView(), sessions = new ListView();
        private readonly FileIcons icons;
        private readonly ToolStrip tools = new ToolStrip(), nav = new ToolStrip();
        private readonly Label account = new Label(), location = new Label();
        private readonly ToolStripStatusLabel status = new ToolStripStatusLabel();
        private readonly Dictionary<string,Edit> active = new Dictionary<string,Edit>();
        private readonly HashSet<Edit> syncing = new HashSet<Edit>();
        private readonly Dictionary<Edit,DateTime> retry = new Dictionary<Edit,DateTime>();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private Files files;
        private string prefix = "", endpoint = "", tenant = "", clipId;
        private Item[] clipItems, dragItems;
        private bool cut, busy, allowClose;
        private string dragId;

        public Window()
        {
            Text = "BlobDesk  |  ファイル受け渡し";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Yu Gothic UI", 9.5f);
            Size = new Size(1100, 710);
            MinimumSize = new Size(860, 550);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12,8,12,0) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            Controls.Add(layout);
            var header = new Panel { Dock = DockStyle.Fill };
            account.Dock = DockStyle.Fill; account.TextAlign = ContentAlignment.MiddleLeft;
            account.Text = "接続先を設定してください";
            var connect = new Button { Text = "接続設定", Dock = DockStyle.Right, Width = 96 };
            connect.Click += (s,e) => Settings();
            header.Controls.Add(account); header.Controls.Add(connect);
            layout.Controls.Add(header,0,0);
            foreach (var bar in new[]{tools, nav}) { bar.GripStyle = ToolStripGripStyle.Hidden; bar.Dock = DockStyle.Fill; bar.RenderMode = ToolStripRenderMode.System; }
            SetupExplorerCommands();
            layout.Controls.Add(tools,0,1);
            Button(nav,"↑ 親へ", Up); Button(nav,"更新", RefreshList);
            var pathPanel = new Panel { Dock = DockStyle.Fill };
            nav.Dock = DockStyle.Left; nav.AutoSize = true;
            location.Dock = DockStyle.Fill; location.TextAlign = ContentAlignment.MiddleLeft;
            pathPanel.Controls.Add(location); pathPanel.Controls.Add(nav); layout.Controls.Add(pathPanel,0,2);
            SetupList(view, new[]{"名前","種類","サイズ","更新日時","ロック"}, new[]{335,100,105,190,90});
            icons = new FileIcons(Math.Max(22, Font.Height * 5 / 4));
            view.SmallImageList = icons.Images;
            view.Disposed += (s,e) => icons.Dispose();
            layout.Controls.Add(view,0,3);
            view.AllowDrop = true;
            view.DoubleClick += (s,e) => OpenSelection();
            view.KeyDown += KeysDown;
            view.ItemDrag += (s,e) => StartDrag();
            view.DragEnter += DragOverList; view.DragOver += DragOverList; view.DragDrop += Drop;

            var editBar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Fill, RenderMode = ToolStripRenderMode.System };
            editBar.Items.Add(new ToolStripLabel("編集中のファイル"));
            Button(editBar,"編集を終了", Finish);
            Button(editBar,"作業コピーを残して解除", Keep);
            Button(editBar,"作業フォルダー", () => OpenDir(Local.Area("edits")));
            layout.Controls.Add(editBar,0,4);
            SetupList(sessions, new[]{"ファイル","同期状態"}, new[]{370,600});
            sessions.MultiSelect = false;
            layout.Controls.Add(sessions,0,5);
            var strip = new StatusStrip { Dock = DockStyle.Fill, SizingGrip = false };
            strip.Items.Add(status); layout.Controls.Add(strip,0,6);
            timer.Interval = 2000; timer.Tick += (s,e) => Tick(); timer.Start();
            Shown += (s,e) => Startup();
            FormClosing += ClosingWindow;
        }

        private static void SetupList(ListView list, string[] labels, int[] widths)
        {
            list.View = View.Details; list.Dock = DockStyle.Fill; list.FullRowSelect = true; list.HideSelection = false;
            for (int i = 0; i < labels.Length; i++) list.Columns.Add(labels[i], widths[i]);
        }
        private static void Button(ToolStrip bar, string title, Action click)
        {
            var btn = new ToolStripButton(title) { DisplayStyle = ToolStripItemDisplayStyle.Text, Margin = new Padding(2) };
            btn.Click += (s,e) => click(); bar.Items.Add(btn);
        }
        private static void OpenDir(string dir) { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); }
        private void Error(Exception ex) { status.Text = "操作を確認してください"; MessageBox.Show(this,ex.Message,"BlobDesk",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        private bool Ready() { return !busy && files != null; }
        private async Task<bool> Run(string label, Func<Task> action)
        {
            if (busy) return false;
            busy = true; RefreshRibbon(); UseWaitCursor = true; status.Text = label;
            try { await action(); status.Text = "完了　" + label; return true; }
            catch (Exception e) { Error(e); return false; }
            finally { UseWaitCursor = false; busy = false; RefreshRibbon(); }
        }

        private void Startup()
        {
            string path = Path.Combine(Local.Root,"connection.json");
            if (File.Exists(path))
            {
                try
                {
                    var config = new JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(path));
                    endpoint = config[0]; tenant = config[1]; Connect(endpoint, tenant, false); return;
                }
                catch (Exception e) { Error(e); }
            }
            Settings();
        }

        private void Settings()
        {
            if (busy) return;
            if (active.Count > 0) { Error(new IOException("接続を変える前に、編集中のファイルを終了してください。")); return; }
            using (var dialog = new ConnectionDialog(this, endpoint, tenant, files == null))
                if (dialog.ShowDialog(this) == DialogResult.OK) Connect(dialog.Endpoint, dialog.Tenant, dialog.Login);
        }
        private async void Connect(string address, string tenantId, bool login)
        {
            await Run("コンテナーに接続", async () =>
            {
                var identity = new Identity(tenantId);
                var store = new Storage(address, identity);
                var entries = await Task.Run(() =>
                {
                    if (login) identity.Login();
                    return store.List("");
                });
                string tenantSetting = String.IsNullOrWhiteSpace(tenantId) ? "" : identity.Tenant;
                Local.SaveSettings(store.Endpoint,tenantSetting);
                endpoint = store.Endpoint; tenant = tenantSetting; files = new Files(store); clipId = null;
                account.Text = identity.Actor + "     |     " + endpoint;
                ShowList("",entries);
                if (Directory.Exists(Path.Combine(Local.Root,"edits")) && Directory.GetDirectories(Local.Area("edits")).Length > 0)
                    MessageBox.Show(this,"以前の作業コピーが残っています。「作業フォルダー」で内容と origin.json の元パスを確認できます。","作業コピー");
            });
        }

        private Item[] Selected() { return view.SelectedItems.Cast<ListViewItem>().Select(x=>(Item)x.Tag).ToArray(); }
        private async Task LoadList(string dest)
        {
            var items = await Task.Run(() => files.Store.List(dest));
            ShowList(dest,items);
        }
        private void ShowList(string dest, List<Item> items)
        {
            view.BeginUpdate(); view.Items.Clear();
            foreach (var b in items.OrderByDescending(x=>x.Folder).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase))
            {
                DateTime dt;
                string when = DateTime.TryParse(b.Modified,out dt) ? dt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss") : "";
                var row = new ListViewItem(new[]{b.Name,b.Folder ? "フォルダー" : b.Extension,b.Folder ? "" : b.Size.ToString("N0") + " B",when,
                    active.ContainsKey(b.Key) ? "自分が編集中" : b.Locked ? "ロック中" : ""}) { Tag = b, ImageKey = icons.For(b) };
                if (b.Folder) row.ForeColor = Color.FromArgb(27,84,135);
                view.Items.Add(row);
            }
            view.EndUpdate(); prefix = dest; location.Text = "    /" + prefix;
        }
        private async void Navigate(string dest) { if (Ready()) await Run("一覧を取得",()=>LoadList(dest)); }
        private void RefreshList() { Navigate(prefix); }
        private void Up() { if (prefix != "") Navigate(Names.Parent(prefix)); }
        private async void Change(string label, Action work)
        {
            if (!Ready()) return;
            await Run(label, async () =>
            {
                Exception failure = null;
                try { await Task.Run(work); }
                catch (Exception ex) { failure = ex; }
                try { await LoadList(prefix); }
                catch (Exception ex) { if (failure == null) throw; throw new IOException(failure.Message + "\n一覧の更新にも失敗しました。" + ex.Message); }
                if (failure != null) throw failure;
            });
        }
        private void KeysDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.C) Copy(false);
            else if (e.Control && e.KeyCode == Keys.X) Copy(true);
            else if (e.Control && e.KeyCode == Keys.V) Paste();
            else if (e.Control && e.KeyCode == Keys.A) foreach (ListViewItem row in view.Items) row.Selected = true;
            else if (e.KeyCode == Keys.F5) RefreshList();
            else if (e.KeyCode == Keys.F2) Rename();
            else if (e.KeyCode == Keys.Enter) OpenSelection();
            else if (e.KeyCode == Keys.Delete) Delete();
            else if (e.KeyCode == Keys.Back) Up();
            else return;
            e.SuppressKeyPress = true;
        }

        private async void OpenSelection()
        {
            var items = Selected();
            if (!Ready() || items.Length != 1) return;
            var b = items[0];
            if (b.Folder) { Navigate(b.Key); return; }
            await Run("編集用に開く",async () =>
            {
                Edit edit;
                bool opened = active.TryGetValue(b.Key,out edit);
                if (!opened) { edit = await Task.Run(()=>Edit.Open(files,b)); active.Add(b.Key,edit); }
                Exception launchError = null;
                try
                {
                    string ext = Path.GetExtension(edit.Path).ToLowerInvariant();
                    string docs = "|.txt|.log|.csv|.json|.xml|.sql|.md|.pdf|.docx|.xlsx|.pptx|.doc|.xls|.ppt|.png|.jpg|.jpeg|.bmp|.tif|.rtf|.yaml|.yml|";
                    Process.Start(new ProcessStartInfo(edit.Path) { UseShellExecute = true, Verb = docs.Contains("|" + ext + "|") ? "open" : "openas" });
                }
                catch (Exception ex) { launchError = ex; }
                if (launchError != null && !opened) { await Task.Run(()=>edit.Keep()); active.Remove(b.Key); }
                ShowEdits();
                if (launchError != null) throw launchError;
                await LoadList(prefix);
            });
        }
        private void ShowEdits()
        {
            var selected = sessions.SelectedItems.Count == 0 ? null : sessions.SelectedItems[0].Tag;
            sessions.BeginUpdate(); sessions.Items.Clear();
            foreach (var edit in active.Values)
            {
                var row = new ListViewItem(new[]{edit.Item.Key, edit.LeaseWarning.Length > 0 ? edit.LeaseWarning : edit.Status}) { Tag = edit };
                sessions.Items.Add(row); row.Selected = edit == selected || active.Count == 1;
            }
            sessions.EndUpdate();
        }
        private void Tick()
        {
            foreach (var edit in active.Values.ToArray())
            {
                DateTime next;
                if (!syncing.Contains(edit) && (!retry.TryGetValue(edit,out next) || DateTime.UtcNow >= next)) BackgroundSave(edit);
            }
        }
        private async void BackgroundSave(Edit edit)
        {
            syncing.Add(edit);
            try { await Task.Run(()=>edit.Sync(false)); }
            catch (Exception e) { edit.Status = e.Message; retry[edit] = DateTime.UtcNow.AddSeconds(12); }
            finally { syncing.Remove(edit); if (!IsDisposed) ShowEdits(); }
        }
        private Edit SelectedEdit()
        {
            return sessions.SelectedItems.Count == 1 ? (Edit)sessions.SelectedItems[0].Tag : active.Count == 1 ? active.Values.First() : null;
        }
        private void Finish() { EndEdit(false); }
        private void Keep() { EndEdit(true); }
        private async void EndEdit(bool keep)
        {
            Edit edit = SelectedEdit(); if (!Ready() || edit == null) return;
            string message = keep ? "未送信の変更を作業フォルダーに残し、自動同期を終了します。" :
                "編集に使ったアプリでファイルを保存し、閉じましたか？ 最終同期してロックを解除します。";
            if (MessageBox.Show(this,message,edit.Item.Name,MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            await Run("編集を終了",async () =>
            {
                await Task.Run(()=> { if (keep) edit.Keep(); else edit.Finish(); });
                active.Remove(edit.Item.Key); retry.Remove(edit); ShowEdits(); await LoadList(prefix);
            });
        }

        private void ImportDialog()
        {
            if (!Ready()) return;
            using (var d = new OpenFileDialog { Multiselect = true, Title = "持ち込むファイルを選択" })
                if (d.ShowDialog(this) == DialogResult.OK) Import(d.FileNames,prefix);
        }
        private void Import(string[] paths,string dest) { Change("持ち込み",()=> { foreach (string path in paths) files.Import(path,dest); }); }
        private void ExportDialog()
        {
            var items = Selected(); if (!Ready() || items.Length == 0) return;
            using (var d = new FolderBrowserDialog { Description = "持ち出し先のフォルダーを選択" })
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    string dir = d.SelectedPath;
                    Change("持ち出し",()=> { foreach (var b in items) files.Export(b,dir,"持ち出し"); });
                }
        }
        private string AskName(string title,string initial)
        {
            using (var d = new Form { Text = title, ClientSize = new Size(408,91), Font = Font, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var t = new TextBox { Text = initial, Left=12,Top=12,Width=382 };
                var ok = new Button { Text = "OK",Left=220,Top=49,Width=83,DialogResult=DialogResult.OK };
                var cancel = new Button { Text = "キャンセル",Left=311,Top=49,Width=83,DialogResult=DialogResult.Cancel };
                d.Controls.AddRange(new Control[]{t,ok,cancel}); d.AcceptButton=ok; d.CancelButton=cancel;
                return d.ShowDialog(this)==DialogResult.OK ? t.Text : null;
            }
        }
        private void NewFolder()
        {
            if (!Ready()) return;
            string name = AskName("新しいフォルダー",""); if (name != null) Change("フォルダー作成",()=>files.NewFolder(prefix,name));
        }
        private void Rename()
        {
            var items=Selected(); if (!Ready() || items.Length!=1) return;
            string name=AskName("名前の変更",items[0].Name);
            if (name!=null && name!=items[0].Name) Change("名前の変更",()=>files.Transfer(items[0],prefix,name,true));
        }
        private bool CanBreakLease(Item[] items)
        {
            return Ready() && items.Length == 1 && !items[0].Folder && items[0].Locked && !active.ContainsKey(items[0].Key);
        }

        private void ForceUnlock()
        {
            var items = Selected();
            if (!CanBreakLease(items)) return;
            var item = items[0];
            string question = item.Key + "\n\n現在のロックを強制解除しますか？\n他の端末で編集中の場合、その端末の未送信の変更は作業コピーに残ります。";
            if (MessageBox.Show(this, question, "強制ロック解除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Change("強制ロック解除", () => files.BreakLease(item));
        }

        private void Delete()
        {
            var items=Selected(); if (!Ready() || items.Length==0) return;
            if (MessageBox.Show(this,String.Join("\n",items.Take(5).Select(x=>x.Key)) + "\n\n選択した " + items.Length +
                " 件を削除しますか？ フォルダーの中身も対象です。","削除",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                Change("削除",()=> { foreach (var b in items) files.Delete(b); });
        }

        private string[] Materialize(Item[] items,string action)
        {
            string dir=Local.UniqueDir("exports");
            foreach (var b in items) files.Export(b,dir,action);
            return items.Select(b=>Path.Combine(dir,b.Name)).ToArray();
        }
        private async void Copy(bool move)
        {
            var items=Selected(); if (!Ready() || items.Length==0) return;
            await Run(move ? "切り取り" : "クリップボードへコピー", async () =>
            {
                var data=new DataObject();
                if (!move)
                {
                    var paths=await Task.Run(()=>Materialize(items,"クリップボードへの持ち出し"));
                    var list=new StringCollection(); list.AddRange(paths); data.SetFileDropList(list);
                }
                string id=Guid.NewGuid().ToString(); data.SetData(ClipFormat,false,id);
                Clipboard.SetDataObject(data,true); clipId=id; clipItems=items; cut=move;
            });
        }
        private void Paste()
        {
            PasteTo(prefix);
        }

        private void PasteTo(string destination)
        {
            if (!Ready()) return;
            try
            {
                if (clipId != null && clipId == Clipboard.GetData(ClipFormat) as string)
                    Transfer(clipItems,destination,cut);
                else if (Clipboard.ContainsFileDropList()) Import(Clipboard.GetFileDropList().Cast<string>().ToArray(),destination);
            }
            catch (Exception e) { Error(e); }
        }
        private void Transfer(Item[] items,string dest,bool move)
        {
            var names=new List<string>();
            foreach (var b in items)
            {
                string name=b.Name;
                if (Names.Parent(b.Key)==dest && !move)
                {
                    name=AskName("コピーの名前","コピー - " + name);
                    if (name==null) return;
                }
                names.Add(name);
            }
            Change(move ? "移動" : "コピー",()=> { for (int i=0;i<items.Length;i++) files.Transfer(items[i],dest,names[i],move); });
        }
        private async void StartDrag()
        {
            if (!Ready()) return;
            var items=Selected(); if (items.Length==0) return;
            var data=new DataObject(); bool external=(ModifierKeys & Keys.Alt)!=0;
            if (external)
            {
                if (!await Run("ドラッグ用の持ち出し",async () =>
                {
                    var paths=await Task.Run(()=>Materialize(items,"ドラッグで持ち出し"));
                    var list=new StringCollection(); list.AddRange(paths); data.SetFileDropList(list);
                })) return;
                if ((MouseButtons & MouseButtons.Left)==0) return;
            }
            dragItems=items; dragId=Guid.NewGuid().ToString(); data.SetData(ClipFormat,false,dragId);
            try { view.DoDragDrop(data,external ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move); }
            finally { dragItems=null; dragId=null; }
        }
        private bool OwnDrag(IDataObject data) { return dragId!=null && (data.GetData(ClipFormat,false) as string)==dragId; }
        private void DragOverList(object sender,DragEventArgs e)
        {
            e.Effect=DragDropEffects.None; if (!Ready()) return;
            if (OwnDrag(e.Data)) e.Effect=(e.KeyState & 8)!=0 || (e.AllowedEffect & DragDropEffects.Move)==0 ? DragDropEffects.Copy : DragDropEffects.Move;
            else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect=DragDropEffects.Copy;
        }
        private void Drop(object sender,DragEventArgs e)
        {
            if (!Ready()) return;
            var point=view.PointToClient(new Point(e.X,e.Y)); var row=view.GetItemAt(point.X,point.Y);
            var target=row==null ? null : (Item)row.Tag;
            string dest=target!=null && target.Folder ? target.Key : prefix;
            if (OwnDrag(e.Data)) Transfer(dragItems,dest,(e.KeyState & 8)==0 && (e.AllowedEffect & DragDropEffects.Move)!=0);
            else if (e.Data.GetDataPresent(DataFormats.FileDrop)) Import((string[])e.Data.GetData(DataFormats.FileDrop),dest);
        }
        private async void ClosingWindow(object sender,FormClosingEventArgs e)
        {
            if (allowClose) return;
            if (busy) { e.Cancel=true; return; }
            if (active.Count==0) return;
            e.Cancel=true;
            if (MessageBox.Show(this,"編集用アプリで保存して閉じてから続けてください。すべて最終同期し、ロックを解除して終了しますか？",
                "BlobDesk の終了",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            timer.Stop();
            bool ok=await Run("最終同期",async () =>
            {
                foreach (var edit in active.Values.ToArray())
                { await Task.Run(()=>edit.Finish()); active.Remove(edit.Item.Key); }
            });
            if (ok) { allowClose=true; BeginInvoke((Action)Close); }
            else { ShowEdits(); timer.Start(); }
        }
    }
}
