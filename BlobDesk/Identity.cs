using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace BlobDesk
{
    internal sealed class Identity
    {
        public string Tenant { get; private set; }
        public string Actor { get; private set; }
        public string ObjectId { get; private set; }
        private string token;
        private DateTime expires;

        private readonly Func<string,ProcessStartInfo> cli;

        public Identity(string tenant) : this(tenant, Cli) {}

        internal Identity(string tenant, Func<string,ProcessStartInfo> cli)
        {
            this.cli = cli;
            if (String.IsNullOrWhiteSpace(tenant)) return;
            Guid id;
            if (!Guid.TryParse(tenant, out id)) throw new ArgumentException("テナント ID (GUID) を入力してください。");
            Tenant = id.ToString();
        }

        private static ProcessStartInfo Cli(string arguments)
        {
            foreach (var folder in new[]{Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86})
            {
                string cli = Path.Combine(Environment.GetFolderPath(folder), @"Microsoft SDKs\Azure\CLI2\wbin\az.cmd");
                if (File.Exists(cli)) return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                    "/d /s /c \"\"" + cli + "\" " + arguments + "\"") { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            }
            throw new IOException("Microsoft の Windows MSI 版 Azure CLI を標準の場所にインストールしてください。");
        }

        public void Login()
        {
            string tenantOption = Tenant == null ? "" : " --tenant " + Tenant;
            var info = cli("login" + tenantOption + " --allow-no-subscriptions --output none");
            using (var p = Process.Start(info))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) throw new IOException("Azure CLI へのサインインが完了しませんでした。");
            }
        }

        private static Dictionary<string,object> Claims(string jwt)
        {
            string encoded = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
            return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        }

        // The CLI obtains the token and Azure verifies it on each request. Claims here
        // associate the application audit with that identity across token refreshes.
        internal void AcceptUserToken(string fresh)
        {
            var claims = Claims(fresh);
            if (!claims.ContainsKey("scp") || String.IsNullOrWhiteSpace(Convert.ToString(claims["scp"])) ||
                !claims.ContainsKey("oid") || !claims.ContainsKey("tid") ||
                !String.Equals(Tenant, Convert.ToString(claims["tid"]), StringComparison.OrdinalIgnoreCase))
                throw new IOException("指定テナントのユーザーとしてサインインしてください。");
            string oid = Guid.Parse((string)claims["oid"]).ToString();
            if (ObjectId != null && ObjectId != oid) throw new IOException("CLI のユーザーが変わりました。元のユーザーに戻すか、アプリを再接続してください。");
            DateTime expiry = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(Convert.ToInt64(claims["exp"]));
            if (expiry <= DateTime.UtcNow) throw new IOException("認証の有効期限が切れました。再度サインインしてください。");
            ObjectId = oid;
            Actor = claims.ContainsKey("upn") ? (string)claims["upn"] :
                claims.ContainsKey("preferred_username") ? (string)claims["preferred_username"] : oid;
            expires = expiry;
            token = fresh;
        }

        public string Token()
        {
            lock (this)
            {
                if (token != null && DateTime.UtcNow.AddMinutes(5) < expires) return token;
                if (Tenant == null)
                {
                    const string message = "テナント ID を自動取得できません。「接続設定」でサインインするか、接続先のテナント ID を入力してください。";
                    string current = ReadCli("account show --query tenantId -o tsv --only-show-errors", message);
                    Guid id;
                    if (!Guid.TryParse(current, out id) || id == Guid.Empty) throw new IOException(message);
                    Tenant = id.ToString();
                }
                string fresh = ReadCli("account get-access-token --resource https://storage.azure.com/ --tenant " + Tenant + " --query accessToken -o tsv --only-show-errors",
                    "認証を更新できません。「接続設定」からサインインしてください。");
                AcceptUserToken(fresh);
                return token;
            }
        }

        private string ReadCli(string arguments, string failure)
        {
            var info = cli(arguments);
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = info.RedirectStandardError = true;
            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60000)) { p.Kill(); throw new IOException("Azure CLI の応答がタイムアウトしました。"); }
                errors.GetAwaiter().GetResult();
                if (p.ExitCode != 0) throw new IOException(failure);
                return output.GetAwaiter().GetResult().Trim();
            }
        }
    }
}
