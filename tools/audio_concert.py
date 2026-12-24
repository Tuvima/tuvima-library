"""Replay a fixed concert holdout from labelled FMA metadata and published Chromaprints.

Offline only. No recordings, network, training, or file edits. See engineering/specs/audio-concert-validation.md.
"""
import argparse
from base64 import b64decode
from collections import defaultdict
import csv
import ctypes as ct
from ctypes.util import find_library
from hashlib import sha256
import io
import json
from pathlib import Path
import re
from uuid import UUID

from audio_identity import MIN_MARGIN, MIN_SCORE, candidates
from audio_similarity import compare

# Distinct dated performances, verified against the album labels in the pinned manifest.
PAIRS = (("006342", "080672"), ("024708", "131951"), ("060537", "098302"),
         ("025229", "151275"), ("127328", "137607"), ("018292", "148247"))

METADATA = "a068df0747eb9626e7847f472a9ea73ff3fbff9894102a640b4858d39eaf4558"
DATABASE = "2eb5dc864b92e16344adfdb14bce5e2ed0bd881146360c5595fd6e9b46a2316e"
VENUE = re.compile("golden fest|monty hall|blues alley|gardner museum|occii|cake shop|issue project room|carlos paredes", re.I)
OFFSET = 80
CLIP = 160


def checked(path, expected):
    data = path.read_bytes()
    if sha256(data).hexdigest() != expected:
        raise ValueError(f"Unrecognized benchmark input: {path.name}")
    return data.decode("utf-8")


def decoder():
    library = find_library("chromaprint")
    if not library:
        raise RuntimeError("Install libchromaprint to rebuild the holdout")
    lib = ct.CDLL(library)
    words = ct.POINTER(ct.c_uint32)
    lib.chromaprint_decode_fingerprint.argtypes = [
        ct.c_char_p, ct.c_int, ct.POINTER(words), ct.POINTER(ct.c_int), ct.POINTER(ct.c_int), ct.c_int]
    lib.chromaprint_decode_fingerprint.restype = ct.c_int
    lib.chromaprint_dealloc.argtypes = [ct.c_void_p]
    lib.chromaprint_dealloc.restype = None

    def decode(entry):
        encoded = b64decode(entry["fingerprint"], validate=True)
        if len(encoded) != entry["fingerprint_length"] or entry["algorithm"] != "chromaprint":
            raise ValueError("Unexpected fingerprint format")
        result, length, algorithm = words(), ct.c_int(), ct.c_int()
        if not lib.chromaprint_decode_fingerprint(encoded, len(encoded), ct.byref(result),
                                                 ct.byref(length), ct.byref(algorithm), 1):
            raise ValueError("Fingerprint decoding failed")
        try:
            if algorithm.value != 1 or not 0 <= length.value <= 65536:
                raise ValueError("Unexpected Chromaprint parameters")
            return tuple(result[:length.value]) if length.value else ()
        finally:
            lib.chromaprint_dealloc(result)
    return decode


def index(catalog):
    inverted = defaultdict(list)
    for key, words in catalog.items():
        for prefix, position in {word >> 18: i for i, word in enumerate(words) if i}.items():
            inverted[prefix].append((key, position))
    return inverted


