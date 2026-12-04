using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace BlobDesk
{
    internal sealed class Edit
    {
        private readonly Files files;
        private readonly string lease = Guid.NewGuid().ToString();
        public readonly Item Item;
        public readonly string Path;
        private readonly object leaseGate = new object();
        private readonly object saveGate = new object();
        private Timer heartbeat;
        private bool closed;
        private volatile bool lost;
        private DateTime confirmed;
        private string savedHash;
        private DateTime observedTime;
        private long observedSize = -1;
        private DateTime checkedTime;
        private long checkedSize = -1;
        public volatile string Status = "読み込み中";
        public volatile string LeaseWarning = "";

        private Edit(Files files, Item item)
        {
            this.files = files;
            Item = item;
            string name = Names.Part(item.Name);
            string dir = Local.UniqueDir("edits");
            // Keep metadata outside the document directory to avoid name collisions.
            File.WriteAllText(System.IO.Path.Combine(dir, "origin.json"), Local.Json(new { container = files.Store.Endpoint, key = item.Key, etag = item.Tag }));
            Path = System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(dir, "file")).FullName, name);
        }

        public static Edit Open(Files files, Item item)
        {
            var edit = new Edit(files, item);
            bool acquired = false;
            try
            {
                files.Store.Lease(item.Key, edit.lease, "acquire", item.Tag);
                acquired = true;
                edit.confirmed = DateTime.UtcNow;
                edit.heartbeat = new Timer(edit.Renew, null, 12000, 12000);
                files.Record("編集用の持ち出し", item.Key, edit.Path, () =>
                {
                    string stage = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(edit.Path)), "download.partial");
                    try
                    {
                        using (var local = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                        {
                            files.Store.Download(item, local);
                            edit.savedHash = Hash(local);
                        }
                        File.Move(stage, edit.Path);
                    }
                    finally { if (File.Exists(stage)) File.Delete(stage); }
                });
                edit.Status = "同期済み";
                return edit;
            }
            catch
            {
                if (acquired) edit.Stop(true);
                if (!File.Exists(edit.Path)) edit.Clean();
                throw;
            }
        }

        private static string Hash(Stream stream)
        {
            stream.Position = 0;
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        private void Renew(object unused)
        {
            if (!Monitor.TryEnter(leaseGate)) return;
            try
            {
                if (closed || lost) return;
                if ((DateTime.UtcNow - confirmed).TotalSeconds >= 60) { lost = true; LeaseWarning = "ロック期限切れ"; return; }
                DateTime sent = DateTime.UtcNow;
                files.Store.Lease(Item.Key, lease, "renew");
                confirmed = sent;
                LeaseWarning = "";
            }
            catch (Exception e)
            {
                var se = e as StorageError;
                if ((se != null && (se.Status == 404 || se.Status == 409 || se.Status == 412)) ||
                    (DateTime.UtcNow - confirmed).TotalSeconds >= 60) lost = true;
                LeaseWarning = lost ? "ロック喪失・作業コピーを保持" : "ロック更新待ち：" + e.Message;
            }
            finally { Monitor.Exit(leaseGate); }
        }

        // Closing and periodic synchronization serialize independently of lease renewals.
        public void Sync(bool finish)
        {
            lock (saveGate)
            {
                if (closed) return;
                if (lost) throw new IOException("編集ロックが失われました。作業コピーを取り出してください。");
                var f = new FileInfo(Path);
                if (!f.Exists) throw new IOException("作業ファイルの保存を待っています。");
                DateTime stamp = f.LastWriteTimeUtc;
                long size = f.Length;
                if (!finish && (stamp != observedTime || size != observedSize))
                {
                    observedTime = stamp; observedSize = size;
                    Status = "保存を確認中";
                    return;
                }
                if (!finish && stamp == checkedTime && size == checkedSize) return;
                using (var snapshot = Files.TempFile())
                {
                    using (var source = new FileStream(Path, FileMode.Open, FileAccess.Read,
                        finish ? FileShare.None : FileShare.ReadWrite | FileShare.Delete))
                        source.CopyTo(snapshot);
                    f.Refresh();
                    if (!f.Exists || f.LastWriteTimeUtc != stamp || f.Length != size || snapshot.Length != size)
                        throw new IOException("書き込み中です。保存の完了を待っています。");
                    string hash = Hash(snapshot);
                    if (hash != savedHash)
                    {
                        Status = "アップロード中";
                        snapshot.Position = 0;
                        files.Record("編集の保存", Item.Key, Item.Key, () =>
                        {
                            Item.Tag = files.Store.Put(Item.Key, snapshot, Item.Tag, lease);
                            Item.Size = size;
                            savedHash = hash;
                        }, Path);
                    }
                }
                checkedTime = stamp; checkedSize = size;
                Status = "同期済み";
            }
        }

        public void Finish()
        {
            lock (saveGate)
            {
                Sync(true);
                Stop(false);
                Clean();
            }
        }

        // A failed final upload or an explicit recovery always leaves the working copy on disk.
        public void Keep()
        {
            lock (saveGate) Stop(true);
        }

        private void Stop(bool bestEffort)
        {
            lock (leaseGate)
            {
                if (!closed)
                {
                    try { files.Store.Lease(Item.Key, lease, "release"); }
                    catch { if (!bestEffort) throw; }
                    closed = true;
                    if (heartbeat != null) heartbeat.Dispose();
                }
            }
        }

        private void Clean()
        {
            string filesDir = System.IO.Path.GetDirectoryName(Path);
            string dir = System.IO.Path.GetDirectoryName(filesDir);
            if (File.Exists(Path)) File.Delete(Path);
            // An editor can create additional files beside the document. Keep those for recovery.
            if (Directory.GetFileSystemEntries(filesDir).Length != 0) return;
            Directory.Delete(filesDir);
            File.Delete(System.IO.Path.Combine(dir, "origin.json"));
            Directory.Delete(dir);
        }
    }
}
