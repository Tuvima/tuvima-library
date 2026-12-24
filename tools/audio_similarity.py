"""Offline comparison of two raw Chromaprint sequences for calibration.

Independent implementation of AcoustID's acoustid_compare2 scoring behavior.
Reference: https://github.com/acoustid/pg_acoustid/blob/master/acoustid_compare.c
This measures a pair of fingerprints. It does not simulate server indexing, track
grouping, duration filters or the mapping of AcoustID tracks to recording IDs.
"""
from collections import Counter
from struct import Struct


_FLOAT = Struct("f")
_LAST_KEY = (1 << 14) - 1


def _single(value):
    """Round at the same points as the PostgreSQL float4 scorer."""
    return _FLOAT.unpack(_FLOAT.pack(value))[0]


def _words(values):
    if len(values) > 65536:
        raise ValueError("Fingerprint exceeds the scorer's 16-bit frame index")
    if any(type(word) is not int or not -(1 << 31) <= word < (1 << 32) for word in values):
        raise ValueError("Use signed or unsigned 32-bit Chromaprint words")
    return [word & 0xffffffff for word in values]


def compare(a, b, max_offset=80):
    """Return a similarity from 0 to 1. Offset is in frames, with 0 for unlimited."""
    if type(max_offset) is not int or max_offset < 0:
        raise ValueError("Offset must be a non-negative integer")
    a, b = _words(a), _words(b)
    # Only the last occurrence of each 14-bit prefix votes. Position zero
    # denotes absence and the all-ones prefix is outside the voting loop.
    left = {word >> 18: i for i, word in enumerate(a) if i}
    right = {word >> 18: i for i, word in enumerate(b) if i}
    votes = Counter()
    best = count = 0
    for key in sorted((left.keys() & right.keys()) - {_LAST_KEY}):
        offset = left[key] - right[key]
        if max_offset and abs(offset) > max_offset:
            continue
        votes[offset] += 1
        if votes[offset] > count:  # First offset to reach a tied maximum wins.
            best, count = offset, votes[offset]
    if not count:
        return 0.0

    original = min(len(a), len(b)) & ~1
    a, b = a[max(0, best):], b[max(0, -best):]
    overlap = min(len(a), len(b)) & ~1  # Pairs of 32-bit words.
    if not overlap:
        return 0.0

    first = {word >> 18 for word in a}
    second = {word >> 18 for word in b}
    # The reference clears only the first 16383 bytes of its presence map.
    # The last bucket can carry over from the alignment map or first sequence.
    previous = left.get(_LAST_KEY // 2, 0) >= 256
    unique_a = len(first) - int(previous and _LAST_KEY in first)
    unique_b = len(second) - int((previous or _LAST_KEY in first) and _LAST_KEY in second)
    if count * 50 < max(unique_a, unique_b):
        return 0.0

    errors = sum((a[i] ^ b[i]).bit_count() for i in range(overlap))
    agreement = max(0.0, 1.0 - errors / (16 * overlap))
    raw = _single(agreement * (overlap / original))
    diversity = _single(min(1.0, .5 + _single((unique_a + 10) / len(a)),
                            .5 + _single((unique_b + 10) / len(b))))
    return _single(raw ** (8 - 7 * diversity))
