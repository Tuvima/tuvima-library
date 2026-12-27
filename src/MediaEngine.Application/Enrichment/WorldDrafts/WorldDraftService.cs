using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed class WorldDraftService(IDatabaseConnection database, IWorldDraftAccess runtime, TimeProvider clock)
{
    // A preview is consent for this Engine lifetime only. Reviews and receipts survive a restart.
    private static readonly Guid EngineRun = Guid.NewGuid();
    private sealed record Preference(bool Enabled, string? Connection);
    private sealed record State(string Stage, string Binding, string Base, string Route, bool Entries,
        long Until, Guid Attempt, int[] Indices, int[] Dismissed, int Excluded = 0, Guid? Receipt = null, string? Previous = null,
        Guid PreviewRun = default, string? Failure = null);
    private sealed record Reservation(long Amount, Guid Asset, string Provider, long Deadline, bool Dispatched = false);
    private sealed record Budget(long Used, Dictionary<Guid, Reservation> Held);
    private static string Key() => Guid.NewGuid().ToString("N");
    private static WorldSlot Slot(string key, object state, long? until = null) => new(key, Key(), JsonSerializer.Serialize(state), until);
    private static T? Read<T>(WorldSlot? slot) => slot == null ? default : JsonSerializer.Deserialize<T>(slot.State);
    private static readonly WorldDraftView Conflict = new("Stale", Error: "Refresh this title and compare changes.");
    internal static WorldDraftRoute Describe(DraftCapability capability, DraftAccess access, Guid owner, DateTimeOffset now)
    {
        var b = capability.Binding;
        var status = b.Context < 8192 ? "Unsupported" :
            b.Owner != owner.ToString() || b.Version != WorldDraftPacket.Version ||
            b.Generation != access.Generation || b.Adapter != b.Connection &&
            !(b.Adapter == "Unsloth" && b.Destination == Destination.LocalServer && Guid.TryParseExact(b.Connection, "D", out _)) ||
            !capability.Current(b, now) ? "Check" : "Ready";
        var destination = b.Adapter switch
        {
            "builtin" or "Unsloth" => "Device",
            "LM Studio" => "Lan",
            _ => "Hosted"
        };
        return new(b.Connection, b.Provider ?? b.Connection, destination, b.Model, status, b.Context);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IDatabaseConnection, WorldDraftFlight> Flights = new();
    private WorldDraftFlight Flight => Flights.GetValue(database, _ => new());

    public async Task<WorldDraftView?> ExecuteAsync(Guid id, WorldDraftCommand command, Func<Task<Guid?>> resolve,
        Func<Guid, Task<bool>> canEdit, CancellationToken ct)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        if (await resolve() is not Guid owner || owner == Guid.Empty || id == Guid.Empty)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        long timestamp = now.ToUnixTimeSeconds();
        bool settings = command.Action is "Settings" or "Configure";
        WorldFile? file = null;
        Guid library = id;
        if (!settings)
        {
            file = store.Candidates(id, owner).SingleOrDefault(x => x.Asset == id);
            if (file == null || !Guid.TryParse(file.Library, out library) || !await canEdit(file.Asset) ||
                await IngestionAvailability.IsUpdatingAsync(database, file.Work, ct))
            {
                return null;
            }
        }
        var access = runtime.Access(owner, library);
        if (access == null || library == Guid.Empty)
        {
            return null;
        }

        WorldDraftRoute Route(DraftCapability capability)
        {
            var route = Describe(capability, access, owner, now);
            return runtime is WorldDraftRuntime live ? route with { Label = live.Label(capability.Binding) } : route;
        }
        var described = access.Capabilities.Select(Route).ToArray();
        var routes = access.Capabilities.Where((_, i) => described[i].Availability == "Ready").ToArray();
        var prefKey = (runtime is WorldDraftRuntime ? "qualified/lookup/" : "lookup/") + library;
        var prefSlot = store.GetSlot(owner, prefKey);
        var pref = Read<Preference>(prefSlot) ?? new(false, null);
        var options = new WorldDraftView("Settings", prefSlot?.Version ?? "", pref.Enabled, pref.Connection, access.Default,
            described.Where(x => x.Availability == "Ready").ToArray())
        {
            LocalAttempts = (runtime as WorldDraftRuntime)?.Attempts(owner, library)
        };
        if (settings)
        {
            if (command.Action == "Settings")
            {
                return store.Unchanged ? options : Conflict;
            }

            if (command.Version != options.Version || command.Enabled && (command.Connection != null || options.LocalAttempts != null) &&
                !routes.Any(x => x.Binding.Connection == (command.Connection ?? access.Default)))
            {
                return Conflict;
            }

            var next = Slot(prefKey, new Preference(command.Enabled, command.Connection));
            if (!await store.CommitAsync(owner, timestamp, [next], ct))
            {
                return Conflict;
            }

            return options with { Version = next.Version, Enabled = command.Enabled, Connection = command.Connection };
        }
        if (!pref.Enabled)
        {
            return new("Off");
        }

        var scope = new StoryAccount(owner, library, file!.Work, file.Work);
        var rows = store.Read(file, owner);
        var view = PrivateWorldService.Prepare(scope, file, rows, null, now, out _);
        var draftKey = (runtime is WorldDraftRuntime ? "qualified/asset/" : "asset/") + id;
        var saved = store.GetSlot(owner, draftKey);
        var state = Read<State>(saved);
        var version = saved?.Version ?? "";
        var baseline = options with { Stage = "Ready", Version = version, NewEntries = runtime is IWorldDraftSimulation };
        var budgetKey = "simulated/" + now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var budget = Read<Budget>(store.GetSlot(owner, budgetKey)) ?? new(0, []);
        foreach (var entry in budget.Held.Where(x => !x.Value.Dispatched && x.Value.Deadline <= timestamp).ToArray())
        {
            budget.Held.Remove(entry.Key);
        }

        long remaining = Math.Max(0, access.MonthlyMicros - budget.Used - budget.Held.Values.Sum(x => x.Amount));
        // A crashed process cannot vouch for delivery. A new approval must never replace it implicitly.
        var uncertain = state?.Stage == "Unknown" || state?.Stage == "Running" && !Flight.Owns(state.Attempt);
        if (uncertain && command.Action != "Acknowledge")
        {
            return baseline with { Stage = "Unknown", Reason = "Unknown" };
        }

        if (command.Action == "Discard" || command.Action == "Acknowledge" && uncertain && command.Confirmed)
        {
            if (version != command.Version || state == null)
            {
                return Conflict;
            }

            var cleared = Slot(draftKey, new State("Ready", "", "", "", true, 0, Guid.Empty, [], []), timestamp);
            if (!await store.CommitAsync(owner, timestamp, [cleared], ct))
            {
                return Conflict;
            }

            if (state.Stage == "Running")
            {
                Flight.Cancel(state.Attempt);
            }

            return await ExecuteAsync(id, new("Read"), resolve, canEdit, ct);
        }
        if (state?.Stage == "Ready" || state?.Stage == "Saved" && command.Action == "Read")
        {
            state = null;
        }

        bool preview = command.Action == "Preview";
        if (!store.Unchanged)
        {
            return Conflict;
        }

        if (!preview && state == null)
        {
            return command.Action == "Read" ? baseline : Conflict;
        }

        if (command.Action != "Read" && command.Version != version)
        {
            if (command.Action == "Accept" && state?.Receipt != null && state.Previous == WorldDraftPacket.Digest(command))
            {
                return new("Saved", version, Receipt: state.Receipt);
            }

            return Conflict;
        }
        if (preview && state is { Stage: "Running" or "Review" } && state.Until > timestamp)
        {
            return Conflict;
        }

        if (!preview && state is { Stage: "Preview" } && state.PreviewRun != EngineRun)
        {
            return baseline with { Stage = "Expired", Reason = "Expired" };
        }

        var choice = preview ? command.Connection ?? pref.Connection ?? access.Default : state!.Route;
        var capability = routes.SingleOrDefault(x => x.Binding.Connection == choice);
        var entries = preview ? command.NewEntries : state!.Entries;
        if (state?.Stage == "Running" && (preview || command.Action != "Read"))
        {
            return Conflict;
        }
        WorldSelectedDraft? selection = null;
        WorldDraftPacket? packet = null;
        if (capability != null && runtime is IWorldDraftSimulation simulation)
        {
            packet = WorldDraftPacket.Build(simulation, file, owner, view, capability, access, prefSlot!.Version, entries, now);
        }
        else if (capability != null && !entries && runtime is WorldDraftRuntime production &&
            (!preview || production.CanPreview(capability)))
        {
            selection = await production.PrepareAsync(scope, file, capability, clock, ct);
            if (selection != null)
            {
                if (!store.Unchanged || await resolve() != owner || !await canEdit(id) || !production.Enabled)
                {
                    return Conflict;
                }
                now = clock.GetUtcNow();
                timestamp = now.ToUnixTimeSeconds();
                packet = selection.Bind(prefSlot!.Version);
            }
        }
        if (packet == null || !preview && (state!.Binding != packet.Fingerprint || state.Base != view.Version || timestamp >= state.Until))
        {
            if (preview && state?.Stage == "Preview")
            {
                var invalidated = Slot(draftKey, new State("Ready", "", "", "", true, 0, Guid.Empty, [], []), timestamp);
                if (!await store.CommitAsync(owner, timestamp, [invalidated], ct))
                {
                    return Conflict;
                }

                baseline = baseline with { Version = invalidated.Version };
            }
            return baseline with
            {
                Stage = preview ? "Ready" : "Expired",
                Reason = capability == null ? "Model" : preview ? "Evidence" : "Expired",
                NewEntries = entries,
                Connection = preview ? choice : pref.Connection
            };
        }
        var route = Route(capability!);
        var result = baseline with { Route = route, Remaining = remaining, Ceiling = packet.Ceiling, NewEntries = entries };
        if (preview)
        {
            if (packet.Ceiling > 0 && budget.Held.Values.Any(x => x.Asset == id))
            {
                return result with { Error = "A previous simulated charge is still pending. Continue manually." };
            }

            if (packet.Ceiling > remaining)
            {
                return result with { Error = "Insufficient simulated allowance." };
            }

            state = new("Preview", packet.Fingerprint, view.Version, choice, entries, Math.Min(packet.Until, timestamp + 120), Guid.NewGuid(), [], [], PreviewRun: EngineRun);
            var next = Slot(draftKey, state, state.Until);
            if (!await store.CommitAsync(owner, timestamp, [next], ct))
            {
                return Conflict;
            }

            version = next.Version;
        }
        if (command.Action == "Send")
        {
            if (command != new WorldDraftCommand("Send", version) || state!.Stage != "Preview" || packet.Ceiling > remaining || ct.IsCancellationRequested)
            {
                return Conflict;
            }

            var attempt = state.Attempt;
            using var lease = Flight.Begin(attempt, ct);
            if (lease == null)
            {
                return result with
                {
                    Stage = "Preview",
                    Reason = "Busy",
                    Statements = packet.Grants.Select(g => g.Statement).ToArray(),
                    Expires = state.Until,
                    Preview = packet.Delivery.Input.GetRawText()
                };
            }
            var running = Slot(draftKey, state with { Stage = "Running", Until = packet.Until });
            var reserve = new List<WorldSlot> { running };
            if (packet.Ceiling > 0)
            {
                if (budget.Held.Values.Any(x => x.Asset == id))
                {
                    return Conflict;
                }

                budget.Held.Add(attempt, new(packet.Ceiling, id, packet.Binding.Provider!, state.Until));
                reserve.Add(Slot(budgetKey, budget));
            }
            if (!await store.CommitAsync(owner, timestamp, reserve.ToArray(), ct))
            {
                return Conflict;
            }
            async Task<bool> StillApproved(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (await resolve() != owner || !await canEdit(id) ||
                    await IngestionAvailability.IsUpdatingAsync(database, file!.Work, token))
                {
                    return false;
                }
                using var current = new PrivateWorldStore(database);
                current.Observe();
                return current.GetSlot(owner, prefKey)?.Version == prefSlot!.Version &&
                    current.GetSlot(owner, draftKey)?.Version == running.Version && current.Unchanged;
            }

            // Re-authorize after reserving. No automatic replay after an ambiguous dispatch.
            HostedReply? reply = null;
            bool dispatched = false;
            string? failure = null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                store.Observe();
                var check = await ExecuteAsync(id, new("Read"), resolve, canEdit, deadline.Token);
                if (check?.Stage == "Running" && check.Version == running.Version && !deadline.IsCancellationRequested)
                {
                    if (packet.Ceiling > 0)
                    {
                        if (store.GetSlot(owner, budgetKey)?.Version != reserve[1].Version)
                        {
                            throw new InvalidOperationException();
                        }

                        budget.Held[attempt] = budget.Held[attempt] with { Dispatched = true };
                        if (!await store.CommitAsync(owner, timestamp, [Slot(budgetKey, budget)], deadline.Token))
                        {
                            throw new InvalidOperationException();
                        }
                    }
                    dispatched = true;
                    var sending = runtime switch
                    {
                        IWorldDraftSimulation fixture => fixture.SimulateAsync(packet.Binding, attempt, packet.Delivery, deadline.Token),
                        WorldDraftRuntime live when live.Ready(packet.Binding) => live.SendCheckedAsync(packet.Binding, attempt, packet.Delivery, StillApproved, deadline.Token),
                        _ => throw new InvalidOperationException()
                    };
                    reply = await sending.WaitAsync(deadline.Token);
                }
            }
            catch (LocalGenerationNotSentException)
            {
                dispatched = false;
                failure = "Unsent";
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or HttpRequestException or
                InvalidOperationException or JsonException or KeyNotFoundException)
            {
                // Never persist or display provider text. A lost response remains unresolved.
                failure = ex switch
                {
                    LocalGenerationRejectedException => "Rejected",
                    HttpRequestException { StatusCode: { } code } when (int)code is >= 300 and < 500 && (int)code != 408 => "Rejected",
                    HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => "Invalid",
                    JsonException or KeyNotFoundException => "Invalid",
                    _ => null
                };
            }
            if (packet.Ceiling > 0)
            {
                await SettleAsync(owner, budgetKey, attempt, dispatched, reply);
            }

            store.Observe();
            var current = await ExecuteAsync(id, new("Read"), resolve, canEdit, CancellationToken.None);
            if (current?.Stage != "Running" || current.Version != running.Version)
            {
                return current;
            }

            int excluded = 0;
            var accepted = !deadline.IsCancellationRequested && reply?.Value is JsonElement value &&
                ValidReceipt(packet, reply) ? packet.Read(value, out excluded) : null;
            var indices = accepted?.Where(i => !Exists(view, packet.Grants[i])).DistinctBy(i =>
            {
                var g = packet.Grants[i];
                return (g.Name, g.Subject, g.Relation, g.Target, g.Type, g.Role, g.Reference);
            }).ToArray() ?? [];
            var end = dispatched && reply == null && failure == null && packet.Ceiling == 0 ? "Unknown" :
                accepted == null || accepted.Length == 0 && excluded > 0 ? "Failed" :
                indices.Length == 0 ? "Empty" : "Review";
            var completed = state with { Stage = end, Failure = failure, Indices = indices, Excluded = excluded, Until = Math.Min(timestamp + 604800, packet.Until) };
            var terminal = Slot(draftKey, completed, end == "Unknown" ? null : completed.Until);
            if (store.GetSlot(owner, draftKey)?.Version != running.Version ||
                !await store.CommitAsync(owner, timestamp, [terminal], CancellationToken.None))
            {
                return Conflict;
            }

            return await ExecuteAsync(id, new("Read"), resolve, canEdit, CancellationToken.None);
        }
        if (state == null)
        {
            return Conflict;
        }

        if (command.Action is "Dismiss" or "Restore" or "Accept")
        {
            if (state.Stage != "Review" || !state.Indices.Contains(command.Index))
            {
                return Conflict;
            }

            var index = command.Index;
            if (command.Action == "Accept")
            {
                if (state.Dismissed.Contains(index) || !command.Confirmed ||
                    selection != null && (command.From != selection.Links[index].From || command.To != selection.Links[index].To))
                {
                    return Conflict;
                }

                var grant = packet.Grants[index];
                var name = command.Name?.Trim() ?? grant.Name;
                var target = command.Target?.Trim() ?? grant.Target;
                var edited = name != grant.Name || target != grant.Target || command.Reveal != grant.Reveal;
                if (name != grant.Name || target != grant.Target && target != grant.Alias || target == grant.Alias && command.To == null && view.Links.Any(x => x.Name == grant.Target && x.Type == grant.Type) || command.Reveal.GetValueOrDefault() < grant.Reveal.GetValueOrDefault() ||
                    !entries && (command.From == null || command.To == null))
                {
                    return result with { Stage = "Invalid", Error = "Check the proposed identities and visibility." };
                }

                var edit = new CrewEdit(view.Version, Guid.NewGuid(), Character: command.From, Name: name, Craft: command.To,
                    Vessel: target, Type: grant.Type, Role: grant.Role, Reference: grant.Reference, Confirmed: true,
                    Introduction: command.Reveal == null, Reveal: command.Reveal, Subject: grant.Subject, Relation: grant.Relation);
                var applied = PrivateWorldService.Prepare(scope, file, rows, edit, now, out var assertion);
                if (assertion == null)
                {
                    return new("Invalid", Error: applied.Error);
                }

                var mode = runtime is WorldDraftRuntime ? "Local · schema 2" : "Simulated";
                var origin = $"{mode} · {route.Label} · {route.Model} · {(edited ? "Manual edit" : "Accepted")} · {grant.Source:D}/{grant.Revision}";
                var pending = state.Indices.Where(x => x != index && !Exists(applied, packet.Grants[x])).ToArray();
                var next = Slot(draftKey, state with
                {
                    Stage = pending.Length == 0 ? "Saved" : "Review",
                    Indices = pending,
                    Base = applied.Version,
                    Receipt = assertion.Operation,
                    Previous = WorldDraftPacket.Digest(command)
                }, state.Until);
                if (runtime is WorldDraftRuntime live && !live.Ready(packet.Binding) ||
                    !await store.CommitAsync(owner, timestamp, [next], ct, file, assertion with { Origin = origin }))
                {
                    return Conflict;
                }

                return new("Saved", next.Version, Receipt: assertion.Operation);
            }
            var dismissed = state.Dismissed.ToHashSet();
            if (command.Action == "Dismiss")
            {
                dismissed.Add(index);
            }
            else
            {
                dismissed.Remove(index);
            }

            state = state with { Dismissed = dismissed.ToArray() };
            var slot = Slot(draftKey, state, state.Until);
            if (!await store.CommitAsync(owner, timestamp, [slot], ct))
            {
                return Conflict;
            }

            version = slot.Version;
        }
        else if (command.Action is not ("Preview" or "Read"))
        {
            return Conflict;
        }

        if (!store.Unchanged && command.Action == "Read")
        {
            return Conflict;
        }



        var proposals = state.Indices.Select(i =>
        {
            var g = packet.Grants[i];
            var matches = view.Links.Where(x => x.Type == g.Subject && x.Name == g.Name || x.Type == g.Type && (x.Name == g.Target || x.Name == g.Alias))
                .DistinctBy(x => x.From).Select(x => new WorldDraftChoice(x.From, x.Name, x.Type)).ToArray();
            var label = WorldConnections.Describe(PrivateWorldService.Types[g.Subject], PrivateWorldService.Types[g.Type],
                new(Guid.Empty, Enum.Parse<Relation>(g.Relation), Guid.Empty, g.Role))!.Value.Item1;
            return new WorldDraftRow(i, g.Name, g.Subject, g.Relation, label, g.Alias ?? g.Target, g.Type, g.Reference, g.Reveal,
                state.Dismissed.Contains(i), matches);
        }).ToArray();
        return result with
        {
            Version = version,
            Stage = state.Stage,
            Rows = proposals,
            Excluded = state.Excluded,
            Expires = state.Until,
            Reason = state.Stage == "Failed" ? state.Failure ?? "Invalid" : null,
            Statements = state.Stage == "Preview" ? packet.Grants.Select(g => g.Statement).ToArray() : null,
            Preview = state.Stage == "Preview" ? packet.Delivery.Input.GetRawText() : null
        };
    }

    private static bool Exists(PrivateWorld view, GrantedConnection g) => view.Links.Any(x => x.Forward && x.Name == g.Name &&
        (x.Target == g.Target || x.Target == g.Alias) && x.Relation == g.Relation && x.Role == g.Role && x.Reference == g.Reference);

    private static bool ValidReceipt(WorldDraftPacket packet, HostedReply reply) => packet.Ceiling == 0 ||
        reply.Input is > 0 and <= DraftContract.MaxInput && reply.Output is >= 0 and <= DraftContract.MaxOutput &&
        HostedTariff.Get(packet.Binding.Provider!).Price(reply.Input, reply.Output) <= packet.Ceiling;

    internal Task ReconcileAsync(Guid owner, string month, Guid attempt, HostedReply reply) =>
        SettleAsync(owner, "simulated/" + month, attempt, true, reply);

    private async Task SettleAsync(Guid owner, string key, Guid attempt, bool sent, HostedReply? reply)
    {
        if (sent && (reply == null || reply.Input is <= 0 or > DraftContract.MaxInput || reply.Output is < 0 or > DraftContract.MaxOutput))
        {
            return;
        }

        for (int i = 0; i < 3; i++)
        {
            using var store = new PrivateWorldStore(database);
            store.Observe();
            var budget = Read<Budget>(store.GetSlot(owner, key));
            if (budget == null || !budget.Held.Remove(attempt, out var held) || sent && !held.Dispatched)
            {
                return;
            }

            long cost = sent ? HostedTariff.Get(held.Provider).Price(reply!.Input, reply.Output) : 0;
            if (cost > held.Amount)
            {
                return;
            }

            if (await store.CommitAsync(owner, clock.GetUtcNow().ToUnixTimeSeconds(),
                [Slot(key, budget with { Used = budget.Used + cost })], CancellationToken.None))
            {
                return;
            }
        }
    }
}
