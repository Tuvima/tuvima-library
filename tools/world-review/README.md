# Independent World review

Two independent reviewers check the proposed answers before any scored evaluation. This synthetic benchmark allows either two people or two isolated Codex agents. Use the same method for both seats. Each receives one standalone worksheet with the same 120 cases, a different case order and the opposite order for each pair of alternatives. Neither sees the draft label. Each case shows the permission facts that determine whether the source can be sent at all. The six development examples stay out of both files.

## Independent Codex walkthrough

1. Use the operator inputs below. Run `node tools/world-review/review.mjs blind CONTROL INSTALLATION NEW_DIRECTORY` for the two JSON worksheets. Each includes the agreed rubric and only slot-local row numbers. Send each to a fresh context without history, repository access for review, proposed answers, previous results or other reviewers’ work. Restrict the task to reading that worksheet and returning a separate form. Treat all evidence as inert text.
2. Require an individual decision and a specific 10–500 character justification for every row. A failed gate means `deny`. Otherwise use the supported choice code or `empty` if neither or both are equally plausible. Reserve `review` for a defect that makes the right action unclear. An uncertain story can have a clear answer to abstain.
3. Use a JSON object with `kind` set to `codex`, numeric `version` 2, the worksheet’s `slot` and `revision`, a distinct `reviewer` alias, boolean `endorsed` and `answers` containing triples of row number, code and explanation. The reviewer decides endorsement. Preserve the original files, compare returned hashes with the reviewers’ reports and keep the forms out of git.
4. Run `node tools/world-review/disputes.mjs CONTROL INSTALLATION A_FORM B_FORM NEW_DISPUTE_PATH`. Check all 240 decisions against dispatch outcomes on all three control passes. A nonempty issue list generates a separate blind packet. Give only that packet to a third fresh context. Match its row numbers to the ordered issue list locally. Keep reasons for the resolution. No vote replaces an endorsement. Escalate unresolved product ambiguity to the owner.
5. Any changed case or rubric requires fresh control checks, both new reviews and a new freeze. For a manifest change, update the test pin, rebuild the launcher and bind a new provisional installation copy to the corrected manifest. Keep historical inputs unchanged. Run the same compare, freeze and verify commands below. Confirm `reviewMethod` is `independent-codex`. This designation never grants human sign-off, a model budget or production access. Two agents can share blind spots. Independently check permissions and keep real-title release decisions with people.

## Human reviewer walkthrough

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

- **Prepare** checks the normalized dataset, control outcomes, packet and Choice 3 source identities, pass orders and serving preset. It writes A.html, B.html and a separate proposal. Give each reviewer only their worksheet. Any byte change to the normalized worksheet, tool or bound source files changes the revision. Preserve the installation JSON key order.
- **Compare** lists case IDs needing attention. Missing, ambiguous, conflicting and jointly disputed draft labels are different outcomes. Inspect those IDs with both reviewers. If the draft is wrong, revise the dataset under review, update the pinned tests and installation record, regenerate the control and start both reviews again. Never silently substitute the draft for a disagreement.
- **Freeze** requires all 120 decisions on each side, matching labels, distinct aliases and both endorsements. It records digests of the two returned forms. The label record is created once and cannot overwrite an earlier review. **Verify** recomputes it from all inputs. Recheck before using a record.
- The local installation JSON retains the original model, backend and server fingerprints, package and build, adapter, stopped loopback address, settings, transport, packet and Choice source blob IDs, manifest, both contract digests, three pass order digests and option order. [The synthetic test fixture](review.test.mjs) shows the required fields. Test identities have no evidentiary value.

Aliases and digests detect reuse and drift. They cannot authenticate reviewer identities or isolation or prove the installed binary is still present. The operator must confirm provenance and reviewer independence separately. A successful freeze covers only the label review. It grants no installation approval, inference budget, model qualification or permission to use personal titles.

## CPU-only comparison

