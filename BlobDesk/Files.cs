using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace BlobDesk
{
    internal static class Local
    {
#if BLOB_DESK_TEST
        public static readonly string Root = Environment.GetEnvironmentVariable("BLOBDESK_TEST_ROOT");
#else
        public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlobDesk");
#endif
        private static readonly object gate = new object();
        public static string Json(object value) { return new JavaScriptSerializer().Serialize(value); }
        public static string Area(string name)
        {
            string dir = Path.Combine(Root, name);
            Directory.CreateDirectory(dir);
            return dir;
        }
        public static string UniqueDir(string area)
        {
            return Directory.CreateDirectory(Path.Combine(Area(area), Guid.NewGuid().ToString("N"))).FullName;
        }
        public static void Log(string line)
        {
            lock (gate) File.AppendAllText(Path.Combine(Area("logs"), DateTime.Today.ToString("yyyy-MM-dd") + ".jsonl"), line + Environment.NewLine, new UTF8Encoding(false));
        }
        public static void SaveSettings(string endpoint, string tenant)
        {
            string file = Path.Combine(Area(""), "connection.json");
            string tmp = file + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, Json(new[]{endpoint,tenant}));
            if (File.Exists(file)) File.Replace(tmp, file, null);
            else File.Move(tmp, file);
        }
    }

    internal sealed class Files
    {
        public readonly Storage Store;
        public Files(Storage store) { Store = store; }

        public void Record(string action, string key, string destination, Action work, string source = null)
        {
            string id = Guid.NewGuid().ToString();
            Storage.OperationId = id;
            Action<string,string> log = (state,error) =>
            {
                var now = DateTime.UtcNow;
                string json = Local.Json(new { utc = now.ToString("o"), operationId = id, state, action, key, source = source ?? key, destination,
                    container = Store.Endpoint, tenantId = Store.Tenant, objectId = Store.ObjectId, user = Store.Actor,
                    device = Environment.MachineName, error });
                Local.Log(json);
                using (var data = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    Store.Put(Names.SystemDir + "/audit/" + now.ToString("yyyy/MM/dd") + "/" + id + "-" + state + ".json", data);
            };
            try
            {
                log("started", "");
                try { work(); }
                catch (Exception e)
                {
                    try { log("error", e.Message); }
                    catch (Exception audit) { throw new IOException(e.Message + "\n結果ログの送信にも失敗しました。" + audit.Message, e); }
                    throw;
                }
                try { log("done", ""); }
                catch (Exception e) { throw new IOException("操作は完了しましたが、結果ログを保存できませんでした。一覧と端末ログを確認してください。\n" + e.Message, e); }
            }
            finally { Storage.OperationId = null; }
        }

        public void NewFolder(string prefix, string name)
        {
            var key = prefix + Names.Part(name) + "/";
            Vacant(key);
            Record("フォルダー作成", key, "", () => Store.Put(key + Names.Marker, Stream.Null));
        }

        private void Vacant(string key)
        {
            string plain = key.TrimEnd('/');
            if (Store.List(Names.Parent(key)).Any(x => String.Equals(x.Key.TrimEnd('/'), plain, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("同名の項目があります。別の名前を指定してください。\n" + key);
        }

        public void Import(string path, string prefix)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("リンク先は取り込み対象外です。\n" + path);
            string name = Names.Part(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)));
            if (Directory.Exists(path))
            {
                NewFolder(prefix, name);
                foreach (string child in Directory.EnumerateFileSystemEntries(path)) Import(child, prefix + name + "/");
                return;
            }
            string key = prefix + name;
            Vacant(key);
            Record("持ち込み", key, key, () =>
            {
                using (var input = File.OpenRead(path)) Store.Put(key, input);
            }, path);
        }

        public void Export(Item item, string dir, string action)
        {
            string dest = Path.Combine(dir, Names.Part(item.Name));
            if (File.Exists(dest) || Directory.Exists(dest)) throw new IOException("持ち出し先に同名の項目があります。\n" + dest);
            if (item.Folder)
            {
                Directory.CreateDirectory(dest);
                foreach (var child in Store.List(item.Key)) Export(child, dest, action);
                return;
            }
            Record(action, item.Key, dest, () =>
            {
                string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".partial");
                try
                {
                    using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) Store.Download(item, file);
                    File.Move(tmp, dest);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            });
        }

        public void Transfer(Item item, string prefix, string name, bool move)
        {
            string dest = prefix + Names.Part(name) + (item.Folder ? "/" : "");
            if (dest == item.Key || (item.Folder && dest.StartsWith(item.Key, StringComparison.Ordinal)))
                throw new IOException("同じ場所または配下のフォルダーへは移動・コピーできません。");
            Vacant(dest);
            var blobs = item.Folder ? Store.List(item.Key, true) : new List<Item>{item};
            if (blobs.Count == 0) throw new IOException("元の項目が見つかりません。一覧を更新してください。");
            if (move && blobs.Any(b => b.Locked)) throw new IOException("編集中のファイルがあります。");
            var targets = new Dictionary<Item,string>();
            foreach (var blob in blobs)
            {
                string target = item.Folder ? dest + blob.Key.Substring(item.Key.Length) : dest;
                Record(move ? "移動先の作成" : "コピー", blob.Key, target, () => targets[blob] = Store.Copy(blob, target));
            }
            if (!move) return;
            foreach (var blob in blobs)
            {
                string target = item.Folder ? dest + blob.Key.Substring(item.Key.Length) : dest;
                Record("移動元の削除", blob.Key, target, () =>
                {
                    string lease = Guid.NewGuid().ToString();
                    Store.Lease(target, lease, "acquire", targets[blob]);
                    try { Store.Delete(blob); }
                    finally { Store.Lease(target, lease, "release"); }
                });
            }
        }

        internal static FileStream TempFile()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        }

        public void BreakLease(Item item)
        {
            if (item.Folder || !item.Locked || String.IsNullOrEmpty(item.Tag))
                throw new IOException("ロック中のファイルを選択してください。");
            Record("強制ロック解除", item.Key, "", () => Store.Lease(item.Key, null, "break", item.Tag));
        }

        public void Delete(Item item)
        {
            var blobs = item.Folder ? Store.List(item.Key, true) : new List<Item>{item};
            if (blobs.Any(x => x.Locked)) throw new IOException("編集中のファイルがあります。");
            foreach (var b in blobs.OrderBy(x => x.Name == Names.Marker))
                Record("削除", b.Key, "", () => Store.Delete(b));
        }
    }
}