def shortlist(inverted, query):
    # compare() requires at least 2% as many votes for one offset as distinct prefixes.
    # Even the largest allowed offset leaves this suffix. Allow one lost prefix for
    # the reference implementation's last bucket. This removes only zero scores.
    minimum = max(1, (len({word >> 18 for word in query[OFFSET:]}) - 1 + 49) // 50)
    counts, possible = {}, set()
    for prefix, pos in {word >> 18: i for i, word in enumerate(query) if i}.items():
        for key, ref in inverted.get(prefix, ()):
            offset = ref - pos
            if abs(offset) <= OFFSET:
                pair = key, offset
                counts[pair] = counts.get(pair, 0) + 1
                if counts[pair] >= minimum:
                    possible.add(key)
    return possible


def evidence(catalog, inverted, key, query):
    # Removing the true ID exposes the next two candidates. Keep both to test the margin.
    scores = [(compare(catalog[other], query, OFFSET), other)
              for other in shortlist(inverted, query) if other != key]
    others = sorted(((-s, other) for s, other in scores if s > 0))
    return [compare(catalog[key], query, OFFSET), [[other, -s] for s, other in others[:2]]]


def concert(row):
    album = row["album_title"]
    return bool(re.search(r"\blive\b", album, re.I) and VENUE.search(album))


def build(metadata, database):
    labels = list(csv.DictReader(io.StringIO(checked(metadata, METADATA))))
    entries = json.loads(checked(database, DATABASE))
    decode = decoder()
    catalog, selected = {}, {}
    for row in labels:
        key = row["track_id"].zfill(6)
        item = entries[key]
        if key in catalog or item["song_id"] != key or item["song_name"] != row["track_title"]:
            raise ValueError("Mismatched FMA label")
        # Mirror the minimum input duration of the lookup CLI.
        catalog[key] = decode(item) if item["song_duration_s"] >= 10 else ()
        if concert(row):
            selected[key] = row
    if len(catalog) != len(entries) or len(selected) != 311:
        raise ValueError("Unexpected benchmark population")
    if sum(bool(v) for v in catalog.values()) != 9996:
        raise ValueError("Unexpected number of usable fingerprints")
    inverted = index(catalog)
    output = {}
    for key in sorted(selected):
        words = catalog[key]
        start = (len(words) - CLIP) // 2
        if len(words) != 221:
            raise ValueError(f"Unexpected concert fingerprint length: {key}")
        output[key] = [evidence(catalog, inverted, key, words),
                       evidence(catalog, inverted, key, words[start:start + CLIP])]
    pairs = {}
    for a, b in PAIRS:
        if not (catalog[a] and catalog[b] and (a in selected or b in selected)):
            raise ValueError("Missing paired performance")
        for ref, query in ((a, b), (b, a)):
            pairs[ref + "/" + query] = compare(catalog[ref], catalog[query])
    return {"tracks": output, "pairs": pairs}


def classify(key, row, present):
    own, other = row
    matches = ([(key, own)] if present else []) + other
    # Reversible local IDs, never MusicBrainz assignments.
    answer = candidates([dict(score=score, recordings=[dict(id=str(UUID(int=int(track))))])
                         for track, score in matches if score > 0])
    if answer["review"] != "strong candidate":
        return answer["review"]
    hit = UUID(answer["recordings"][0]["recording_id"]).int == int(key)
    return "correct" if present and hit else "wrong"


def summarize(rows):
    results = {}
    for i, name in enumerate(("full", "excerpt")):
        for present in (True, False):
            counts = dict.fromkeys(("correct", "wrong", "ambiguous", "no match"), 0)
            for key, cases in rows.items():
                counts[classify(key, cases[i], present)] += 1
            results[name + (" indexed" if present else " absent")] = counts
    return dict(score=MIN_SCORE, margin=MIN_MARGIN, tracks=len(rows), results=results)


def report(evidence_set):
    rows = evidence_set["tracks"]
    result = summarize(rows)
    result["highest_other_score"] = {
        name: max((s for cases in rows.values() for _, s in cases[i][1]), default=0)
        for i, name in enumerate(("full", "excerpt"))}
    result["performance_pairs"] = evidence_set["pairs"]
    return result


def save_format(data):
    # One record per line for review. Only identifiers and scores leave the benchmark.
    rows = ",\n".join("    " + json.dumps(key) + ": " + json.dumps(value)
                       for key, value in sorted(data["tracks"].items()))
    return ('{\n  "pairs": ' + json.dumps(data["pairs"], sort_keys=True)
            + ',\n  "tracks": {\n' + rows + '\n  }\n}\n')


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("metadata", type=Path)
    parser.add_argument("database", type=Path)
    options = parser.add_mutually_exclusive_group()
    options.add_argument("--scores", action="store_true", help="Print compact evidence instead of totals")
    options.add_argument("--verify", type=Path, help="Require an exact match to a frozen evidence file")
    args = parser.parse_args()
    data = build(args.metadata, args.database)
    if args.verify and data != json.loads(args.verify.read_text(encoding="utf-8")):
        parser.error("The rebuilt evidence differs from the frozen concert holdout")
    print(save_format(data) if args.scores else json.dumps(report(data), indent=2) + "\n", end="")
