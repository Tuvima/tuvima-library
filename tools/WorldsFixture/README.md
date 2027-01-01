# Library and Worlds review host

This standalone .NET 10 tool runs one synthetic household at `http://127.0.0.1:5197/`. It has no Engine connection and no production route. The viewer picker simulates access, including sign-out. Treat every process on the machine as trusted during the test. Use an isolated development machine. Never forward these ports or share a host between testers.

## Run a paired review

1. Generate a fresh 32-byte random secret once per test run and supply it privately to both processes as Base64. Library reads `WORLDS_FIXTURE_KEY`. The Social API reads `Worlds__FixtureKey` and `Worlds__FixturePersona` (the synthetic global persona `11111111-1111-4111-8111-111111111111`). Never print the key or put it in browser code, arguments, URLs or tracked files.
2. Start Social's fictional sample API and authenticated review page at `http://127.0.0.1:5198/worlds.html` following the Social review instructions. The reporting sandbox and Watch Together cannot authorize transfers.
3. In the Library checkout, set `ASPNETCORE_ENVIRONMENT` to `Development` for this process only. Run `dotnet run --project tools/WorldsFixture --no-launch-profile`. Other environments and missing keys fail closed. The host ignores external URL configuration.
4. Select Adult. Try the book, finish the sample reading and choose **Add to Worlds**. Change the date or cancel. Continue, check the global persona, title, year, format and private visibility in Worlds, then save. Repeat with each film cut. If the window closes or a response is lost, check the private diary before beginning again. Keep the original window open during review.
5. Try **Open in Library** from the 2021 film, one exact cut and the 1988 film. Expect two choices, one choice and the unavailable state. Try switching viewers before saving, disconnecting or signing out. No earlier offer should save. Stop both hosts and discard the key after review.

## Contract tests

Run `dotnet test tests/MediaEngine.Application.Tests -m:1 --filter FullyQualifiedName~Worlds`. For the local keyboard and layout checks, with the Adult fixture selected and Playwright Core available to Node, run `node tools/WorldsFixture/check.cjs`. Edge is the default. Set `BROWSER_CHANNEL` for another installed Chromium channel. Optional `CAPTURE_DIR` must point to an ignored review folder.

The loopback client exchanges exact-origin window messages. Library checks both the popup and its origin. After `worlds.ready` identifies the expected persona, `worlds.offer` carries only medium, reference, calendar date and nonce. Social's `worlds.confirm` carries the ticket, nonce and persona. Library answers once with `worlds.approved` containing ticket, nonce and proof. The Base64 proof is HMAC-SHA256 over UTF-8 `worlds.private.v1|personaId|ticket|nonce|medium|reference|date`, with lowercase dashed UUIDs and an ISO calendar date. Both ends expire after two minutes. `worlds.cancel` and `worlds.saved` identify the operation by nonce. On return, `/worlds/open` sends `library.ready` to the fixed Social origin and accepts one `worlds.open` message with medium and public reference. No result leaves Library.

The tool does not implement production authentication, real media playback, device pairing, ongoing permissions, or an offline queue. See the [review scope](../../engineering/specs/archive/worlds-library-fixture.md).
