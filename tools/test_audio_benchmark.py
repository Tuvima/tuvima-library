"""Verify the frozen calibration with no network, recordings or optional libraries."""
import json
from pathlib import Path
import unittest

from audio_benchmark import checked, VECTORS
from audio_calibration import fit, measure, passed
from audio_identity import MIN_MARGIN, MIN_SCORE, candidates


class BenchmarkTests(unittest.TestCase):
    def test_locked_holdout_and_deployed_policy(self):
        path = Path(__file__).parent / "fixtures" / "audio-calibration.json"
        rows = json.loads(path.read_text(encoding="utf-8"))
        result = fit(rows)
        self.assertTrue(result["passed"])
        self.assertEqual(result["selected"], {"score": MIN_SCORE, "margin": MIN_MARGIN})
        holdout = [row for row in rows if row["split"] == "test"]
        self.assertEqual((len(rows), len(holdout)), (245, 85))
        self.assertEqual(measure(holdout), result["holdout"])
        self.assertTrue(passed(measure(holdout)))
        self.assertEqual(result["baseline_holdout"]["live"]["strong_wrong"], 10)
        self.assertEqual(result["holdout"]["live"]["true_negative"], 30)
        self.assertEqual(result["holdout"]["reencoded"]["strong_correct"], 26)
        for row in holdout:
            answer = candidates([{"score": r["score"], "recordings": [{"id": r["recording_id"]}]}
                                 for r in row["report"]["recordings"]])
            if answer["review"] == "strong candidate":
                self.assertEqual(answer["recordings"][0]["recording_id"], row["recording_id"])

    def test_unrecognized_benchmark_input_is_refused(self):
        with self.assertRaises(ValueError):
            checked(Path(__file__), VECTORS)
