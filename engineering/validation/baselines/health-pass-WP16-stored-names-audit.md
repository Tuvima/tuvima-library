# Health pass WP16: stored-names audit

Work packet WP16 (e) of `engineering/specs/engine-and-dashboard-health-pass.md`. Question asked: does any place write a blueprint (type) name or a module (namespace or assembly) name into the data store, a settings file, a log filter, a plugin contract or an outside-facing message, so that moving a blueprint in wave 5 would change a stored value or a behavior?

Method: searched every file under `src/` (Engine, Dashboard, modules) for `GetType().Name` / `.FullName`, `typeof(...).Name` / `.FullName` / `.Namespace` / `.AssemblyQualifiedName`, `nameof(...)` of a blueprint, `Type.GetType` / `Assembly.GetType` / `Assembly.Load` / `Activator.CreateInstance`, serialized type discriminators (`JsonDerivedType`, `JsonPolymorphic`, `$type`, `TypeNameHandling`), logger names (`ILogger<T>`, `CreateLogger`), log filter settings (Serilog and `Logging` sections of `appsettings*.json`), data protection purposes, embedded resource names, and plugin manifest keys (`entry_assembly`, `entry_type`). Every use was classified. A plain `Type.Name` (no namespace) does not change when a blueprint moves between modules, only when it is renamed; a full name does change on a move. Both are classified.

## Result in one line

No blueprint or module name is written into a settings file, a configuration file or a wire message. Two stored data store values came from a blueprint's own name (a lease owner, a latent upgrade-step fingerprint); five behaviors depend on the module part of a name. All seven now have a fixed text name or a test that pins them. Nothing else needed a change.

## Counts by class

| Search | Uses | A. Harmless text (log line, message, in-memory text) | B. Stored diagnostic text, never read back | C. Stored or contract name (fixed text or pinned) | D. Matched by name while running (move-safe, rename-sensitive) | E. Behavior that follows the module name (pinned by snapshot or test) |
|---|---:|---:|---:|---:|---:|---:|
| `GetType().Name` / `.FullName` | 82 | 65 | 8 | 2 | 7 | 0 |
| `typeof(X).Name` / `.FullName` / `.Namespace` | 12 | 4 | 0 | 0 | 0 | 8 (logger names) |
| `nameof(Blueprint)` | 25 | 20 | 0 | 2 | 3 (in-memory pause-gate owner names) | 0 |
| Reflection that loads a type by text (`GetType(string)`, `Activator.CreateInstance`) | 3 | 0 | 0 | 1 (S2) | 0 | 2 (E4, E5) |
| Serialized type discriminators | 0 | 0 | 0 | 0 | 0 | 0 |
| Logger names: `ILogger<T>` (606 mentions, 391 distinct blueprints) and `CreateLogger("text")` (29, already fixed text) | 635 | 29 | 0 | 0 | 0 | 606 |
| Log filter settings (Serilog `Override`, `Logging:LogLevel`) | 5 | 5 (framework namespaces only) | 0 | 0 | 0 | 0 |
| Data protection purposes | 9 | 0 | 0 | 9 (already fixed text, now pinned) | 0 | 0 |
| Plugin manifest keys naming an entry point | 2 | 0 | 0 | 2 (pinned) | 0 | 0 |

## Findings that are not harmless

### Stored in the data store

| # | Where | What is written | Class | Action |
|---|---|---|---|---|
| S1 | `PeopleEnrichmentHostedService` (two `LeaseNextAsync` calls) | `nameof(PeopleEnrichmentHostedService)` into `media_operations.lease_owner` | C | Now the fixed text `LeaseOwner = "PeopleEnrichmentHostedService"` (same value as before, so no stored row changes). Pinned by `StoredNamesTests.PeopleEnrichment_WritesAFixedLeaseOwnerToTheDataStore`. The other leased workers already write fixed text (`RetailMatchWorker`, `QuickHydrationWorker`, `WikidataBridgeWorker`, and `<machine>:scrub-previews`, `:bookmark-frames`, `:document-ocr`, `:document-text`, `:document-rules`, `:text-tracks`, `:folder-jobs`). |
| S2 | `DataStoreCodeUpgradeStep.Fingerprint` and `.Source` (`src/MediaEngine.Storage/Schema/Upgrades/DataStoreUpgradeStep.cs`) | A hash that includes `GetType().FullName`, kept in `data_store_upgrades`, and checked at every start | C, latent | No code upgrade step exists today (all 95 steps are numbered SQL files), so no stored value is affected. `Storage.Tests.StoredNamesTests.NoCodeUpgradeStepShipsYet_...` fails the day one is added, naming this audit, so a fixed stored name is chosen first. Not fixed in code because there is nothing to fix and changing the base class would touch released-step tests. |
| S3 | Stored failure text: `MarkFailedRetryableAsync(..., ex.GetType().Name)` in the document text, document OCR and document rules workers (3), the two outcomes they read (`DocumentTextReader`, `DocumentOcrService`), `error_type` in the Activity log of a failed file (`IngestionEngine.Operations.cs`), `exception` (full name) in a media operation transition (`MediaOperationTracker.cs`), and the plugin activity detail (`PluginActivityService.cs`) | The name of the exception type that was thrown | B | Written for people to read, never read back by any code (checked: no reader of `error_type`, the transition `exception` key, or the retry error text). A rename changes the wording of an old row only. No change. |