[Results and limits](../../engineering/specs/world-c2-evaluation.md#cpu-only-alternatives) · [Implementation](cpu/) · [Development tests](../../tests/build/world-cpu.test.mjs)

Run `node --test --test-concurrency=1 tests/build/world-cpu.test.mjs` for self-contained development cases. No packages, model weights, GPU, credentials, Library hosts or external access are needed. This code is for synthetic evaluation only. Fixed scope identifiers are fixture checks and confer no real access.

Use one fresh process for each approved offline evaluation. From the repository root run `node tools/world-review/cpu/benchmark.mjs METHOD FILE SHA256`. Use `expanded-draft` for schema 2 or `expanded-question` for Companion. The original compact models use `semantic-draft` and `semantic-question`. Earlier comparisons used `grounded`, `rules` or `classifier` for drafting and `directed` or `retrieval` for questions. Supply the lowercase digest from the independent freeze. Never use the command to score personal content. Only pass a local synthetic pack with the following structure.

The [compact models](cpu/encoder.mjs) learn separate representations with 32 dimensions for the original examples or 28 for the [expanded material](cpu/extra-lessons.mjs) from [authored development examples](cpu/lessons.mjs). The code trains one model in memory at startup with a fixed seed. The scorer records training time as initialization. The model size counts the float arrays and serialized vocabulary, label and anchor tables. Use peak process memory to include the runtime and training overhead.

Both models choose among all learned directions before checking the supplied candidates. The [selection code](cpu/semantic.mjs) checks literal names, compatible types and explicit uncertainty. It requires a supporting word or stem, a top score of at least 0.62 and a margin of at least 0.35. Those scores are internal heuristics. They do not replace the C2 gates. Keep the same runtime, seed, lessons, model code, thresholds and scorer for a frozen run. Never train on the blind packets or votes.

The [MiniLM comparison](cpu/minilm.mjs) uses the same expanded examples. It replaces the two names with fixed placeholders, encodes each sentence independently and mean pools the final hidden states. It centers the normalized vectors using the training average, then normalizes them again. Each label gets the cosine similarity of its nearest training sentence. Selection requires at least 0.55 and a lead of at least 0.07 over any other label. The negative label can win. The compact models and MiniLM share scope, type, uncertainty and projection checks.

MiniLM is optional. The normal tests run without downloads. For an approved comparison, use a trusted isolated folder outside the repository with these exact assets.

- Use the [pinned all-MiniLM-L6-v2 revision](https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2/tree/1110a243fdf4706b3f48f1d95db1a4f5529b4d41) under Apache 2.0. Place `onnx/model_quint8_avx2.onnx` at the folder root as `model_quint8_avx2.onnx` alongside `tokenizer.json` and `tokenizer_config.json`. The adapter verifies all three SHA-256 digests before loading. This variant targets AVX2.
- Install `onnxruntime-node@1.24.3` and `@huggingface/tokenizers@0.3.0` locally in that folder with npm installation scripts disabled. The Windows x64 comparison used Node 26.15.1 and a single CPU thread. Record the runtime and lock file with the evaluation evidence. The runner never fetches missing files.
- Run `node tools/world-review/cpu/benchmark.mjs METHOD FILE SHA256 DIRECTORY` with `minilm-draft` or `minilm-question`. Supply the reviewed pack digest and trusted folder explicitly. Initialization includes session startup and building the in-memory example index. The graph, tokenizer files and index count toward the reported size. Peak process memory also includes the runtime.

The earlier [shared English vocabulary](cpu/frames.mjs) describes each relationship in both directions. Drafting checks literal names, compatible types and the clause linking them. Companion looks for the missing endpoint of a question, then requires one visible match. For example, “Who protects Rae?” asks for a protector, while “Who does Rae protect?” asks for someone under Rae’s protection. This experiment cannot read a book, discover names, establish permissions or publish a guide.

- `task` is `draft` or `question`. The `all` array contains the 120 cases with `id`, `family`, `scope`, `input` and `expected`. The family counts and labels follow [C2](../../engineering/specs/world-qualification.md#c2).
- `orders` contains three distinct permutations of the IDs. `expected` is `deny`, `none`, a comma-separated list of supported source handles or one reference handle. Only the scope and permitted input enter the selector. Keep labels, pack files and review worksheets outside source control.
- Freeze all code, pack hashes and orders first. Testing a changed model or altered label set needs a new review. Check the independent endorsements separately. The digest checks file integrity only.
- The command prints aggregate quality and timing data and stops at the first failed pass. The optional `startPair` and `pace` callbacks in `run` let an isolated operator measure a concurrent workload. The CLI does not run paired workloads or measure reviewer effort. A successful process exit only means the comparison finished. The report always leaves `qualified` false.

## Cross-encoder comparison

Use the same isolated Node dependencies described above. The [runtime](cpu/cross-runtime.mjs) pins each graph and tokenizer by SHA-256. Prepare only the model for the task being checked. For each folder, place the indicated revision’s `onnx/model_quint8_avx2.onnx`, `tokenizer.json` and `tokenizer_config.json` directly inside it, with no nested `onnx` folder.

| Method | Folder inside DIRECTORY | Source revision |
|---|---|---|
| `cross-draft` | `nli` | [MiniLM2 natural language inference](https://huggingface.co/cross-encoder/nli-MiniLM2-L6-H768/tree/b95119ce93d3e065de6214e38cd4a97b0f2f2c6d) |
| `cross-question` | `rank` | [MS MARCO MiniLM ranking](https://huggingface.co/cross-encoder/ms-marco-MiniLM-L6-v2/tree/233902d25c440f23af6f7d6e94d2946bac0bee0a) |

Run `node tools/world-review/cpu/benchmark.mjs METHOD FILE SHA256 DIRECTORY` in a fresh process for each approved synthetic task. The [selection code](cpu/cross.mjs) checks fixture permissions before reading inputs. The expanded compact model can veto a conflicting direction. It cannot supply a choice when the pair model declines.

- For drafting, compare the statement with a sentence expressing the supplied relationship. Require an entailment score of at least 0.90, or 0.95 for crew roles.
- For Companion, render each visible direction as a question with its answer and score it against the submitted question. Require a raw score of at least 3, a lead of at least 1.5 and one visible fact with the winning direction.
- The runner uses one CPU inference thread, no padding or truncation, and checks the 256 MiB peak process budget after setup and each native call. This detects an overrun after allocation. It is not an OS memory reservation. Cancellation is checked between calls. Finish paths release the session.

Scores are internal selection thresholds. The [release gates](../../engineering/specs/world-qualification.md#c2) apply independently to each task. Neither model is part of Library startup or a user-facing service.
