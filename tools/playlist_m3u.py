"""Exchange a saved library playlist using an authorized Tuvima application.

Set TUVIMA_API_KEY for the target engine. Export requires library read access.
Import requires collection write and library read access. Files use UTF-8.
Use a new output file for export. Import appends missing tracks only and
prints a JSON report with unresolved line numbers. The exported work URIs
identify tracks on this engine and do not grant playback access.
"""
import argparse
import base64
import http.client
import json
import os
from pathlib import Path
import sys
from urllib.parse import urlsplit
from uuid import UUID


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["export", "import"])
    parser.add_argument("playlist", type=UUID)
    parser.add_argument("file", type=Path)
    parser.add_argument("--engine", default="http://127.0.0.1:61495")
    args = parser.parse_args()
    engine = urlsplit(args.engine)
    if (not engine.hostname or engine.username or engine.password
            or engine.query or engine.fragment or engine.path not in ("", "/")):
        parser.error("Provide the engine origin without a path or credentials.")
    if engine.scheme == "https":
        connection = http.client.HTTPSConnection(engine.hostname, engine.port, timeout=60)
    elif engine.scheme == "http" and engine.hostname in ("127.0.0.1", "::1", "localhost"):
        connection = http.client.HTTPConnection(engine.hostname, engine.port, timeout=60)
    else:
        parser.error("Use HTTPS for a remote engine.")
    key = os.environ.get("TUVIMA_API_KEY")
    if not key:
        parser.error("Set TUVIMA_API_KEY for this engine.")
    extension = args.file.suffix.lower().lstrip(".")
    if extension not in ("m3u", "m3u8"):
        parser.error("Provide a .m3u or .m3u8 file.")
    headers = {"X-Api-Key": key}
    route = f"/collections/{args.playlist}/m3u"
    try:
        if args.operation == "export":
            connection.request("GET", f"{route}?format={extension}", headers=headers)
        else:
            with args.file.open("rb") as source:
                data = source.read(4 * 1024 * 1024 + 1)
            if len(data) > 4 * 1024 * 1024:
                parser.error("Import is limited to 4 MiB.")
            headers["Content-Type"] = "application/json"
            body = json.dumps({"content": base64.b64encode(data).decode("ascii")}).encode("ascii")
            connection.request("POST", route, body=body, headers=headers)
        response = connection.getresponse()
        if response.status != 200:
            parser.error(f"Engine returned HTTP {response.status}.")
        payload = response.read()
        if args.operation == "export":
            with args.file.open("xb") as destination:
                destination.write(payload)
        else:
            sys.stdout.buffer.write(payload + b"\n")
    finally:
        connection.close()


if __name__ == "__main__":
    main()
