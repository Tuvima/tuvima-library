# Spec · Try one private Worlds entry from Library

> **Status:** Built · **Version:** 1 · **Last updated:** 2027-01-01 · **Related docs:** [Product overview](../../product/overview.md) · [Worlds delivery plan](https://github.com/Tuvima/tuvima-arch/blob/main/docs/product/delivery/worlds-media-implementation-plan.md)

## Product walkthrough

1. A reader chooses the hardback of *The Quiet Compass of Vey*. A viewer can choose either cut of the 2021 adaptation. **Add to Worlds** appears on the selected copy and at the end of the sample session. Finishing alone sends nothing. A child sees a different local edition. Children, shared profiles and guests cannot send.
2. The reader reviews the format and date. Continuing opens Tuvima Social for a second, independent decision about saving privately to the matching global persona. Cancel, disconnect, switch viewer or wait two minutes and the old offer can no longer be approved. A later deliberate reread starts a fresh request.
3. **Open in Library** lets the viewer choose between two available cuts. An exact edition lists only that version. A missing or inaccessible copy gives the same local fallback. Social learns neither the choices nor the outcome.

This test host uses fictional records. The reader and player show sample end states. It changes no actual playback, history, accounts, Dashboard surfaces or local World Builder guides. No imports, automatic logging, public activity or permanent connections are included.

## Work packets

1. Reuse the local selection policy with synthetic authorities in `tools/WorldsFixture/Fixture.cs`. Load the Dashboard tokens from this checkout. Run a single synthetic household per host. Switching affects all its windows and rotates the session. Each local choice is resolved again on selection.
2. Keep the host outside production and disable publishing. Send one approved public reference, medium, date and random operation identifier to the exact Social window. Match the expected global test persona before lookup and approval. On Social confirmation, recheck the viewer and copy under the session lock. Bind the proof to the persona, ticket, operation, medium, reference and date. Consume consent before returning a proof. Social verifies it against its own authenticated, expiring ticket. Disconnect cancels a pending request. A completed save is managed separately in Social. No media goes to ID.
3. Accept only the fixed Social window and origin on return. Send a readiness signal before local lookup. Resolve work and edition references against authorized copies. Give no availability callback. See [setup and checks](../../../tools/WorldsFixture/README.md).

## Local checks

Use the isolated host and fictional profiles only. Verify keyboard navigation, mobile layout, matching, cancellation, switching and replay. Stop both hosts and discard their one-run credentials. A production connection needs an authenticated household session, proof of individual adult eligibility, reviewed pairing and real reader and player testing. This fixture cannot establish those release conditions.
