from contextlib import redirect_stderr, redirect_stdout
import io
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from uuid import UUID

import audio_calibration as calibration
from audio_identity import candidates


def recording(index, score):
    return {"recording_id": str(UUID(int=index)), "score": score}


def row(split, number, kind, *items):
    return {"split": split, "group": split, "kind": kind,
            "recording_id": str(UUID(int=number)) if number else None,
            "report": {"review": "untrusted", "recordings": list(items)}}


def corpus():
    rows = []
    for split, number in (("train", 1), ("test", 2)):
        rows += [row(split, number, "known", recording(number, 1.0)),
                 row(split, number, "reencoded", recording(number, .90), recording(3, .80)),
                 row(split, None, "live", recording(number, .80))]
    return rows


class CalibrationTests(unittest.TestCase):
    def test_decimal_boundaries_shared_with_lookup(self):
        for other, expected in [(.88, "strong candidate"), (.8800000001, "ambiguous")]:
            result = candidates([{"score": score, "recordings": [{"id": str(UUID(int=i))}]}
                                 for i, score in enumerate([.98, other], 1)])
            self.assertEqual(result["review"], expected)
        result = calibration.fit(corpus())
        self.assertEqual(result["selected"], dict(score=.90, margin=.10))
        self.assertEqual(len(result["grid"]), 20)
        self.assertTrue(result["passed"])
        self.assertEqual(result["holdout"]["reencoded"]["runner_up_margin"]["min"], .10)
        self.assertEqual(result["holdout"]["live"]["true_negative"], 1)
        self.assertEqual(result["holdout"]["live"]["wrong_top_score"]["max"], .80)

    def test_fit_uses_only_train_and_evaluates_held_out_mistakes(self):
        rows = corpus()
        rows[1]["report"]["recordings"] = [recording(1, .85)]
        result = calibration.fit(rows)
        self.assertEqual(result["selected"], dict(score=.85, margin=.10))
        self.assertTrue(result["passed"])
        rows[-1]["report"]["recordings"] = [recording(2, .87)]
        changed = calibration.fit(rows)
        self.assertEqual(changed["selected"], result["selected"])
        self.assertEqual(changed["grid"], result["grid"])
        self.assertFalse(changed["passed"])
        self.assertEqual(changed["holdout"]["live"]["strong_wrong"], 1)
        self.assertEqual(changed["baseline_holdout"]["live"]["strong_wrong"], 0)

    def test_strong_error_costs_more_than_a_missed_candidate(self):
        rows = corpus()
        rows[2]["report"]["recordings"] = [recording(1, .95), recording(3, .82)]
        result = calibration.fit(rows)
        self.assertFalse(result["passed"])
        self.assertEqual(result["selected"]["margin"], .15)
        self.assertEqual(result["training"]["reencoded"]["missed"], 1)
        self.assertEqual(result["training"]["live"]["strong_wrong"], 0)

    def test_empty_invalid_or_leaking_rows_fail_closed(self):
        for value in [None, [], {}, [None], corpus()[:3], corpus()[1:]]:
            with self.assertRaises(ValueError):
                calibration.fit(value)
        for field, value in [("recording_id", str(UUID(int=2))), ("group", " TEST "),
                             ("split", "holdout"), ("group", 0), ("recording_id", "invalid"),
                             ("kind", "unknown"), ("report", {}), ("report", {"recordings": [None]})]:
            rows = corpus()
            rows[0][field] = value
            with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                calibration.fit(rows)
        for score in [True, None, "1", -1, 1.1, float("nan"), float("inf")]:
            with self.subTest(score=score), self.assertRaises(ValueError):
                calibration.measure([row("test", 2, "known", recording(2, score))])

    def test_duplicate_candidates_collapse_and_null_labels_count_correctly(self):
        rows = [row("test", 1, "known", recording(1, .50), recording(1, .99), recording(1, .91)),
                row("test", None, "live"), row("test", None, "live", recording(1, .98)),
                row("test", 1, "live", recording(2, .99))]
        counts = calibration.measure(rows)
        self.assertEqual(counts["known"]["strong_correct"], 1)
        self.assertEqual(counts["known"]["runner_up_margin"]["count"], 0)
        self.assertEqual(counts["live"]["true_negative"], 1)
        self.assertEqual(counts["live"]["no_match"], 1)
        self.assertEqual(counts["live"]["strong_wrong"], 2)

    def test_cli_disallows_vacuous_success_in_both_modes(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "reports.json"
            for options in ([], ["--fit"]):
                with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
                    rows = corpus()
                    for example in rows:
                        if example["kind"] == "reencoded":
                            example["report"]["recordings"][0]["score"] = .99
                    path.write_text(json.dumps(rows), encoding="utf-8")
                    self.assertEqual(calibration.main([*options, str(path)]), 0)
                    for example in rows:
                        example["report"]["recordings"] = []
                    path.write_text(json.dumps(rows), encoding="utf-8")
                    self.assertEqual(calibration.main([*options, str(path)]), 1)
                    path.write_text("[]", encoding="utf-8")
                    with self.assertRaises(SystemExit) as error:
                        calibration.main([*options, str(path)])
                    self.assertEqual(error.exception.code, 2)