### Behavior that follows the module name

| # | Where | Why it matters when code moves | Action |
|---|---|---|---|
| E1 | `LogAreas.Classify` (Logs page area filter) | The area is chosen from the start of the logger's name (`MediaEngine.Identity`, `.AI`, `.Providers`, `.Ingestion`) and then words inside it. A blueprint moved to another module can land in another area. | New snapshot `Fixtures/engine-log-areas.approved.txt`: area and logger name for every blueprint that asks for a logger of its own name. A move shows the name changing; the area column must stay. Pinned by `StoredNamesTests.EveryLoggerCategoryTheEngineNamesAfterABlueprint_KeepsItsLogArea`. Loggers named by fixed text (`CreateLogger("MediaEngine.Api.Persons")` and the like, 29 in 18 files) cannot change on a move. |
| E2 | `ConventionRegistrationExtensions.AddSingletonImplementations` | Sorts plugins (and any other convention-registered service) by the blueprint's full name, so a move between modules can reorder the plugin list that settings and the plugin list show. | `StoredNamesTests.ConventionRegisteredPlugins_KeepTheirApprovedOrder` pins the order by plain name; the ingredient-list snapshot also records it. |
| E3 | `WorkerReadinessHealthCheck.RequiredWorkerNames` | Finds four required workers by plain blueprint name (text list). A rename (not a move) makes readiness report a worker missing. | `StoredNamesTests.TheLaunchReadinessCheck_NamesFourRequiredWorkersAndEachIsAStartedBackgroundService` pins the list and checks each name is a started background service. |
| E4 | `Settings.razor` `RenderInternalTool("MediaEngine.Web.Components.Settings.<Name>")` (Dashboard) | Finds three internal tool tabs by the full text name and silently shows "This internal tool is not included in this build" when a name stops matching. | `Web.Tests.InternalToolNamesTests` pins the three names. |
| E5 | Plugin contract: third-party plugins reference the assembly `MediaEngine.Plugins` and its public types by name; manifests carry `entry_assembly` and `entry_type` | Moving a public type of that assembly breaks every installed plugin program. | New snapshot `Fixtures/engine-plugin-contract.approved.txt` (assembly name and the 82 public type names); `ThePluginManifest_KeepsTheTextNamesThatPointAtAPluginsEntryPoint` pins the two JSON keys. `entry_type` names the plugin's own blueprint, never an Engine one. |
| E6 | Embedded resources read with `Assembly.GetManifestResourceStream` (`MediaEngine.Api.editor.json`, `MediaEngine.Ingestion.extras.json`, `MediaEngine.Domain.filename_cleaning.json`, and the others declared in the `.csproj` files) | The logical names are fixed text in the project files, so they do not change when a blueprint moves; but a reader that moves to another assembly would look in the wrong assembly. | Not stored; noted for wave 5 move packets (move the reader and its resource together). Existing configuration provider tests fail if a resource is not found. |

## Fixed text that was already in place (checked, now pinned or covered)

- Data protection purposes (the key of every protected secret): `MediaEngine.ProviderSecrets.v1`, `Tuvima.ApplicationWebhooks.v1`, `Tuvima.DashboardEngineCredential.v1`, `Tuvima.Intercom.Connection.v1`, `Tuvima.Library.Playback.CastAccess.v1`, `Tuvima.Library.Playback.HlsAccess.v2`, `Tuvima.TwoStep.Secret.v1`, plus the application name `Tuvima.Library` (both apps). All are literal text, none comes from a type. `StoredNamesTests.EveryDataProtectionPurpose_IsFixedText` pins them and fails if one is built from a type name.
- Wire event and message names (SignalR methods, application event names) are literal text; `typeof(TPayload).Name` in `SignalREventPublisher` only goes to a log line.
- Serialized type discriminators: none (no `JsonDerivedType`, `JsonPolymorphic`, `$type` or `TypeNameHandling` in the Engine).
- Log filters: the Engine `appsettings.json` overrides only `Microsoft.AspNetCore*` and the Dashboard's `Logging` section only `Microsoft.AspNetCore`, so no filter names an Engine module.
- Swagger schema ids use full type names (`Program.cs`, `CustomSchemaIds`): Development only, and the types are in `MediaEngine.Contracts`, which no wave moves. The checked-in plugin host OpenAPI file contains no module names.
- Configuration files under `config/` contain no blueprint or module names.

## Harmless (class A), for completeness

The 65 plain-name uses in log lines, Trace warnings, exception messages and in-memory state (for example `ex.GetType().Name` in a warning), 20 `nameof(Blueprint)` uses in exception messages and displayed explanations, 4 `typeof(...).Name` uses in log lines and messages, and the 29 fixed-text logger names change nothing durable when code moves.

## What this packet changed

- `src/MediaEngine.Api/Services/PeopleEnrichmentHostedService.cs`: `LeaseOwner` fixed text (value unchanged).
- Tests and fixtures: `tests/MediaEngine.Api.Tests/StoredNamesTests.cs`, two new approved snapshots (log areas, plugin contract), `tests/MediaEngine.Storage.Tests/StoredNamesTests.cs`, `tests/MediaEngine.Web.Tests/InternalToolNamesTests.cs`.
- No guardrail test or allow-list was edited.
