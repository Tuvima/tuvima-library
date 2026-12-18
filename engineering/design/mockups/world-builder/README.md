# World Builder · Canterbury editor review

Two **offline mockups** use the Dashboard's compiled `EditorWindowChrome`, tabs, buttons, UI tokens and Inter face. The editor header, six proposed tools and browser-side draft state are specific to this review. No navbar or brand face is used. No Engine, subscription, model, database or provider is contacted.

## Build from the repository root

Use the repository SDK and a current Debug build of MediaEngine.Web.

```sh
dotnet build src/MediaEngine.Web -c Debug
dotnet run --project engineering/design/mockups/world-builder/Frame.csproj --artifacts-path .tmp/world-render/out
node engineering/design/mockups/world-builder/build.cjs
```

The builder defaults to one example title and initials. A private review can pass a local JSON file as the last argument with a `people` array of display names and a `books` array with `name` and `formats` entries. Include Leviathan Wakes and supply only trusted local thumbnail data URLs as optional `art` with each Book or Audiobook `kind`. Keep all generated pages, personal snapshots and artwork outside source control. Outputs embed the supplied data.

## Review

- Open `.tmp/world-render/Editor.html`. Create the ship, review the five example assignments and select the ones to add. Shed Garvey is created inline. Follow a character back to the ship, change a role and compare the reader preview. Try **Save for me**, **Save for my Library** and **Discard**.
- In **Stories** add the example explanation and enter a simulated audio position. Compare the companion before and at the bookmark. No actual edition placement is inferred.
- Open `.tmp/world-render/Shared.html` for the proposed subscriber starting point. Inspect the prepared crew, event and contribution preview. It never submits data.
- Check both at desktop and phone widths. Reload to clear the session. Access, payment, synchronization, public evidence verification and persistent saves are outside this prototype.
