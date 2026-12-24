"""Offline checks for concert selection, candidate pruning and open-set decisions."""
from random import Random
import unittest

from audio_concert import OFFSET, classify, concert, evidence, index, shortlist
from audio_similarity import compare


class ConcertTests(unittest.TestCase):
    def test_live_label_and_venue_are_both_required(self):
        for album in ("Live at the 2014 Golden Festival", "LIVE @ Monty Hall, 11/9/2016"):
            self.assertTrue(concert({"album_title": album}))
        for album in ("", "Golden Festival", "Alive at Monty Hall", "Live in Concert", "Live on WFMU"):
            self.assertFalse(concert({"album_title": album, "track_title": "Live at Blues Alley"}))

    def test_shortlist_preserves_every_nonzero_score_in_both_directions(self):
        rng = Random(231)
        full = [rng.getrandbits(32) for _ in range(260)]
        repeated = full[:16] * 12
        samples = [full, full[30:190], full[OFFSET:], full[OFFSET + 1:],
                   [word ^ 1 for word in full], repeated, repeated[12:],
                   [], [0], [0, 1], [0xffffffff] * 90, [0] * 221]
        samples += [[rng.getrandbits(32) for _ in range(n)] for n in (2, 83, 160, 221)]
        catalog = dict(enumerate(samples))
        inverted = index(catalog)
        self.assertEqual(compare(full, full[OFFSET:]), 1)
        self.assertEqual(compare(full, full[OFFSET + 1:]), 0)
        for number, query in catalog.items():
            with self.subTest(number=number):
                scores = {key: compare(ref, query) for key, ref in catalog.items()}
                exhaustive = {key: score for key, score in scores.items() if score > 0}
                filtered = {key: scores[key] for key in shortlist(inverted, query) if scores[key] > 0}
                self.assertEqual(filtered, exhaustive)

    def test_removing_the_target_preserves_two_rivals_in_score_order(self):
        query = [i << 18 for i in range(221)]
        catalog = {"000001": query, "000002": [word ^ 3 for word in query],
                   "000003": query[:], "000004": query[:]}
        row = evidence(catalog, index(catalog), "000001", query)
        self.assertEqual(row, [1.0, [["000003", 1.0], ["000004", 1.0]]])
        self.assertEqual(classify("000001", row, False), "ambiguous")

    def test_production_cutoff_and_margin_apply_with_and_without_target(self):
        row = [.98, [["000002", .88]]]
        self.assertEqual(classify("000001", row, True), "correct")
        self.assertEqual(classify("000001", row, False), "ambiguous")
        self.assertEqual(classify("000001", [1, []], False), "no match")
        row = [.81, [["000002", .99], ["000003", .90]]]
        self.assertEqual(classify("000001", row, False), "ambiguous")
        row = [.81, [["000002", .99], ["000003", .89]]]
        self.assertEqual(classify("000001", row, False), "wrong")
        self.assertEqual(classify("000001", row, True), "wrong")


class ConcertHoldoutTests(unittest.TestCase):
    def test_frozen_concert_results_through_production_classifier(self):
        import json
        from pathlib import Path
        from audio_concert import PAIRS, report

        fixture = Path(__file__).parent / "fixtures/audio-concert.json"
        data = json.loads(fixture.read_text(encoding="utf-8"))
        result = report(data)
        self.assertEqual(result["tracks"], 311)
        for name in ("full", "excerpt"):
            self.assertEqual(result["results"][name + " indexed"]["correct"], 311)
            self.assertEqual(result["results"][name + " absent"]["wrong"], 0)
        self.assertEqual(result["results"]["full absent"]["ambiguous"], 306)
        self.assertEqual(result["results"]["excerpt absent"]["ambiguous"], 311)
        self.assertAlmostEqual(result["highest_other_score"]["full"], .2221590877)
        self.assertAlmostEqual(result["highest_other_score"]["excerpt"], .275)
        self.assertEqual(len(PAIRS), 6)
        for a, b in PAIRS:
            for key in (a + "/" + b, b + "/" + a):
                self.assertEqual(result["performance_pairs"][key], 0)
