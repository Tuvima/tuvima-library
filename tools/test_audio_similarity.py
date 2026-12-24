import unittest

from audio_similarity import compare


class ComparisonTests(unittest.TestCase):
    def test_signed_and_unsigned_chromaprint_are_equivalent(self):
        words = [0x80000001, 0x90000000, 0xa0000001, 0xb0000002]
        self.assertEqual(compare(words, [word - 2**32 for word in words]), 1)

    def test_vote_needs_a_noninitial_matching_prefix(self):
        for a, b in [([], []), ([0], [0]), ([1, 2], [1, 1 << 18]), ([-1, -1], [-1, -1])]:
            self.assertEqual(compare(a, b), 0)

    def test_offset_penalizes_missing_audio_and_can_be_limited(self):
        source = [i << 18 for i in range(1, 9)]
        shifted = source[2:] + [0, 0]
        for a, b in [(source, shifted), (shifted, source)]:
            self.assertEqual(compare(a, b, max_offset=2), .75)
            self.assertEqual(compare(a, b, max_offset=0), .75)
            self.assertEqual(compare(a, b, max_offset=1), 0)

    def test_bit_error_on_paired_words_ignores_odd_trailing_frame(self):
        self.assertEqual(compare([1, 2, 4 << 18], [0, 2, 3 << 18]), 1 - 1 / 32)

    def test_one_accidental_vote_is_insufficient_for_51_distinct_prefixes(self):
        left = [i << 18 for i in range(51)]
        right = [word ^ (1 << 31) for word in left]
        right[1] = left[1]
        self.assertGreater(compare(left[:50], right[:50]), 0)
        self.assertEqual(compare(left, right), 0)

    def test_low_diversity_and_tied_alignment_match_reference_float4(self):
        # Regression scores measured with pg_acoustid acoustid_compare2.
        self.assertEqual(compare([1] * 80, [0] * 80), 0.795881450176239)
        self.assertEqual(compare([-1, 1 << 18] * 64, [-1, (1 << 18) ^ 1] * 64), 0.8835827708244324)
        a = [i << 18 for i in range(6)]
        b = [i << 18 for i in (0, 2, 1, 4, 3, 0)]
        self.assertEqual(compare(a, b), 0.6354166865348816)

    def test_reject_invalid_word_or_index_before_matching(self):
        for words in [[True], [0.1], [-2**31 - 1], [2**32], [0] * 65537]:
            with self.assertRaises(ValueError):
                compare(words, [0, 1])
        with self.assertRaises(ValueError):
            compare([0, 1], [0, 1], -1)


if __name__ == "__main__":
    unittest.main()
