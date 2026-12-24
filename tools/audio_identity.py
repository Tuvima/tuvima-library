"""Inspect recording candidates without modifying files or selecting an album edition."""
import argparse
from decimal import Decimal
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
# Offline review calibration, see engineering/specs/audio-calibration.md.
MIN_SCORE = 0.98
MIN_MARGIN = 0.10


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


def score_margin(ordered):
    if len(ordered) < 2:
        return None
    # Compare the decimal scores as reported. Binary 0.90 - 0.80 falls just below 0.10.
    return Decimal(str(ordered[0]["score"])) - Decimal(str(ordered[1]["score"]))


def strong_match(ordered, min_score=MIN_SCORE, min_margin=MIN_MARGIN):
    if not ordered or ordered[0]["score"] < min_score:
        return False
    margin = score_margin(ordered)
    return margin is None or margin >= Decimal(str(min_margin))


def candidates(results):
    # Collapse repeated matches for the same recording. No result is an edition decision.
    found = {}
    if not isinstance(results, list):
        raise ValueError("Expected a list of matches")
    for match in results:
        if not isinstance(match, dict) or not isinstance(match.get("recordings", []), list):
            raise ValueError("Invalid recording match")
        score = match.get("score")
        if type(score) not in (int, float) or not 0 <= score <= 1:
            raise ValueError("Invalid recording score")
        for recording in match.get("recordings", []):
            if not isinstance(recording, dict) or not isinstance(recording.get("id"), str):
                raise ValueError("Missing recording ID")
            identity = uuid.UUID(recording["id"])
            if not identity.int:
                raise ValueError("Empty recording ID")
            key = str(identity)
            if key not in found or score > found[key]["score"]:
                found[key] = {"recording_id": key, "score": score, "title": str(recording.get("title") or "")[:256]}
    ordered = sorted(found.values(), key=lambda item: (-item["score"], item["recording_id"]))
    strong = strong_match(ordered)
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
