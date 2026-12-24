import io
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

from audio_continuity import compare, check


class FrameTests(unittest.TestCase):
    def test_missing_inserted_and_changed_bytes(self):
        raw = b"abcdefgh" * 8192
        for tail in [b"r", b"more than four", b"abcd"]:
            self.assertEqual(compare(io.BytesIO(raw + b"1234"), io.BytesIO(raw + tail), 4), 16384)

    @unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "Requires FFmpeg")
    def test_lossless_split_rejoins_the_existing_readback_fixture(self):
        source = Path(__file__).resolve().parents[1] / "tests/MediaEngine.Ingestion.Tests/Fixtures/metadata-readback.flac"
        with tempfile.TemporaryDirectory() as temp:
            tracks = [Path(temp) / f"{i}.flac" for i in range(2)]
            for target, cut in zip(tracks, ["end_sample=2048", "start_sample=2048"]):
                subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-i", source, "-map", "0:a:0",
                                "-af", "atrim=" + cut, target], check=True)
            result = check(source, tracks)
            self.assertEqual(result["boundaries"], [2048])
            self.assertTrue(result["identical"], result)
            self.assertFalse(check(source, tracks[:1])["identical"])
