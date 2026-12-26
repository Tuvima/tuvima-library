# Local World evaluation operator

This console is a non-publishable development tool. Neither Library host references it. Run from the trusted repository root with .NET 10 and Node 22 or later. The operator account must control the checkout, input files, binaries and local application data. The supplied installation and returned review files remain private.

## Rehearse without a model

```powershell
dotnet build tools/WorldEvaluationLauncher -m:1 --disable-build-servers
dotnet run --no-build --project tools/WorldEvaluationLauncher -- simulate
```

The console starts its own temporary scripted server, checks the existing Choice 2 transport and three passes of 96 synthetic requests, then removes the disposable ledger. This checks the answer key and safety mechanics. No score qualifies a model.

## Verify the independent review

Follow [the review procedure](../world-review/README.md) first. Two independent reviewers (two people or two fresh Codex contexts for the synthetic benchmark) must complete the 120-case worksheets, resolve disagreements and endorse the same revision. Use their returned files and the resulting frozen record. A different installation, model, option order or instruction requires another review. The console calls the existing review verifier and checks the manifest and contract embedded in the compiled assembly.

```powershell
dotnet run --no-build --project tools/WorldEvaluationLauncher -- verify .tmp/scorecard.json .tmp/installation.json .tmp/world-review-A.json .tmp/world-review-B.json .tmp/frozen.json
```

This mode has no model access. Keep the printed SHA-256 digests of the exact frozen and installation files for the separately approved window. Formatting changes to those files invalidate that approval. A successful check establishes internal consistency. It cannot authenticate the reviewers or confirm an independent review actually happened.

## Separate scored window

**No scored run is authorized by this document.** After [the C2-B gates](../../engineering/specs/world-c2-evaluation.md), use an attended Windows terminal on the reviewed machine. Review the exact .NET transport separately from the original Python backend. The console uses the approved bundled llama-server directly and verifies the Python backend fingerprint for provenance. It does not sign in to Studio or exercise account routing.

The live invocation is deliberately distinct. The nine positional arguments after `run` are the same five input paths as `verify`, a separate approval JSON path, the local GGUF path, the bundled server executable path and the installed backend module path. No endpoint, API key or prompt arguments are accepted. Never use files from an untrusted source. The operator file and typed confirmation are local procedural controls. They are not digital signatures.

| Approval property | Required value |
|---|---|
| Run | Unique non-empty GUID for this authorization |
| Operator | Current Windows domain and username joined by a backslash |
| FreezeSha256 and InstallationSha256 | Exact uppercase digests printed by verify |
| TransportId | `dotnet-choice-2-sse-v1` |
| Limit | Approved count from 1 through 288. A partial run remains incomplete |
| Until | ISO-8601 timestamp with offset, at most four hours ahead |
| InstallationChecked, TransportReviewed, ScoredCalls | Separate affirmative boolean approvals |

Review the operator identity, installation, model, deadline and cap. Confirm interactively only after verifying them. The launcher holds read handles on the three hashed artifacts, reserves a single run ID, requires the reviewed port to be free and starts a dedicated below-normal offline server with an ephemeral bearer, one slot, no UI, no cache and no tool configuration. It checks authentication, resident alias, exact model path, context and slot state before sending. Health polling uses metadata requests only. All inputs to generation come from the embedded synthetic case split.

Use Ctrl+C to cancel. Removing or replacing the approval or changing the reviewed files blocks the next boundary and discards a pending result. Preserve the run marker and redacted journal in the operator's local application data under `Tuvima/WorldEvaluation`. An interrupted request is spent even if its result is missing. Never edit, remove, relocate or replay the ledger to resume. After a machine crash, verify service ownership and reconcile the journal before a separate decision.

A zero exit code from a scored run means the automated pass thresholds were met. Exit 2 means stopped or invalid, and 3 means incomplete or failed quality thresholds. No command issues a production qualification. Check actual GPU counters, paired browsing and playback workloads, runtime stability and timed reviewer effort separately. The [delivery plan](../../engineering/specs/world-delivery.md) lists the remaining gates.
