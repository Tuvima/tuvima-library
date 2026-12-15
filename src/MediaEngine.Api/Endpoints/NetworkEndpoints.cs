using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Networking;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage.Configuration;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static class NetworkEndpoints
{
    /// <summary>409 code and plain message when outside access is switched on before a server administrator has a password or passkey.</summary>
    public const string AdministratorNeedsPasswordCode = "administrator_needs_password";

    public const string AdministratorNeedsPasswordMessage =
        "Add a password or passkey to the server administrator's sign-in before turning on access away from home.";

    private const int OutsideSignInListLimit = 20;

    public static IEndpointRouteBuilder MapNetworkEndpoints(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/settings/network")
            .WithTags("Network & Remote Access");

        settings.MapGet("", (IConfigurationLoader configuration) =>
            Results.Ok(NetworkContractMapper.ToContract(configuration.LoadNetwork())))
            .WithName("GetNetworkSettings")
            .WithSummary("Return desired local, remote, and network-streaming settings.")
            .Produces<NetworkSettingsDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkStatusRead);

        settings.MapPut("", async (
            NetworkSettingsDto request,
            IConfigurationLoader configuration,
            ClaimsPrincipal user,
            [FromServices] RecentSignInGuard recentSignIn,
            IOutsideAccessGate outsideAccess,
            [FromServices] IOutsideSessionEnder outsideSessions,
            [FromServices] IOutsideAccessPolicy outsidePolicy,
            CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseHumanIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var current = configuration.LoadNetwork();
            var proposed = NetworkContractMapper.ToStorage(request);
            // The strict public-address rule applies when saving, so a hand-edited older value never stops startup.
            if (!string.IsNullOrWhiteSpace(proposed.Remote.PublicHostname)
                && !PublicAddress.IsValid(proposed.Remote.PublicHostname))
            {
                return ApiErrors.BadRequest(PublicAddress.RuleMessage);
            }
            if (proposed.Local.Port != current.Local.Port)
            {
                return ApiErrors.Conflict("Use the Change Port action so Library can check the new port before saving it.");
            }

            // Only the door workflow checks the certificate source, shared address and port availability.
            if (proposed.Remote.BuiltInHttps &&
                (!current.Remote.BuiltInHttps || proposed.Remote.EffectiveHttpsPort != current.Remote.EffectiveHttpsPort))
            {
                return ApiErrors.Conflict("Use the Remote access guide to turn on built-in HTTPS or change its port.");
            }

            // Outside access needs somebody to look after it: switching it on (or to another way in) waits until an
            // enabled server administrator has a password or passkey. Switching it off, or saving other settings, never waits.
            if (!string.Equals(proposed.Remote.ConnectionMode, NetworkConnectionModes.LocalOnly, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(proposed.Remote.ConnectionMode, current.Remote.ConnectionMode, StringComparison.OrdinalIgnoreCase)
                && !await outsideAccess.HasSecuredAdministratorAsync(ct).ConfigureAwait(false))
            {
                return ApiErrors.Conflict(AdministratorNeedsPasswordCode, AdministratorNeedsPasswordMessage);
            }

            try
            {
                configuration.SaveNetwork(proposed);
                // The kept answer to "is outside access on?" is dropped so the new setting applies to the very next request.
                outsidePolicy.Invalidate();
                if (!proposed.Remote.HasOutsidePath)
                {
                    // Outside access is off: anyone still signed in from outside is signed out now, and home is not touched.
                    await outsideSessions.EndOutsideSessionsAsync(OutsideSignInRefusedException.AccessOffCode, ct).ConfigureAwait(false);
                }

                return Results.Ok(NetworkContractMapper.ToContract(proposed));
            }
            catch (ConfigValidationException ex)
            {
                return ApiErrors.BadRequest(string.Join(" ", ex.ValidationMessages));
            }
        })
        .WithName("UpdateNetworkSettings")
        .WithSummary("Save desired network settings that do not move the active listener.")
        .Produces<NetworkSettingsDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        // Remembering the home-network question needs no fresh "Confirm it's you": it changes one flag, never what the app listens on.
        settings.MapPost("/firewall-answered", (IConfigurationLoader configuration) =>
        {
            var current = configuration.LoadNetwork();
            current.Local.FirewallPromptAnswered = true;
            try
            {
                configuration.SaveNetwork(current);
                return Results.Ok(NetworkContractMapper.ToContract(current));
            }
            catch (ConfigValidationException ex)
            {
                return ApiErrors.BadRequest(string.Join(" ", ex.ValidationMessages));
            }
        })
        .WithName("MarkFirewallPromptAnswered")
        .WithSummary("Remember that the first-run home-network question was answered.")
        .Produces<NetworkSettingsDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        var network = app.MapGroup("/network")
            .WithTags("Network & Remote Access");

        network.MapGet("/status", (NetworkStatusService status) => Results.Ok(status.GetStatus()))
            .WithName("GetNetworkRuntimeStatus")
            .WithSummary("Return observed connectivity state without mixing it into configuration.")
            .Produces<NetworkRuntimeStatusDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkStatusRead);

        // The guided "away from home" flow reads this once per step. It reads only: nothing is saved. ?intent=skip is a wish the flow
        // passes along ("Not now"); it never changes what the Engine allows, so the role check below is the only gate.
        network.MapGet("/remote-check", async (
            IRemoteCheckService check,
            [FromQuery] string? intent,
            CancellationToken ct) =>
            Results.Ok(await check.CheckAsync(string.Equals(intent?.Trim(), "skip", StringComparison.OrdinalIgnoreCase), ct)))
            .WithName("GetNetworkRemoteCheck")
            .WithSummary("Check what is needed to reach Library away from home and suggest the easiest way, in plain findings.")
            .Produces<RemoteCheckResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkStatusRead);

        // The one-click fix for "Library does not trust your proxy yet" (spec remote-access D12). Administrators only; the role check
        // is the only gate, and it only ever closes a gap (outside visitors on the proxy port count as outside). Safe to repeat.
        network.MapPost("/remote-fix/trust-proxy", (IRemoteFixService fixes) =>
        {
            try
            {
                return Results.Ok(fixes.TrustProxy());
            }
            catch (ConfigValidationException ex)
            {
                return ApiErrors.BadRequest(string.Join(" ", ex.ValidationMessages));
            }
        })
        .WithName("TrustRemoteProxy")
        .WithSummary("Let Library trust the proxy or tunnel on this computer by turning on the Dashboard's proxy port. Safe to repeat.")
        .Produces<RemoteFixResultDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        // Who has tried to sign in from outside the home network lately (newest first), so the person setting this up can
        // see that the way in works and who was turned away. Addresses are never kept, only the kind of place.
        network.MapGet("/outside-sign-ins", async (IOutsideSignInHistory history, CancellationToken ct) =>
            Results.Ok(await history.GetRecentAsync(OutsideSignInListLimit, ct).ConfigureAwait(false)))
            .WithName("GetNetworkOutsideSignIns")
            .WithSummary("Return the last 20 attempts to sign in from outside the home network, with who, when, how and whether they got in.")
            .Produces<IReadOnlyList<OutsideSignInDto>>()
        .RequireAdmin();

        // One switch for "turn away-from-home access off now". It puts the connection mode back to local-only and removes
        // the router door Library opened; the address, ports and trusted proxies stay as they were, and home access is not
        // touched. Safe to repeat. It needs no fresh "Confirm it's you": it only ever closes a door.
        network.MapPost("/remote-off", async (
            IConfigurationLoader configuration,
            RouterPortMappingCoordinator routerMappings,
            [FromServices] ITuvimaAddressService tuvimaAddress,
            [FromServices] IOutsideSessionEnder outsideSessions,
            [FromServices] IOutsideAccessPolicy outsidePolicy,
            CancellationToken ct) =>
        {
            var current = configuration.LoadNetwork();
            var wasOn = current.Remote.HasOutsidePath || current.Remote.AutomaticRouterConfiguration;
            if (wasOn)
            {
                current.Remote.ConnectionMode = NetworkConnectionModes.LocalOnly;
                current.Remote.AutomaticRouterConfiguration = false;
                // The built-in secure connection is part of away-from-home access, so it goes off too (it stops listening at the next restart).
                current.Remote.BuiltInHttps = false;
                try
                {
                    configuration.SaveNetwork(current);
                }
                catch (ConfigValidationException ex)
                {
                    return ApiErrors.BadRequest(string.Join(" ", ex.ValidationMessages));
                }
            }

            // Dropped even when nothing was saved, so "off" never waits for the kept answer to run out.
            outsidePolicy.Invalidate();

            // The Engine refuses outside sign-ins and outside requests from now on; everyone already signed in from outside is
            // signed out. Home sessions are not touched. Safe to repeat.
            await outsideSessions.EndOutsideSessionsAsync(OutsideSignInRefusedException.AccessOffCode, ct).ConfigureAwait(false);

            // Tuvima ID stops publishing the address. Best effort: it only reports a problem, and home use is never touched.
            await tuvimaAddress.SetRemoteAccessAsync(false, null, ct).ConfigureAwait(false);

            // With the mode back at local-only the coordinator removes the door it opened (and does nothing when there is none).
            await routerMappings.EnsureMappingAsync(ct).ConfigureAwait(false);
            return Results.Ok(new RemoteOffResultDto { WasOn = wasOn, ConnectionMode = NetworkConnectionModes.LocalOnly });
        })
        .WithName("TurnOffRemoteAccess")
        .WithSummary("Switch away-from-home access off at once without touching home access.")
        .Produces<RemoteOffResultDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        // The router door and the built-in secure connection (spec built-in-https-and-router-door). Opening is always the owner's
        // act: nothing here runs at install or on its own.
        network.MapGet("/door", async ([FromServices] RouterDoorService door, CancellationToken ct) => Results.Ok(await door.GetStatusAsync(ct)))
            .WithName("GetRouterDoor")
            .WithSummary("Where the router door and secure connection stand, in plain terms.")
            .Produces<RouterDoorStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/door/open", async ([FromServices] RouterDoorService door, CancellationToken ct) => Results.Ok(await door.OpenAsync(ct)))
            .RequireSecuredAccount()
            .WithName("OpenRouterDoor")
            .WithSummary("Turn on the secure connection and ask the router to open its port.")
            .Produces<RouterDoorStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/door/check", async ([FromServices] RouterDoorService door, CancellationToken ct) => Results.Ok(await door.CheckAgainAsync(ct)))
            .WithName("CheckRouterDoorAgain")
            .WithSummary("Ask the router again and read the result.")
            .Produces<RouterDoorStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/door/port", async (RouterDoorPortRequest request, [FromServices] RouterDoorService door, CancellationToken ct) =>
            Results.Ok(await door.UsePortAsync(request.Port, ct)))
            .RequireSecuredAccount()
            .WithName("MoveRouterDoorPort")
            .WithSummary("Open the door on another port that is free on this computer.")
            .Produces<RouterDoorStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        // The away connection by Tuvima address (away connection spec). Both calls are the owner's own act; reading asks Tuvima ID for the
        // address but starts no check.
        network.MapGet("/away", async ([FromServices] AwayConnectionService away, CancellationToken ct) => Results.Ok(await away.GetStatusAsync(ct)))
            .WithName("GetAwayConnection")
            .WithSummary("Where the away-from-home connection by Tuvima address stands, in plain terms.")
            .Produces<AwayConnectionStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/away/check", async ([FromServices] AwayConnectionService away, CancellationToken ct) => Results.Ok(await away.CheckAsync(ct)))
            .WithName("CheckAwayConnection")
            .WithSummary("Turn remote access on at Tuvima ID and ask for the outside check.")
            .Produces<AwayConnectionStatusDto>()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        // The Dashboard's secure address answers Tuvima's outside check with its own service credential. A word Library did not ask for
        // is a plain not-found, so nothing is revealed to anyone else.
        network.MapGet("/away/probe/{token}", (string token, [FromServices] ProbeTokenRegister tokens) =>
            tokens.IsExpected(token) ? Results.Text(token, "text/plain") : ApiErrors.NotFound("Not found."))
            .WithName("AnswerAwayProbe")
            .WithSummary("Return a check word Tuvima ID's outside check asked for, for the Dashboard's secure address.")
            .Produces<string>(contentType: "text/plain")
            .Produces(StatusCodes.Status404NotFound)
            .RequireAuthorization(AuthPolicies.DashboardService);

        // The Apps page shows these two addresses to every signed-in person; the address is not a secret, and nothing else
        // from the network settings or status is returned.
        network.MapGet("/app-addresses", (NetworkStatusService status) => Results.Ok(status.GetAppAddresses()))
            .WithName("GetNetworkAppAddresses")
            .WithSummary("Return the address to type into a Library app at home and, when set up, away from home, for any signed-in person.")
            .Produces<NetworkAppAddressesDto>()
        .RequireHumanSelfService();

        // The Dashboard's discovery answer is anonymous, so it asks with its own service credential (no signed-in person).
        network.MapGet("/outside-address", (NetworkStatusService status) =>
            Results.Ok(new NetworkOutsideAddressDto { OutsideAddress = status.GetOutsideAddress() }))
            .WithName("GetNetworkOutsideAddress")
            .WithSummary("Return the outside address apps use away from home, or none, for the Dashboard's discovery answer.")
            .Produces<NetworkOutsideAddressDto>()
        .RequireAuthorization(AuthPolicies.DashboardService);

        network.MapPost("/tests/local", async (INetworkDiagnosticsService diagnostics, CancellationToken ct) =>
            Results.Ok(await diagnostics.TestLocalAsync(ct)))
            .WithName("TestLocalNetworkConnection")
            .Produces<NetworkTestResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/tests/remote", async (INetworkDiagnosticsService diagnostics, CancellationToken ct) =>
            Results.Ok(await diagnostics.TestRemoteAsync(ct)))
            .WithName("TestRemoteNetworkConnection")
            .Produces<NetworkTestResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/bandwidth-test", async (INetworkDiagnosticsService diagnostics, CancellationToken ct) =>
            Results.Ok(await diagnostics.TestBandwidthAsync(ct)))
            .WithName("TestNetworkUploadBandwidth")
            .WithSummary("Run an intentional upload measurement when an external measurement target is configured.")
            .Produces<NetworkBandwidthStatusDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/port-change/check", async (
            PortAvailabilityRequest request,
            INetworkDiagnosticsService diagnostics,
            CancellationToken ct) => Results.Ok(await diagnostics.CheckPortAvailabilityAsync(request.Port, ct)))
            .WithName("CheckNetworkPortAvailability")
            .Produces<PortAvailabilityResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/port-change/apply", async (
            PortAvailabilityRequest request,
            INetworkDiagnosticsService diagnostics,
            IConfigurationLoader configuration,
            RouterPortMappingCoordinator routerMappings,
            SecureAccountGate secureAccount,
            CancellationToken ct) =>
        {
            var availability = await diagnostics.CheckPortAvailabilityAsync(request.Port, ct);
            if (!availability.Available)
            {
                return ApiErrors.Conflict(availability.Message);
            }

            var current = configuration.LoadNetwork();
            current.Local.Port = request.Port;
            try
            {
                configuration.SaveNetwork(current);
                if (current.Remote.AutomaticRouterConfiguration
                    && current.Remote.ConnectionMode == NetworkConnectionModes.DirectOnly
                    && !await secureAccount.IsLockedAsync(ct))
                {
                    await routerMappings.EnsureMappingAsync(ct);
                }

                return Results.Ok(new PortAvailabilityResultDto
                {
                    Port = request.Port,
                    Available = true,
                    RestartRequired = true,
                    Message = $"Port {request.Port} passed validation and was saved. The current address remains active until the Dashboard restarts.",
                });
            }
            catch (ConfigValidationException ex)
            {
                return ApiErrors.BadRequest(string.Join(" ", ex.ValidationMessages));
            }
        })
        .WithName("ApplyNetworkPortChange")
        .Produces<PortAvailabilityResultDto>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/router/renew", async (
            RouterPortMappingCoordinator routerMappings,
            NetworkStatusService status,
            CancellationToken ct) =>
        {
            await routerMappings.EnsureMappingAsync(ct);
            return Results.Ok(status.GetStatus());
        })
        .RequireSecuredAccount()
        .WithName("RenewNetworkRouterMapping")
        .WithSummary("Renew or recreate the Library-owned router mapping now.")
        .Produces<NetworkRuntimeStatusDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        network.MapPost("/reset", (IConfigurationLoader configuration, [FromServices] IOutsideAccessPolicy outsidePolicy) =>
        {
            var defaults = new NetworkSettings();
            configuration.SaveNetwork(defaults);
            outsidePolicy.Invalidate();
            return Results.Ok(NetworkContractMapper.ToContract(defaults));
        })
        .WithName("ResetNetworkSettings")
        .WithSummary("Reset only network settings to local-first, remote-disabled defaults.")
        .Produces<NetworkSettingsDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.NetworkConfigWrite);

        return app;
    }
}
