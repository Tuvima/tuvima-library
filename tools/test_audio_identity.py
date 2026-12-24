import unittest
from unittest.mock import patch
from urllib.parse import parse_qs
from uuid import UUID

import audio_identity as audio


def match(score, number):
    return {"score": score, "recordings": [{"id": str(UUID(int=number)), "title": "Recording"}]}


class IdentityTests(unittest.TestCase):
    def test_close_scores_and_weak_matches_need_review(self):
        for matches in [[match(.99, 1), match(.95, 2)], [match(.62, 1)]]:
            self.assertEqual(audio.candidates(matches)["review"], "ambiguous")

    def test_malformed_result_cannot_promote_another_match(self):
        for value in (True, False, -1, 2, "1", None, float("nan"), float("inf")):
            with self.subTest(value=value), self.assertRaises(ValueError):
                audio.candidates([match(.99, 1), match(value, 2)])
        for invalid in (match(.99, 0), {}, {"score": 1, "recordings": [{}]}):
            with self.assertRaises(ValueError):
                audio.candidates([invalid, match(.99, 1)])

    def test_same_recording_is_one_candidate_and_never_a_release(self):
        result = audio.candidates([match(.77, 1), match(.99, 1)])
        self.assertEqual(result["review"], "strong candidate")
        self.assertEqual(len(result["recordings"]), 1)
        self.assertEqual(set(result["recordings"][0]), {"recording_id", "score", "title"})

    @patch("audio_identity.lookup")
    @patch("audio_identity.fingerprint", return_value=(90, "local"))
    @patch("builtins.print")
    def test_default_stays_local(self, output, fingerprint, lookup):
        with patch("sys.argv", ["audio_identity.py", "track.flac"]):
            self.assertEqual(audio.main(), 0)
        lookup.assert_not_called()

    @patch("urllib.request.build_opener")
    def test_only_lookup_fields_sent_by_post(self, opener):
        opener.return_value.open.return_value.__enter__.return_value.read.return_value = b'{"status":"ok"}'
        self.assertEqual(audio.lookup(90, "sample", "test")["review"], "no match")
        request = opener.return_value.open.call_args.args[0]
        self.assertEqual(request.full_url, audio.LOOKUP_URL)
        self.assertEqual(set(parse_qs(request.data.decode())), {"client", "fingerprint", "duration", "meta"})

    def test_evaluator_counts_false_positive_for_a_different_live_recording(self):
        from audio_calibration import measure
        reports = [dict(kind=kind, recording_id=str(UUID(int=expected)), report=audio.candidates([match(score, 1)]))
                   for kind, expected, score in [("known", 1, .98), ("reencoded", 1, .85), ("live", 2, .98)]]
        scores = measure(reports)
        self.assertEqual(scores["known"]["strong_correct"], 1)
        self.assertEqual(scores["reencoded"]["review"], 1)
        self.assertEqual(scores["live"]["strong_wrong"], 1)
