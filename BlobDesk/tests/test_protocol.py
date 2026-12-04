"""Run the Windows client against a local, paginated Blob REST fixture."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, unquote, urlsplit
from xml.etree import ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, code, body=b"", tag=None):
        self.send_response(code)
        self.send_header("Content-Length", str(len(body)))
        if tag:
            self.send_header("ETag", tag)
        self.end_headers()
        self.wfile.write(body)

    def dispatch(self):
        uri = urlsplit(self.path)
        key = unquote(uri.path).removeprefix("/container").lstrip("/")
        args = parse_qs(uri.query)
        db = self.server.blobs
        req = self.headers
        condition = req.get("If-Match")
        obj = db.get(key)
        if args.get("fixture") == ["expire"]:
            db["着信/移動.txt"] = (b"external", '"external"', None)
            return self.reply(200)
        self.server.ids.append((req["x-ms-client-request-id"], key, self.command))
        if args.get("comp") == ["list"]:
            prefix = args.get("prefix", [""])[0]
            root = ET.Element("EnumerationResults")
            entries = ET.SubElement(root, "Blobs")
            names = set()
            for name in db:
                if name.startswith(prefix):
                    rest = name[len(prefix):]
                    names.add(prefix + rest.split("/")[0] + "/" if "delimiter" in args and "/" in rest else name)
            page = int(args.get("marker", ["0"])[0])
            for name in sorted(names)[page:page + 2]:
                elem = ET.SubElement(entries, "BlobPrefix" if name.endswith("/") else "Blob")
                ET.SubElement(elem, "Name").text = name
                if name in db:
                    data, tag, lease = db[name]
                    props = ET.SubElement(elem, "Properties")
                    for field, value in [("Content-Length", str(len(data))), ("Etag", tag.strip('"')),
                                         ("Last-Modified", "Tue, 01 Dec 2026 12:00:00 GMT"),
                                         ("LeaseStatus", "locked" if lease else "unlocked")]:
                        ET.SubElement(props, field).text = value
            ET.SubElement(root, "NextMarker").text = str(page + 2) if page + 2 < len(names) else ""
            return self.reply(200, ET.tostring(root, encoding="utf-8"))
        if condition and (not obj or obj[1] != condition):
            return self.reply(412)
        if args.get("comp") == ["lease"]:
            if not obj:
                return self.reply(404)
            action = req["x-ms-lease-action"]
            if action == "renew":
                self.server.renewals += 1
            if action == "acquire":
                if obj[2]:
                    return self.reply(409)
                lease = req["x-ms-proposed-lease-id"]
            elif action == "break":
                if not obj[2]:
                    return self.reply(409)
                if req.get("x-ms-lease-break-period") != "0" or req.get("x-ms-lease-id") or not condition:
                    return self.reply(400)
                db[key] = (*obj[:2], None)
                return self.reply(202)
            elif req["x-ms-lease-id"] != obj[2]:
                return self.reply(412)
            else:
                lease = obj[2] if action == "renew" else None
            db[key] = (*obj[:2], lease)
            return self.reply(201)
        if self.command == "GET":
            return self.reply(200, obj[0], obj[1]) if obj else self.reply(404)
        if obj and obj[2] != req.get("x-ms-lease-id"):
            return self.reply(412)
        if self.command == "DELETE":
            del db[key]
            return self.reply(202)
        if key == "reject-target":
            return self.reply(503)
        if obj and req.get("If-None-Match") == "*":
            return self.reply(412)
        data = self.rfile.read(int(req["Content-Length"]))
        if "x-ms-copy-source" in req:
            source = unquote(urlsplit(req["x-ms-copy-source"]).path).removeprefix("/container/")
            if source not in db or db[source][1] != req["x-ms-source-if-match"]:
                return self.reply(412)
            data = db[source][0]
        self.server.sequence += 1
        tag = f'"{self.server.sequence:x}"'
        db[key] = (data, tag, obj[2] if obj else None)
        self.reply(201, tag=tag)

    do_PUT = do_GET = do_DELETE = dispatch


class ProtocolTest(unittest.TestCase):
    def test_windows_client(self):
        compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        with tempfile.TemporaryDirectory(prefix="blobdesk-test-") as tmp:
            exe = Path(tmp) / "scenarios.exe"
            subprocess.run([str(compiler), "/nologo", "/codepage:65001", "/define:BLOB_DESK_TEST",
                            "/main:BlobDesk.Scenarios", f"/out:{exe}", "/r:System.Windows.Forms.dll",
                            "/r:System.Drawing.dll", "/r:System.Xml.Linq.dll", "/r:System.Web.Extensions.dll",
                            *map(str, ROOT.glob("*.cs")), str(ROOT / "tests/Scenarios.cs")], check=True)
            with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
                server.blobs, server.ids, server.sequence, server.renewals = {}, [], 0, 0
                threading.Thread(target=server.serve_forever, daemon=True).start()
                try:
                    subprocess.run([str(exe), f"http://127.0.0.1:{server.server_port}/container"],
                                   env={**os.environ, "BLOBDESK_TEST_ROOT": tmp}, timeout=90, check=True)
                finally:
                    server.shutdown()
                events = [json.loads(v[0]) for k, v in server.blobs.items() if k.startswith(".blobdesk/audit/")]
                self.assertTrue({"started", "done", "error"} <= {e["state"] for e in events})
                self.assertTrue(all(e["objectId"] and e["tenantId"] for e in events))
                breaks = [e for e in events if e["action"] == "強制ロック解除"]
                self.assertEqual(sorted(e["state"] for e in breaks), ["done", "error", "started", "started"])
                for event in breaks:
                    self.assertIn((event["operationId"], event["key"], "PUT"), server.ids)
                self.assertGreaterEqual(server.renewals, 1)
                uploads = [e for e in events if e["action"] == "持ち込み" and e["state"] == "done"]
                self.assertEqual(len(uploads), 1)
                op = uploads[0]
                self.assertIn((op["operationId"], op["key"], "PUT"), server.ids)
                self.assertEqual(op["key"], op["destination"])
                self.assertEqual(Path(op["source"]).name, "受渡し #100%.txt")
                logs = list((Path(tmp) / "logs").glob("*.jsonl"))
                self.assertEqual(len(events), sum(len(p.read_text(encoding="utf-8").splitlines()) for p in logs))


if __name__ == "__main__":
    unittest.main()
