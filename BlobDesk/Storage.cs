using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BlobDesk
{
    internal sealed class Item
    {
        public string Key, Tag, Modified;
        public long Size;
        public bool Folder, Locked;
        public string Name { get { return Key.TrimEnd('/').Split('/').Last(); } }
        public string Extension
        {
            get
            {
                int dot = Name.LastIndexOf('.');
                return dot < 0 ? "" : Name.Substring(dot);
            }
        }
    }

    internal static class Names
    {
        public const string Marker = ".blobdesk-folder";
        public const string SystemDir = ".blobdesk";

        public static string Part(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > 255 ||
                value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                value.EndsWith(".") || value.EndsWith(" ") ||
                String.Equals(value, Marker, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(value, SystemDir, StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(value, @"^(CON|CONIN\$|CONOUT\$|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(\s*\.|$)", RegexOptions.IgnoreCase))
                throw new IOException("Windows で扱えない名前、または予約名です。");
            return value;
        }

        public static string Parent(string key)
        {
            int split = key.TrimEnd('/').LastIndexOf('/');
            return split < 0 ? "" : key.Substring(0, split + 1);
        }

        public static string ETag(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new IOException("Blob の ETag を取得できません。");
            return "\"" + value.Trim('"') + "\"";
        }
    }

    internal sealed class StorageError : IOException
    {
        public readonly int Status;
        public StorageError(int status, string code) : base(
            status == 409 || status == 412 ? "他の端末が編集中、同名の項目が存在、または内容が変更されました。一覧を更新してください。 (" + code + ")" :
            status == 403 ? "アクセスが拒否されました。Blob データのロールとネットワーク制限を確認してください。 (" + code + ")" :
            "Blob への要求に失敗しました。HTTP " + status + " (" + code + ")")
        { Status = status; }
    }

    internal sealed class Storage
    {
        private readonly Identity identity;
        [ThreadStatic] public static string OperationId;
        public readonly string Endpoint;
        public Storage(string address, Identity identity)
        {
            if (identity == null) throw new ArgumentNullException("identity");
            Uri uri;
            if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out uri) ||
                uri.Scheme != "https" || !uri.IsDefaultPort ||
                !Regex.IsMatch(uri.Host, @"^[a-z0-9]{3,24}\.blob\.core\.windows\.net$") ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0 ||
                !Regex.IsMatch(uri.AbsolutePath, @"^/[a-z0-9](?:[a-z0-9-]{1,61}[a-z0-9])/?$"))
                throw new ArgumentException("Azure Public Cloud のコンテナー URL を指定してください。クエリ文字列は取り除いてください。");
            Endpoint = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            this.identity = identity;
        }

#if BLOB_DESK_TEST
        // Offline protocol tests use an isolated loopback HTTP fixture.
        internal Storage(Uri fixture)
        {
            if (!fixture.IsLoopback || fixture.Scheme != "http") throw new ArgumentException();
            Endpoint = fixture.AbsoluteUri.TrimEnd('/');
        }
#endif

        public string Actor { get { return identity == null ? "fixture" : identity.Actor; } }
        public string ObjectId { get { return identity == null ? "fixture" : identity.ObjectId; } }
        public string Tenant { get { return identity == null ? "fixture" : identity.Tenant; } }

        private string Address(string key)
        {
            if (key.Length != 0)
                foreach (string part in key.Split('/'))
                    if (part != Names.Marker && part != Names.SystemDir) Names.Part(part);
            string path = key.Length == 0 ? "" : "/" + String.Join("/", key.Split('/').Select(Uri.EscapeDataString));
            return Endpoint + path;
        }

        private HttpWebResponse Request(string method, string key, string parameters = "",
            IDictionary<string,string> headers = null, Stream body = null)
        {
            var req = (HttpWebRequest)WebRequest.Create(Address(key) + (parameters.Length == 0 ? "" : "?" + parameters.TrimStart('&')));
            req.Method = method;
            req.AllowAutoRedirect = false;
            req.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            req.Timeout = 300000;
            req.ReadWriteTimeout = 60000;
            req.AllowWriteStreamBuffering = false;
            req.Headers["x-ms-version"] = "2021-12-02";
            req.Headers["x-ms-date"] = DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture);
            req.Headers["x-ms-client-request-id"] = OperationId ?? Guid.NewGuid().ToString();
            req.UserAgent = "BlobDesk/1.0";
            if (identity != null) req.Headers["Authorization"] = "Bearer " + identity.Token();
            if (headers != null) foreach (var h in headers) req.Headers[h.Key] = h.Value;
            try
            {
                if (method == "PUT")
                {
                    req.ContentLength = body == null ? 0 : body.Length - body.Position;
                    if (req.ContentLength > 0)
                        using (var output = req.GetRequestStream()) body.CopyTo(output);
                }
                var response = (HttpWebResponse)req.GetResponse();
                if ((int)response.StatusCode >= 300)
                {
                    response.Close();
                    throw new IOException("接続先のリダイレクトを受信しました。接続設定を確認してください。");
                }
                return response;
            }
            catch (WebException e)
            {
                using (var response = e.Response as HttpWebResponse)
                {
                    if (response != null)
                        throw new StorageError((int)response.StatusCode, response.Headers["x-ms-error-code"] ?? response.StatusCode.ToString());
                }
                throw new IOException("ストレージと通信できません。接続状態を確認してください。 (" + e.Status + ")");
            }
        }

        public List<Item> List(string prefix, bool recursive = false)
        {
            var items = new List<Item>();
            string next = "";
            do
            {
                string args = "&restype=container&comp=list&prefix=" + Uri.EscapeDataString(prefix)
                    + (recursive ? "" : "&delimiter=%2F") + "&marker=" + Uri.EscapeDataString(next);
                using (var response = Request("GET", "", args))
                using (var stream = response.GetResponseStream())
                {
                    var root = XElement.Load(stream);
                    foreach (var blob in root.Element("Blobs").Elements())
                    {
                        var name = blob.Element("Name");
                        string key = (bool?)name.Attribute("Encoded") == true ? Uri.UnescapeDataString(name.Value) : name.Value;
                        if (key.StartsWith(Names.SystemDir + "/", StringComparison.OrdinalIgnoreCase) || !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        var props = blob.Element("Properties");
                        var folder = blob.Name.LocalName == "BlobPrefix";
                        if (!recursive && key.EndsWith("/" + Names.Marker, StringComparison.Ordinal)) continue;
                        items.Add(new Item { Key = key, Folder = folder, Tag = folder ? null : Names.ETag((string)props.Element("Etag")),
                            Size = folder ? 0 : (long)props.Element("Content-Length"), Modified = folder ? "" : (string)props.Element("Last-Modified"),
                            Locked = !folder && (string)props.Element("LeaseStatus") == "locked" });
                    }
                    next = (string)root.Element("NextMarker");
                }
            } while (!String.IsNullOrEmpty(next));
            return items;
        }

        private static Dictionary<string,string> Conditions(string tag, string lease)
        {
            var h = new Dictionary<string,string>();
            if (tag != null) h["If-Match"] = tag;
            if (lease != null) h["x-ms-lease-id"] = lease;
            return h;
        }

        public string Put(string key, Stream input, string tag = null, string lease = null)
        {
            CheckSize(input.Length - input.Position);
            var headers = Conditions(tag, lease);
            if (tag == null) headers["If-None-Match"] = "*";
            headers["x-ms-blob-type"] = "BlockBlob";
            using (var response = Request("PUT", key, "", headers, input)) return Names.ETag(response.Headers["ETag"]);
        }

        private static void CheckSize(long size)
        {
            if (size > 5000L * 1024 * 1024) throw new IOException("この操作で扱えるファイルは 5,000 MiB までです。");
        }

        public string Copy(Item source, string target)
        {
            CheckSize(source.Size);
            var h = new Dictionary<string,string> { {"x-ms-copy-source",Address(source.Key)},
                {"x-ms-blob-type","BlockBlob"}, {"x-ms-source-if-match",source.Tag}, {"If-None-Match","*"} };
            if (identity != null) h["x-ms-copy-source-authorization"] = "Bearer " + identity.Token();
            using (var result = Request("PUT",target,"",h)) return Names.ETag(result.Headers["ETag"]);
        }

        public void Download(Item item, Stream output)
        {
            using (var response = Request("GET", item.Key, "", Conditions(item.Tag, null)))
            using (var stream = response.GetResponseStream())
            {
                long start = output.Position;
                stream.CopyTo(output);
                if (output.Position - start != item.Size) throw new IOException("受信サイズが一致しません。再度取得してください。");
            }
        }

        public void Delete(Item item)
        {
            using (Request("DELETE", item.Key, "", Conditions(item.Tag, null))) {}
        }

        public void Lease(string key, string id, string action, string tag = null)
        {
            var h = Conditions(tag, action == "acquire" ? null : id);
            h["x-ms-lease-action"] = action;
            if (action == "break") h["x-ms-lease-break-period"] = "0";
            if (action == "acquire") { h["x-ms-proposed-lease-id"] = id; h["x-ms-lease-duration"] = "60"; }
            using (Request("PUT", key, "&comp=lease", h)) {}
        }
    }
}
