"""Inspect recording candidates without modifying files or selecting an album edition."""
import argparse
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import urllib.parse
import urllib.request
import uuid

LOOKUP_URL = "https://api.acoustid.org/v2/lookup"
LIMIT = 1024 * 1024


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        raise ValueError("Lookup redirected")


def run_local(command):
    return subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                          check=True, timeout=60, stdin=subprocess.DEVNULL, text=True).stdout.strip()


def fingerprint(path):
    path = path.resolve(strict=True)
    if not path.is_file() or path.suffix.lower() not in {
        ".mp3", ".m4a", ".flac", ".wav", ".ogg", ".opus", ".ape", ".wv", ".aac", ".aiff"
    }:
        raise ValueError("Choose a local music file")
    common = ["-v", "error", "-protocol_whitelist", "file"]
    length = float(run_local(["ffprobe", *common, "-show_entries", "format=duration",
                              "-of", "default=nw=1:nk=1", str(path)]))
    if not math.isfinite(length) or length < 10:
        raise ValueError("Duration unavailable or too short")
    value = run_local(["ffmpeg", "-nostdin", *common, "-threads", "1", "-t", "120",
                       "-i", str(path), "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "11025",
                       "-f", "chromaprint", "-fp_format", "base64", "-"])
    if not re.fullmatch(r"[A-Za-z0-9_-]{12,32768}={0,2}", value):
        raise ValueError("Fingerprint unavailable")
    return round(length), value


def lookup(duration, value, key):
    fields = {"client": key, "duration": duration, "fingerprint": value, "meta": "recordings"}
    request = urllib.request.Request(LOOKUP_URL, data=urllib.parse.urlencode(fields).encode("ascii"))
    with urllib.request.build_opener(NoRedirect).open(request, timeout=15) as response:
        raw = response.read(LIMIT + 1)
    if len(raw) > LIMIT:
        raise ValueError("Lookup too large")
    payload = json.loads(raw)
    if not isinstance(payload, dict) or payload.get("status") != "ok":
        raise ValueError("No usable lookup response")
    return candidates(payload.get("results", []))


def candidates(results):
    # Collapse repeated matches for the same recording. No result is an edition decision.
    found = {}
    for match in results:
        score = float(match.get("score", 0))
        if not 0 <= score <= 1:
            continue
        for recording in match.get("recordings", []):
            try:
                identity = uuid.UUID(str(recording.get("id")))
            except ValueError:
                continue
            if not identity.int:
                continue
            key = str(identity)
            if key not in found or score > found[key]["score"]:
                found[key] = {"recording_id": key, "score": score, "title": str(recording.get("title") or "")[:256]}
    ordered = sorted(found.values(), key=lambda item: (-item["score"], item["recording_id"]))
    strong = bool(ordered and ordered[0]["score"] >= 0.90 and
                  (len(ordered) == 1 or ordered[0]["score"] - ordered[1]["score"] >= 0.10))
    return {"review": "strong candidate" if strong else "ambiguous" if ordered else "no match",
            "recordings": ordered[:10]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("file", type=Path)
    parser.add_argument("--send-fingerprint-to-acoustid", action="store_true",
                        help="Send the fingerprint, duration and ACOUSTID_CLIENT_KEY to AcoustID. "
                             "Audio, paths and tags stay local. Review all candidates manually.")
    args = parser.parse_args()
    if args.send_fingerprint_to_acoustid and not os.environ.get("ACOUSTID_CLIENT_KEY"):
        parser.error("Set ACOUSTID_CLIENT_KEY to an authorized application key before requesting a lookup.")
    try:
        duration, value = fingerprint(args.file)
        if args.send_fingerprint_to_acoustid:
            result = lookup(duration, value, os.environ["ACOUSTID_CLIENT_KEY"])
        else:
            result = {"duration": duration, "fingerprint": value, "sent": False}
        print(json.dumps(result, ensure_ascii=True))
    except (OSError, ValueError, TypeError, AttributeError, subprocess.SubprocessError):
        print("Identification failed. Check local FFmpeg Chromaprint support, duration and lookup settings.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
