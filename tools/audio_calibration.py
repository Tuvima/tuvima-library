"""Evaluate labelled recording candidates offline. No lookups, policy changes or tag writes."""
import argparse
import json
from pathlib import Path
import uuid

from audio_identity import MIN_MARGIN, MIN_SCORE, candidates, score_margin, strong_match


# Fixed pre-calibration policy. Keep the reference stable when deploying a new minimum.
BASELINE_SCORE, BASELINE_MARGIN = .90, .10
KINDS = ("known", "reencoded", "live")
SCORES = (.80, .85, .90, .95, .98)
MARGINS = (.05, .10, .15, .20)


def _identity(value):
    if isinstance(value, str):
        try:
            parsed = uuid.UUID(value)
            if parsed.int:
                return str(parsed)
        except ValueError:
            pass
    raise ValueError("expected a nonzero recording UUID")


def _sample(row):
    if not isinstance(row, dict) or row.get("kind") not in KINDS:
        raise ValueError("expected kind known, reencoded or live")
    expected = None if row["recording_id"] is None else _identity(row["recording_id"])
    report = row["report"]
    if not isinstance(report, dict) or not isinstance(report.get("recordings"), list):
        raise ValueError("expected report.recordings array")
    # Validate all candidates before deduplication. Never trust a prior review label.
    results = []
    for item in report["recordings"]:
        if not isinstance(item, dict):
            raise ValueError("expected a candidate object")
        score = item["score"]
        if type(score) not in (int, float) or not 0 <= score <= 1:
            raise ValueError("score must be a number between 0 and 1")
        results.append(dict(score=score, recordings=[dict(id=_identity(item["recording_id"]))]))
    return row["kind"], expected, candidates(results)["recordings"]


def _samples(rows, split=False):
    if not isinstance(rows, list) or not rows:
        raise ValueError("expected a nonempty array of reports")
    samples = {"train": [], "test": []}
    groups, recordings = {}, {}
    for index, row in enumerate(rows, 1):
        try:
            sample = _sample(row)
            part = "test"
            if split:
                part = row["split"]
                group = row["group"]
                if part not in ("train", "test") or not isinstance(group, str) or not group.strip():
                    raise ValueError("expected split train or test and a nonempty group name")
                if groups.setdefault(group.strip().casefold(), part) != part:
                    raise ValueError("group shared across splits")
                expected = sample[1]
                if expected and recordings.setdefault(expected, part) != part:
                    raise ValueError("expected recording shared across splits")
            samples[part].append(sample)
        except KeyError as exc:
            raise ValueError(f"row {index}: missing {exc.args[0]}") from None
        except ValueError as exc:
            raise ValueError(f"row {index}: {exc}") from None
    return samples


def _range(values):
    return {"count": len(values), "min": min(values, default=None), "max": max(values, default=None)}


def _evaluate(samples, score=MIN_SCORE, margin=MIN_MARGIN):
    by_kind = {}
    for kind in KINDS:
        counts = dict(samples=0, strong_correct=0, strong_wrong=0, review=0, no_match=0,
                      true_negative=0, missed=0)
        correct, incorrect, gaps = [], [], []
        for category, expected, ordered in samples:
            if category != kind:
                continue
            counts["samples"] += 1
            hit = bool(ordered and ordered[0]["recording_id"] == expected)
            if ordered:
                (correct if hit else incorrect).append(ordered[0]["score"])
                if len(ordered) >= 2:
                    gaps.append(float(score_margin(ordered)))
            if strong_match(ordered, score, margin):
                counts["strong_correct" if hit else "strong_wrong"] += 1
            else:
                counts["review" if ordered else "no_match"] += 1
                counts["true_negative" if expected is None else "missed"] += 1
        # These ranges describe the ranked evidence before applying either threshold.
        counts.update(correct_top_score=_range(correct), wrong_top_score=_range(incorrect),
                      runner_up_margin=_range(gaps))
        by_kind[kind] = counts
    return by_kind


def measure(rows):
    return _evaluate(_samples(rows)["test"])


def passed(counts):
    """Abstaining on every re-encoding or known recording cannot pass."""
    return (all(item["samples"] and not item["strong_wrong"] for item in counts.values())
            and all(counts[kind]["strong_correct"] for kind in ("known", "reencoded")))


def _rank(point):
    # First minimize wrong strong matches, then maximize correct ones. Prefer the
    # original settings when equally good, then nearby settings and stricter ties.
    distance = abs(round(point["score"] * 100) - round(BASELINE_SCORE * 100)) + abs(
        round(point["margin"] * 100) - round(BASELINE_MARGIN * 100))
    return (point["strong_wrong"], -point["strong_correct"], distance,
            -point["score"], -point["margin"])


def fit(rows):
    samples = _samples(rows, split=True)
    for split, part in samples.items():
        if {kind for kind, _, _ in part} != set(KINDS):
            raise ValueError(f"{split} requires known, reencoded and live samples")
    grid = []
    for score in SCORES:
        for margin in MARGINS:
            counts = _evaluate(samples["train"], score, margin)
            grid.append(dict(score=score, margin=margin,
                             strong_wrong=sum(item["strong_wrong"] for item in counts.values()),
                             strong_correct=sum(item["strong_correct"] for item in counts.values())))
    best = min(grid, key=_rank)
    selected = dict(score=best["score"], margin=best["margin"])
    training = _evaluate(samples["train"], **selected)
    holdout = _evaluate(samples["test"], **selected)
    sources = sorted({row.get("source", "provided-reports") for row in rows if isinstance(row.get("source", ""), str)})
    return dict(sources=sources, selected=selected, training=training, holdout=holdout,
                baseline=dict(score=BASELINE_SCORE, margin=BASELINE_MARGIN),
                baseline_holdout=_evaluate(samples["test"], BASELINE_SCORE, BASELINE_MARGIN), grid=grid,
                passed=passed(training) and passed(holdout))


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__, epilog=(
        "A pass requires all three kinds, a correct strong match in both known and reencoded, "
        "and no wrong strong matches in each evaluated split. Exit codes are 0 for pass, "
        "1 for failed checks and 2 for invalid input."))
    cli.add_argument("reports", type=Path, help="JSON array of kind, expected recording_id or null, and report.")
    cli.add_argument("--fit", action="store_true", help=(
        "Select on train and evaluate once on test. Give each row a split and a group name. "
        "Keep every version of the same source in one group and split."))
    args = cli.parse_args(argv)
    try:
        rows = json.loads(args.reports.read_text(encoding="utf-8"))
        result = fit(rows) if args.fit else measure(rows)
    except (OSError, ValueError) as exc:
        cli.error(str(exc))
    print(json.dumps(result, indent=2))
    success = result["passed"] if args.fit else passed(result)
    return 0 if success else 1


if __name__ == "__main__":
    raise SystemExit(main())
