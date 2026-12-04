using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BlobDesk
{
    internal static class Scenarios
    {
        static int checks;
        static void Check(bool value,string message)
        {
            if (!value) throw new Exception(message);
            checks++;
        }
        static void Fails<T>(Action work) where T : Exception
        {
            try { work(); } catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        static MemoryStream Bytes(string value) { return new MemoryStream(Encoding.UTF8.GetBytes(value)); }
        static string TestToken(string tenant,string user,string scope)
        {
            var claims = new { tid=tenant, oid=user, scp=scope, upn="tester@example.invalid", exp=4102444800L };
            return "test." + Convert.ToBase64String(Encoding.UTF8.GetBytes(Local.Json(claims))).TrimEnd('=').Replace('+','-').Replace('/','_') + ".test";
        }
        static string Read(Storage s,Item item)
        {
            using (var data = new MemoryStream()) { s.Download(item,data); return Encoding.UTF8.GetString(data.ToArray()); }
        }
        static void CheckTenantDiscovery()
        {
            string tenant = Guid.NewGuid().ToString();
            string result = tenant.ToUpperInvariant();
            string token = TestToken(tenant, Guid.NewGuid().ToString(), "user_impersonation");
            var commands = new List<string>();
            Func<string,ProcessStartInfo> cli = command =>
            {
                commands.Add(command);
                string output = command.StartsWith("account show ") ? result :
                    command.StartsWith("account get-access-token ") ? token : "";
                return new ProcessStartInfo(Application.ExecutablePath, "--mock-cli " + output) {UseShellExecute=false, CreateNoWindow=true};
            };
            var automatic = new Identity("  ", cli);
            automatic.Login();
            Check(automatic.Token()==token && automatic.Tenant==tenant, "resolve tenant after sign-in");
            Check(commands.SequenceEqual(new[]{"login --allow-no-subscriptions --output none",
                "account show --query tenantId -o tsv --only-show-errors",
                "account get-access-token --resource https://storage.azure.com/ --tenant "+tenant+" --query accessToken -o tsv --only-show-errors"}),
                "CLI sign-in, discovery and tenant-pinned token order");
            Check(automatic.Token()==token && commands.Count==3, "reuse resolved session");
            commands.Clear();
            var manual = new Identity(tenant, cli);
            manual.Login();
            Check(manual.Token()==token && commands.Count==2 && commands[0].StartsWith("login --tenant "+tenant),
                "manual and saved tenants bypass discovery");
            commands.Clear();
            result = "invalid-tenant";
            Fails<IOException>(()=>new Identity("",cli).Token());
            Check(commands.Count==1 && commands[0].StartsWith("account show"), "reject malformed CLI output before token request");
            result = "exit-error";
            Fails<IOException>(()=>new Identity("",cli).Token());
            result = Guid.NewGuid().ToString();
            Fails<IOException>(()=>new Identity("",cli).Token());
            result = tenant;
            Check(new Identity("",cli).Token()==token, "use existing CLI sign-in");
        }
        [STAThread]
        static void Main(string[] args)
        {
            if (args[0]=="--mock-cli")
            {
                if (args.Length > 1 && args[1]=="exit-error") Environment.ExitCode=1;
                else if (args.Length > 1) Console.WriteLine(args[1]);
                return;
            }
            CheckTenantDiscovery();
            var s = new Storage(new Uri(args[0]));
            var other = new Storage(new Uri(args[0]));
            var files = new Files(s);
            string local = Local.Area("input");
            var identity = new Identity(Guid.NewGuid().ToString());
            string oid = Guid.NewGuid().ToString();
            string token = TestToken(identity.Tenant,oid,"user_impersonation");
            identity.AcceptUserToken(token);
            Check(identity.Actor=="tester@example.invalid" && identity.ObjectId==oid && identity.Token()==token,"delegated user");
            Fails<IOException>(()=>identity.AcceptUserToken(TestToken(identity.Tenant,Guid.NewGuid().ToString(),"user_impersonation")));
            Fails<IOException>(()=>identity.AcceptUserToken(TestToken(Guid.NewGuid().ToString(),oid,"user_impersonation")));
            Fails<IOException>(()=>identity.AcceptUserToken(TestToken(identity.Tenant,oid,"")));
            Fails<ArgumentException>(() => new Identity("tenant & whoami"));
            Fails<ArgumentException>(() => new Storage("https://storage.example.net/demo",identity));
            Fails<ArgumentException>(() => new Storage("https://examplestorage.blob.core.windows.net/demo?sig=example",identity));
            Check(new Storage("https://examplestorage.blob.core.windows.net/demo/",identity).Endpoint.EndsWith("/demo"),"endpoint");
            Fails<IOException>(() => Names.Part("../escape"));
            Fails<IOException>(() => Names.Part("COM1.txt"));
            Fails<IOException>(() => Names.Part(".BLOBDESK"));
            using (var window = new Window()) Check(window.Controls.Count > 0, "main view");
            foreach (float points in new[]{9.5f, 14.25f, 19f})
            using (var font = new Font("Yu Gothic UI", points))
            using (var owner = new Form {Font = font})
            using (var dialog = new ConnectionDialog(owner, "endpoint", "tenant", true))
            using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
            {
                dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                var connect = (Button)dialog.AcceptButton;
                var cancel = (Button)dialog.CancelButton;
                foreach (var button in new[]{connect, cancel})
                {
                    var bounds = dialog.RectangleToClient(button.Parent.RectangleToScreen(button.Bounds));
                    Check(dialog.ClientRectangle.Contains(bounds) && button.Height >= button.PreferredSize.Height &&
                        button.Width >= button.PreferredSize.Width, "settings button clipped at " + points);
                }
                Check(connect.Right <= cancel.Left && dialog.Login && dialog.Endpoint=="endpoint" && dialog.Tenant=="tenant",
                    "connection dialog inputs and button spacing");
            }
            using (var icons = new FileIcons(22))
            {
                string key = icons.For(new Item {Key="folder/",Folder=true});
                Check(icons.Images.Images.ContainsKey(key),"Explorer folder icon");
                foreach (var extension in new[]{"txt","pdf","xlsx","csv","zip","sql","png","unknown"})
                {
                    string fileKey = icons.For(new Item { Key = "document." + extension });
                    Check(icons.Images.Images.ContainsKey(fileKey) && fileKey != key, "extension icon for " + extension);
                    Check(icons.For(new Item {Key = "another." + extension.ToUpperInvariant()}) == fileKey, "reuse extension icon");
                }
            }

            string input = Path.Combine(local,"受渡し #100%.txt"); File.WriteAllText(input,"one",new UTF8Encoding(false));
            files.NewFolder("","共有"); files.Import(input,"共有/");
            files.NewFolder("共有/","空"); files.NewFolder("","着信");
            Check(s.List("").Count == 2,"hidden audit root / pagination");
            Check(s.List("共有/空/").Count == 0,"empty directory marker");
            var item = s.List("共有/").Single(b=>!b.Folder);
            Check(Read(s,item)=="one","import");
            Fails<IOException>(()=>files.Import(input,"共有/"));
            var edit = Edit.Open(files,item);
            var competing = other.List("共有/").Single(b=>!b.Folder);
            Check(competing.Locked,"visible lease");
            // Hold the document through the first periodic renewal.
            Thread.Sleep(13500);
            Check(edit.LeaseWarning=="","heartbeat");
            Fails<StorageError>(()=>other.Lease(item.Key,Guid.NewGuid().ToString(),"acquire"));
            Fails<StorageError>(()=>other.Delete(competing));
            Fails<StorageError>(()=>other.Put(item.Key,Bytes("racing"),competing.Tag));
            File.WriteAllText(edit.Path,"two!",new UTF8Encoding(false));
            edit.Sync(false); edit.Sync(false);
            var updated = other.List("共有/").Single(b=>!b.Folder);
            Check(Read(other,updated)=="two!" && updated.Tag!=competing.Tag,"background upload");
            using (var handle=new FileStream(edit.Path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
                Fails<IOException>(()=>edit.Finish());
            File.WriteAllText(edit.Path,"three",new UTF8Encoding(false)); edit.Finish();
            Check(!File.Exists(edit.Path),"clean edit");
            updated = other.List("共有/").Single(b=>!b.Folder);
            Check(!updated.Locked && Read(s,updated)=="three","final sync and release");
            Fails<StorageError>(()=>other.Delete(competing));
            string dest = Local.Area("output");
            files.Export(s.List("").Single(b=>b.Name=="共有"),dest,"持ち出し");
            Check(File.ReadAllText(Path.Combine(dest,"共有",item.Name))=="three","export");
            Check(Directory.Exists(Path.Combine(dest,"共有","空")),"empty directory export");
            Fails<IOException>(()=>files.Export(s.List("").Single(b=>b.Name=="共有"),dest,"持ち出し"));

            var folder = s.List("").Single(b=>b.Name=="共有");
            files.Transfer(folder,"着信/","複製",false);
            Check(s.List("着信/複製/").Count==2,"folder copy");
            Fails<IOException>(()=>files.Transfer(folder,folder.Key,"sub",true));
            files.Transfer(updated,"着信/","移動.txt",true);
            Check(s.List("共有/").All(x=>x.Folder),"move source removed");
            var moved = s.List("着信/").Single(x=>!x.Folder);
            Check(Read(s,moved)=="three","move destination intact");
            Fails<StorageError>(()=>files.Transfer(moved,"","reject-target",true));
            Check(Read(s,moved)=="three","failed copy leaves source");
            var interrupted = Edit.Open(files,moved);
            var secondClient = new Files(other);
            var locked = other.List("着信/").Single(x=>!x.Folder);
            Fails<StorageError>(()=>secondClient.BreakLease(new Item {Key=locked.Key, Locked=true, Tag="\"old\""}));
            Check(other.List("着信/").Single(x=>!x.Folder).Locked,"keep lock on stale selection");
            secondClient.BreakLease(locked);
            Check(!other.List("着信/").Single(x=>!x.Folder).Locked && Read(other,moved)=="three","force unlock preserves blob");
            string nextLease = Guid.NewGuid().ToString();
            other.Lease(moved.Key,nextLease,"acquire",moved.Tag);
            File.WriteAllText(interrupted.Path,"unsent after break",new UTF8Encoding(false));
            Fails<StorageError>(()=>interrupted.Sync(true));
            interrupted.Keep();
            Check(File.ReadAllText(interrupted.Path)=="unsent after break" && other.List("着信/").Single(x=>!x.Folder).Locked,
                "old editor preserves draft and cannot release new lease");
            other.Lease(moved.Key,nextLease,"release");
            var recovery = Edit.Open(files,moved);
            File.WriteAllText(recovery.Path,"keep my edits",new UTF8Encoding(false));
            // Fixture simulates expiry and a write by a different client.
            using (new System.Net.WebClient().OpenRead(args[0]+"/?fixture=expire")) {}
            Fails<StorageError>(()=>recovery.Sync(true));
            recovery.Keep();
            Check(File.ReadAllText(recovery.Path)=="keep my edits","preserve unsynced file");
            Check(Read(s,s.List("着信/").Single(x=>!x.Folder))=="external","preserve competing write");
            files.Delete(folder);
            Check(s.List("").All(b=>b.Key!=folder.Key),"recursive delete");
            Local.SaveSettings("https://examplestorage.blob.core.windows.net/demo",identity.Tenant);
            Local.SaveSettings("https://examplestorage.blob.core.windows.net/demo2",identity.Tenant);
            Check(File.ReadAllText(Path.Combine(Local.Root,"connection.json")).Contains("demo2"),"persist settings");
            Console.WriteLine(checks + " application checks passed.");
        }
    }
}
