"""Loopback-only JSON OpenSubsonic pilot. Give a local test client the separate pilot key.
Use a single OAuth profile token with library.read and playback.read. No redirects or proxy headers.
"""
import argparse
from contextlib import contextmanager
from http.client import HTTPConnection, HTTPException
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import re
import secrets
import shutil
from urllib.parse import parse_qs, urlencode, urlsplit
from uuid import UUID


class Library:
    def __init__(self, port, token):
        self.port, self.token = port, token

    @contextmanager
    def get(self, path, byte_range=None):
        connection = HTTPConnection("127.0.0.1", self.port, timeout=15)
        headers = {"Authorization": "Bearer " + self.token}
        if byte_range:
            if not re.fullmatch(r"bytes=(?:[0-9]{1,18}-[0-9]{0,18}|-[0-9]{1,18})", byte_range):
                raise ValueError()
            headers["Range"] = byte_range
        try:
            route = "/" + path if path.startswith("stream/") else "/api/v1/" + path
            connection.request("GET", route, headers=headers)
            response = connection.getresponse()
            if response.status not in (200, 206):
                raise ValueError()
            yield response
        finally:
            connection.close()

    def read(self, path):
        with self.get(path) as response:
            raw = response.read(2_000_001)
            if len(raw) > 2_000_000:
                raise ValueError()
            return json.loads(raw)

    def verify(self, asset):
        manifest = self.read(f"playback/{asset}/manifest?connectionPath=local")
        if (manifest.get("isVault") is not False or manifest.get("mediaType") != "Music"
                or UUID(manifest["assetId"]) != asset or not manifest.get("directPlaySupported")):
            raise ValueError()
        return manifest

    def search(self, query, offset, count):
        parameters = urlencode(dict(lane="listen", mediaType="Music", grouping="songs", search=query,
                                    offset=max(offset, 0), limit=min(count, 20), includeCatalog="true"))
        result = []
        if count <= 0:
            return result
        for card in self.read("display/browse?" + parameters)["catalog"][:min(count, 20)]:
            if card.get("mediaType") != "Music" or not card.get("assetId"):
                continue
            try:
                asset = UUID(card["assetId"])
                facts = self.verify(asset)
            except (ValueError, KeyError):
                continue
            meta = card.get("listMetadata") or {}
            result.append(dict(id=str(asset), title=card["title"], isDir=False, type="music",
                               artist=meta.get("artist") or "", album=meta.get("album") or "",
                               suffix=facts["sourceExtension"].lstrip(".")))
        return result


class Pilot(BaseHTTPRequestHandler):
    # Neither paths (which contain the pilot key) nor profile metadata belong in logs.
    def log_message(self, *args):
        pass

    def reply(self, error=None, **data):
        result = dict(status="failed" if error else "ok", version="1.16.1", type="Tuvima",
                      serverVersion="pilot", openSubsonic=True, **data)
        if error:
            result["error"] = {"code": error, "message": "Unavailable"}
        raw = json.dumps({"subsonic-response": result}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self):
        try:
            path = urlsplit(self.path)
            params = parse_qs(path.query, max_num_fields=32)
            if (self.headers.get("Origin") or self.headers.get("Host") != f"127.0.0.1:{self.server.server_port}"
                    or not secrets.compare_digest(params.get("apiKey", [""])[0].encode(), self.server.key)):
                return self.reply(40)
            route = path.path.removesuffix(".view")
            library = self.server.library
            if route == "/rest/ping":
                return self.reply()
            if route == "/rest/getOpenSubsonicExtensions":
                return self.reply(openSubsonicExtensions=[{"name": "apiKeyAuthentication", "versions": [1]}])
            if route == "/rest/search3":
                songs = library.search(params.get("query", [""])[0][:256], int(params.get("songOffset", [0])[0]),
                                       int(params.get("songCount", [20])[0]))
                return self.reply(searchResult3={"song": songs, "artist": [], "album": []})
            if route != "/rest/stream":
                return self.reply(70)
            asset = UUID(params["id"][0])
            library.verify(asset)
            with library.get(f"stream/{asset}", self.headers.get("Range")) as source:
                if not source.getheader("Content-Type", "").startswith("audio/"):
                    return self.reply(70)
                self.send_response(source.status)
                for field in ("Content-Type", "Content-Length", "Content-Range", "Accept-Ranges"):
                    if source.getheader(field):
                        self.send_header(field, source.getheader(field))
                self.send_header("Cache-Control", "private, no-store")
                self.end_headers()
                try:
                    shutil.copyfileobj(source, self.wfile)
                except (OSError, HTTPException):
                    self.close_connection = True
        except (ValueError, TypeError, KeyError, AttributeError, HTTPException, OSError):
            self.reply(70)


def pilot(port, key, library):
    if len(key) < 32 or not key.isascii():
        raise ValueError("Use a separate random pilot key with at least 32 ASCII characters")
    server = ThreadingHTTPServer(("127.0.0.1", port), Pilot)
    server.key, server.library = key.encode(), library
    return server


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--engine-port", type=int, default=61495)
    cli.add_argument("--port", type=int, default=4533)
    args = cli.parse_args()
    token, secret = os.environ.get("TUVIMA_PROFILE_TOKEN"), os.environ.get("TUVIMA_PILOT_KEY")
    if not token or not secret or secret == token or args.engine_port == args.port:
        cli.error("Provide distinct TUVIMA_PROFILE_TOKEN and TUVIMA_PILOT_KEY and separate ports")
    with pilot(args.port, secret, Library(args.engine_port, token)) as server:
        server.serve_forever()
