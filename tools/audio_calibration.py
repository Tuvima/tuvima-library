"""Evaluate the review thresholds on labelled AcoustID reports. Never sends data or edits tags."""
import argparse
import json
from pathlib import Path
import uuid

from audio_identity import candidates


def measure(rows):
    by_kind = {kind: dict(samples=0, strong_correct=0, strong_wrong=0, review=0, no_match=0)
               for kind in ("known", "reencoded", "live")}
    for row in rows:
        counts = by_kind[row["kind"]]
        expected = str(uuid.UUID(row["recording_id"])) if row.get("recording_id") else None
        # Recompute rather than trusting a label that may have been made with another threshold.
        answer = candidates([dict(score=item["score"], recordings=[dict(id=item["recording_id"])])
                             for item in row["report"]["recordings"]])
        counts["samples"] += 1
        if answer["review"] == "strong candidate":
            correct = answer["recordings"][0]["recording_id"] == expected
            counts["strong_correct" if correct else "strong_wrong"] += 1
        else:
            counts["review" if answer["recordings"] else "no_match"] += 1
    return by_kind


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("reports", type=Path, help="JSON array. Each row holds kind, expected recording_id or null, and report.")
    scores = measure(json.loads(cli.parse_args().reports.read_text(encoding="utf-8")))
    print(json.dumps(scores, indent=2))
    raise SystemExit(1 if any(not group["samples"] or group["strong_wrong"] for group in scores.values()) else 0)
