"""Check digital decoder output against aligned reference PCM. No playback, resampling, or network inputs."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile


def decode(source, target):
    path = str(source.resolve(strict=True))
    flags = ["-v", "error", "-protocol_whitelist", "file"]
    raw = subprocess.check_output(["ffprobe", *flags, "-select_streams", "a:0", "-show_entries",
                                   "stream=sample_rate,channels", "-of", "json", path], timeout=30)
    stream = json.loads(raw)["streams"][0]
    start = target.tell()
    subprocess.run(["ffmpeg", "-nostdin", *flags, "-i", path, "-map", "0:a:0", "-f", "s32le", "-"],
                   stdout=target, check=True, timeout=600)
    channels = int(stream["channels"])
    size = target.tell() - start
    if not size or size % (4 * channels):
        raise ValueError("Empty or incomplete decode")
    return int(stream["sample_rate"]), channels, size // (4 * channels)


def compare(reference, capture, frame_bytes):
    reference.seek(0)
    capture.seek(0)
    offset = 0
    while True:
        a, b = reference.read(65536), capture.read(65536)
        if a != b:
            index = next((i for i, pair in enumerate(zip(a, b)) if pair[0] != pair[1]), min(len(a), len(b)))
            return (offset + index) // frame_bytes
        if not a:
            return None
        offset += len(a)


def check(source, tracks):
    with tempfile.TemporaryFile() as reference, tempfile.TemporaryFile() as capture:
        rate, channels, expected = decode(source, reference)
        boundaries = []
        count = 0
        for path in tracks:
            hz, width, frames = decode(path, capture)
            if (hz, width) != (rate, channels):
                raise ValueError("Sample rate or channel count changed")
            count += frames
            boundaries.append(count)
        mismatch = compare(reference, capture, channels * 4)
        return dict(sample_rate=rate, channels=channels, expected_frames=expected, observed_frames=count,
                    boundaries=boundaries[:-1], first_mismatch=mismatch, identical=mismatch is None)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path)
    parser.add_argument("tracks", type=Path, nargs="+", help="One aligned digital capture, or separate decoded tracks in order")
    options = parser.parse_args()
    report = check(options.reference, options.tracks)
    print(json.dumps(report))
    raise SystemExit(0 if report["identical"] else 1)
