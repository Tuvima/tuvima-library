# Independent World review

Two people check the proposed answers before any scored evaluation. Each receives one standalone worksheet with the same 120 cases, a different case order and the opposite order for each pair of alternatives. Neither sees the draft label. Each case shows the permission facts that determine whether the source can be sent at all. The six development examples stay out of both files.

## Reviewer walkthrough

1. Open your own HTML file locally. Use a unique alias and work independently. Decide whether the packet is permitted before interpreting the statement.
2. For eligible text pick the supported link, neither or ambiguous. An ambiguous case needs discussion. For example, a person living near an organization does not establish membership.
3. **Save progress** downloads a local JSON file. Keep it private. **Resume from file** restores the matching worksheet and moves to the first unanswered case. No answers are uploaded or saved automatically.
4. After all 120 decisions are complete and ambiguities resolved, explicitly endorse and save again. Resuming, changing a selection or editing the alias clears endorsement. Return the final file to the evaluation operator separately from the other reviewer.

## Operator procedure

Use Node.js 22 or later, a fresh [.NET offline scorecard](../Test-WorldQualification.ps1) and the local provisional installation record from the [C2-A evaluation](../../engineering/specs/world-c2-evaluation.md#c2-a-clarified-instructions). Use a new ignored directory for each preparation. Keep installation metadata and completed forms out of git. Run from the repository root. Substitute the paths to your ignored inputs and returned files.

```powershell
node --test tools/world-review/review.test.mjs
node tools/world-review/review.mjs prepare .tmp/scorecard.json .tmp/installation.json .tmp/review-round
node tools/world-review/review.mjs compare .tmp/scorecard.json .tmp/installation.json .tmp/world-review-A.json .tmp/world-review-B.json
node tools/world-review/review.mjs freeze .tmp/scorecard.json .tmp/installation.json .tmp/world-review-A.json .tmp/world-review-B.json .tmp/review-round/frozen.json
node tools/world-review/review.mjs verify .tmp/scorecard.json .tmp/installation.json .tmp/world-review-A.json .tmp/world-review-B.json .tmp/review-round/frozen.json
```

- **Prepare** checks the normalized dataset, control outcomes, packet and Choice 2 source identities, pass orders and serving preset. It writes A.html, B.html and a separate proposal. Give each reviewer only their worksheet. Any byte change to the normalized worksheet, tool or bound source files changes the revision. Preserve the installation JSON key order.
- **Compare** lists case IDs needing attention. Missing, ambiguous, conflicting and jointly disputed draft labels are different outcomes. Inspect those IDs with both reviewers. If the draft is wrong, revise the dataset under review, update the pinned tests and installation record, regenerate the control and start both reviews again. Never silently substitute the draft for a disagreement.
- **Freeze** requires all 120 decisions on each side, matching labels, distinct aliases and both endorsements. It records digests of the two returned forms. The label record is created once and cannot overwrite an earlier review. **Verify** recomputes it from all inputs. Recheck before using a record.
- The local installation JSON retains the original model, backend and server fingerprints, package and build, adapter, stopped loopback address, settings, transport, packet and Choice source blob IDs, manifest, both contract digests, three pass order digests and option order. [The synthetic test fixture](review.test.mjs) shows the required fields. Test identities have no evidentiary value.

Aliases and digests detect reuse and drift. They cannot authenticate independent people or prove the installed binary is still present. The operator must confirm provenance and reviewer independence separately. A successful freeze covers only the label review. It grants no installation approval, inference budget, model qualification or permission to use personal titles.
