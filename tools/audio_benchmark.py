"""Rebuild the offline calibration set from two pinned, local public test inputs.

No network, player, upload or library writes. See engineering/specs/audio-calibration.md.
"""
import argparse
import ast
import hashlib
import io
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory
from uuid import NAMESPACE_URL, uuid5
import wave
from zipfile import ZipFile

from audio_similarity import compare


DIGITS = "c680098f5d2355ba7cc4bd8b0ca9e0a24c00ebe3b4c552208889a4d28d4fbc2b"
VECTORS = "104be84cac077f6eaa7cc60fb0d3f36abdf587a17d7227aa567895dd1d446051"
SPEAKERS = ("george", "jackson", "lucas", "nicolas", "theo", "yweweler")


def checked(path, digest):
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"Unexpected input version: {path.name}")
    return data


def example(split, group, kind, variant, expected, query, references):
    def identity(name):
        return str(uuid5(NAMESPACE_URL, f"urn:tuvima:benchmark:{group}:{name}"))

    scores = [{"recording_id": identity(key), "score": score}
              for key, reference in references.items() if (score := compare(reference, query)) > 0]
    return dict(split=split, group=group, kind=kind, variant=variant,
                source="acoustid-test-vectors" if group == "acoustid" else "spoken-digit-controls",
                recording_id=identity(expected) if expected is not None else None,
                report=dict(recordings=sorted(scores, key=lambda r: -r["score"])[:10]))


def upstream(data):
    # Parse integer literals only. Never import or execute external test code.
    names = {f"TEST_{key}_FP_RAW": key for key in ("1A", "1B", "1C", "1D", "2")}
    vectors = {names[node.targets[0].id]: ast.literal_eval(node.value)
               for node in ast.parse(data).body if isinstance(node, ast.Assign)
               and isinstance(node.targets[0], ast.Name) and node.targets[0].id in names}
    refs = {key: vectors[key] for key in ("1A", "2")}
    for key in refs:
        yield example("test", "acoustid", "known", key, key, vectors[key], refs)
    for key in ("1B", "1C", "1D"):
        yield example("test", "acoustid", "reencoded", key, "1A", vectors[key], refs)


def read_take(archive, speaker, block):
    # Same words, same order. Every block consumes 50 unique recordings.
    parts = []
    for take in range(block * 5, block * 5 + 5):
        for digit in range(10):
            name = f"free-spoken-digit-dataset-1.0.10/recordings/{digit}_{speaker}_{take}.wav"
            with wave.open(io.BytesIO(archive.read(name))) as audio:
                if audio.getparams()[:3] != (1, 2, 8000):
                    raise ValueError("Unexpected speech format")
                parts.append(audio.readframes(audio.getnframes()))
    return b"".join(parts)


def imprint(directory, pcm, codec=None):
    # Follow audio_identity.fingerprint, retaining uncompressed words for pair comparison.
    source = directory / "take.wav"
    with wave.open(str(source), "wb") as out:
        out.setparams((1, 2, 8000, 0, "NONE", ""))
        out.writeframes(pcm)
    base = ["ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file", "-threads", "1"]
    if codec:
        target = source.with_suffix("." + codec)
        subprocess.run([*base, "-y", "-i", str(source), "-ar", "48000", "-b:a", "96k", str(target)],
                       check=True, timeout=30)
        source = target
    raw = subprocess.check_output([*base, "-t", "120", "-i", str(source), "-map", "0:a:0", "-vn",
                                   "-ac", "1", "-ar", "11025", "-f", "chromaprint", "-fp_format", "raw", "-"],
                                  timeout=30)
    if not raw or len(raw) % 4:
        raise ValueError("Invalid Chromaprint output")
    return struct.unpack(f"={len(raw) // 4}I", raw)


def performances(archive, directory, speaker):
    split = "test" if speaker in SPEAKERS[-2:] else "train"
    takes = [read_take(archive, speaker, i) for i in range(10)]
    prints = [imprint(directory, take) for take in takes]
    refs = dict(enumerate(prints[::2]))
    for key, reference in refs.items():
        original, alternate = takes[2 * key:2 * key + 2]
        other = prints[2 * key + 1]
        yield example(split, speaker, "known", "original", key, reference, refs)
        for codec in ("mp3", "m4a", "opus"):
            yield example(split, speaker, "reencoded", codec, key, imprint(directory, original, codec), refs)
        yield example(split, speaker, "live", "different_take", None, other, refs)
        yield example(split, speaker, "live", "indexed_take", f"alt{key}", other, {**refs, f"alt{key}": other})
        # A changed ending is not evidence for the original recording, even with a long shared prefix.
        cut = int(len(original) * .85) & ~1
        edit = imprint(directory, original[:cut] + alternate[-(len(original) - cut):])
        yield example(split, speaker, "live", "changed_ending", None, edit, refs)
        yield example(split, speaker, "live", "two_ids", None, reference, {**refs, f"duplicate{key}": reference})


def build(digits, vectors):
    rows = list(upstream(checked(vectors, VECTORS)))
    with ZipFile(io.BytesIO(checked(digits, DIGITS))) as archive, TemporaryDirectory() as directory:
        for speaker in SPEAKERS:
            rows.extend(performances(archive, Path(directory), speaker))
    return rows


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("digits", type=Path)
    cli.add_argument("vectors", type=Path)
    args = cli.parse_args()
    print(json.dumps(build(args.digits, args.vectors), separators=(",", ":"), allow_nan=False))
