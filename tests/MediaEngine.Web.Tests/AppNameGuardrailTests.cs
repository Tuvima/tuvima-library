using System.Text.RegularExpressions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The app is called Library; Tuvima is the company and brand. Every string a person can see (page titles, Settings and
/// Setup copy, error messages, alerts, the PWA manifest, the native apps) names the app "Library". "Tuvima" stays only
/// where it is the company or brand, or a technical name that must not change; each of those is listed in
/// <see cref="Allowed"/> with its reason. Code identifiers, namespaces, URLs and comments are not checked.
/// </summary>
public sealed partial class AppNameGuardrailTests
{
    private static readonly string[] ScannedRoots = ["src", "clients", "config"];

    private static readonly HashSet<string> ScannedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".razor", ".cs", ".resx", ".js", ".webmanifest", ".html", ".json", ".kt", ".swift", ".xml", ".brs", ".plist", ".strings",
    };

    private static readonly string[] SkippedFolders =
    [
        "/bin/", "/obj/", "/build/", "/node_modules/", "/.gradle/",
        "/wwwroot/lib/", "/wwwroot/vendor/",
        // Local credentials, gitignored and never shipped.
        "config/secrets/", "config/.secrets/",
        // JSON Schema titles for editors and validation tooling, read by developers rather than shown in the app.
        "config/schemas/",
        // Development-only seed and test harness output; never shown in a release build.
        "src/MediaEngine.Api/DevSupport/",
    ];

    /// <summary>The places "Tuvima" is kept on purpose: (file, text the line contains, why).</summary>
    private static readonly AllowedUse[] Allowed =
    [
        new("src/MediaEngine.Contracts/Details/PrivateWorld.cs", "Publisher = \"Tuvima Social\"", "Exact signed publisher identity required by Social schema 1."),
        new("clients/apple/iOS/BeaconView.swift", "Section(\"Tuvima Lens\")", "ADR-0501 names the contextual feature Tuvima Lens."),
        new("clients/android/mobile/src/main/java/com/tuvima/library/mobile/BeaconEntry.kt", "Text(\"Tuvima Lens\")", "ADR-0501 names the contextual feature Tuvima Lens."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "<value>Tuvima Lens</value>", "ADR-0501 names the contextual feature Tuvima Lens. The app remains Library."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "© {0} Tuvima", "Copyright identifies the company."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima Sans · SIL OFL", "The license link names the bundled typeface."),
        new("src/MediaEngine.Web/Resources/SoftwareCredits.json", "\"Authors\": \"Tuvima\"", "Package metadata credits the company as the author of the Wikidata libraries."),
        new("src/MediaEngine.AI/Infrastructure/SharedAiRuntime.cs", "\"Tuvima\", \"AI Runtimes\"", "Folder name on disk; renaming it would orphan installed AI runtimes."),
        new("src/MediaEngine.Domain/Services/TuvimaDataPaths.cs", "\"Tuvima\", \"data\"", "Folder name on disk for the data store and managed library."),
        new("src/MediaEngine.Api/Program.cs", "ServiceName = \"Tuvima Library\"", "Windows service identity used by the installer and service manager."),
        new("src/MediaEngine.Web/Program.cs", "ServiceName = \"Tuvima Library Dashboard\"", "Windows service identity used by the installer and service manager."),
        new("src/MediaEngine.Api/Security/TuvimaAuthentication.cs", "Scheme = \"Tuvima\"", "Authentication scheme identifier, never shown."),
        new("src/MediaEngine.Application/Networking/LocalDiscoveryHostedService.cs", "\"Tuvima Library._tuvima._tcp.local\"", "Local network discovery service name the apps look for."),
        new("src/MediaEngine.Application/Networking/LocalDiscoveryHostedService.cs", "\"product=Tuvima Library\"", "Discovery product identifier the apps check."),
        new("src/MediaEngine.Application/Networking/TailscaleRemoteConnectivityProvider.cs", "\"Tuvima Library\", StringComparison.Ordinal", "Matches the server's product identifier."),
        new("src/MediaEngine.Contracts/Authentication/ClientAuthorizationContracts.cs", "Product { get; init; } = \"Tuvima Library\"", "Wire product identifier the apps check when pairing."),
        new("src/MediaEngine.Web/Startup/DashboardPipelineExtensions.cs", "product = \"Tuvima Library\"", "Wire product identifier the apps check when pairing."),
        new("src/MediaEngine.Contracts/Startup/ProcessInstanceLease.cs", "Tuvima lease owner", "Internal process lease name, never shown."),
        new("src/MediaEngine.Identity/FirstPartyIdentityService.cs", "TwoStepIssuer = \"Tuvima Library\"", "Brand shown in authenticator apps beside the code, so the account is recognisable among others."),
        new("src/MediaEngine.Ingestion/AudioMetadataTagger.cs", "Tuvima identifier tag", "The name of the tag family Tuvima writes into audio files."),
        new("src/MediaEngine.Web/Components/Profiles/ProfileAvatarPalette.cs", "\"Tuvima purple\"", "Brand colour name."),
        new("src/MediaEngine.Application/LocalAssets/FileWrites/ViewProfileNameFormats.cs", "\"Tuvima Added By\"", "Name of the custom property Library writes into Word, Excel and PowerPoint files (batched write-back D7); a technical name that other tools read, so it stays as the spec fixes it."),
        new("src/MediaEngine.Api/DependencyInjection/TuvimaHttpClientRegistration.cs", "\"Tuvima Library/1.0", "User-Agent sent to metadata providers, who ask for a stable product name."),
        new("src/MediaEngine.Web/Services/Integration/ExternalAuthenticationRegistration.cs", "\"Tuvima-Library/1.0\"", "User-Agent sent to sign-in providers."),
        new("src/MediaEngine.Application/Networking/RemoteCheckService.cs", "Tuvima ID", "The remote sign-in check names the separate household identity service."),
        new("src/MediaEngine.Api/Endpoints/TuvimaIdSignInEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Api/Security/TuvimaIdAdministratorGate.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdIdTokenValidator.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/Webhooks/WebhookTransport.cs", "request.Headers.Add(\"Tuvima-", "Webhook header names that receivers verify."),
        new("src/MediaEngine.Api/Endpoints/TuvimaIdEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdConfigurationProvider.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdDiscovery.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdLinkService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdLocalLink.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdReturnAddresses.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdSignInService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Web/Services/Integration/DashboardTuvimaIdSignInEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdEmailInvitations.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdNameSync.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Api/Endpoints/AccountEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Web/Services/Integration/TuvimaIdMessages.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Web/Services/Integration/DashboardAuthenticationEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so the sign-in, invitation and link pages name it."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdServerClient.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdPlanProofKeySource.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdSyncHostedService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdSyncService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Identity/AccountExternalLoginService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Storage/Backup/BackupTableClassification.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Storage/TuvimaIdLinkRepository.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so the Settings > Security card and its messages name it; Tuvima Trove, named on the same line, is the company's plan that linking needs."),
        new("config/tuvima-id.json", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Api/Endpoints/NetworkEndpoints.cs", "Tuvima", "Tuvima ID and its address service are the separate Tuvima service (its own product, not this app) that gives the server an away-from-home address, so people see them by that name."),
        new("src/MediaEngine.Identity/OutsideSignInRefusedException.cs", "Tuvima", "Tuvima ID is the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/Networking/AwayConnectionService.cs", "Tuvima", "Tuvima ID and its address service are the separate Tuvima service (its own product, not this app) that gives the server an away-from-home address, so people see them by that name."),
        new("src/MediaEngine.Api/Security/TuvimaAddressService.cs", "Tuvima", "Tuvima ID and its address and certificate service are the separate Tuvima service (its own product, not this app) that gives the server an away-from-home address, so people see them by that name."),
        new("src/MediaEngine.Api/Security/TuvimaCertificateSource.cs", "Tuvima", "Tuvima ID and its address and certificate service are the separate Tuvima service (its own product, not this app) that gives the server an away-from-home address, so people see them by that name."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima helps your friends", "Tuvima is the company whose address service and plan give the server its away-from-home address (away connection spec); the first-use card wording is fixed by the spec."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Your Tuvima plan", "Tuvima is the company whose address service and plan give the server its away-from-home address (away connection spec); the first-use card wording is fixed by the spec."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima's address service is not answering", "Tuvima is the company whose address service and plan give the server its away-from-home address (away connection spec); the first-use card wording is fixed by the spec."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima's address service is not available", "Tuvima is the company whose address service and plan give the server its away-from-home address (away connection spec); the first-use card wording is fixed by the spec."),
        new("clients/tv-web/platforms/webos/appinfo.json", "\"vendor\": \"Tuvima\"", "The company that publishes the TV app."),
        new("clients/tv-web/platforms/tizen/config.xml", ">Tuvima</author>", "The company that publishes the TV app; Samsung's package format names the author."),
        new("src/MediaEngine.Application/Collections/ListImport/Sources/TraktListSource.cs", "\"Tuvima Library/1.0", "User-Agent sent to Trakt, which asks for a stable product name."),
        new("config/providers/", "\"user_agent\": \"Tuvima Library/1.0", "User-Agent sent to metadata providers, who ask for a stable product name."),
        new("src/MediaEngine.Application/Approvals/ApprovalStatementBuilder.cs", "\"Official plugin from Tuvima\"", "The company that publishes Official plugins (developer-tools spec D-H trust levels)."),
        new("src/MediaEngine.Application/Approvals/ApprovalStatementBuilder.cs", "\"Community, not checked by Tuvima\"", "The company that verifies plugins (developer-tools spec D-H trust levels)."),
        new("src/MediaEngine.Application/Approvals/ApprovalStatementBuilder.cs", "\"Added by hand, not checked by Tuvima\"", "The company that verifies plugins (developer-tools spec D-H trust levels)."),
        new("src/MediaEngine.Web/Components/Shared/AppOfficialPill.razor", "Official Tuvima", "The company that publishes Official plugins: the pill with the Tuvima icon (Plugins and Integrations screens v3 D28)."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Made by Tuvima", "The company that publishes Official plugins: the pill's tooltip."),
        new("src/MediaEngine.Application/Approvals/ApprovalStatementBuilder.cs", "\"Tuvima hasn't checked this plugin.", "The company that verifies plugins; the not-verified warning (developer-tools spec D-H trust levels)."),
        new("src/MediaEngine.Application/Plugins/Setup/PluginPageModelBuilder.cs", "A plugin Tuvima has checked", "The company that verifies plugins: the About card's Made by line."),
        new("src/MediaEngine.Application/Plugins/Setup/PluginPageModelBuilder.cs", "there is no Tuvima version to compare with", "The company's own copy of a plugin file, which a private plugin does not have (Plugins screens v5 D54)."),
        new("src/MediaEngine.Application/Plugins/Setup/PluginPageModelBuilder.cs", "Differs from Tuvima's version", "The company's own copy of a plugin file that ships with Library (Plugins screens v5 D54)."),
        new("src/MediaEngine.Application/Plugins/Files/", "\"Tuvima's version\"", "The company's own copy of a plugin file that ships with Library; a locked-field message names it (Plugins screens v5 D55)."),
        new("src/MediaEngine.Api/Endpoints/PluginEndpoints.cs", "differs from Tuvima's version", "The company's own copy of a plugin file that ships with Library (Plugins screens v5 D54)."),
        new("src/MediaEngine.Web/Components/Settings/Plugins/PluginFileCard.razor", "Tuvima's version", "The company's own copy of a plugin file that ships with Library (Plugins screens v5 D54)."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Reset to Tuvima's version", "The company's own copy of a plugin file that ships with Library: the Reset button and its question (Plugins screens v5 D55)."),
        new("src/MediaEngine.Application/Plugins/Files/PluginFileEditor.cs", "Tuvima's version", "The company's own copy of a plugin file that ships with Library; the reset and reload messages name it (Plugins screens v5 D55)."),
        new("src/MediaEngine.Application/Plugins/Files/PluginFileEditor.cs", "no Tuvima version", "The company's own copy of a plugin file, which a private plugin does not have (Plugins screens v5 D55)."),
        new("src/MediaEngine.Api/Endpoints/PluginEndpoints.cs", "Puts Tuvima's pristine copy", "The company's own copy of a plugin file that ships with Library (Plugins screens v5 D55)."),
        new("src/MediaEngine.Api/Endpoints/BackupDestinationEndpoints.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Api/Endpoints/SetupEndpoints.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/DatabaseBackupService.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/PendingRestoreImportService.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/TuvimaCloudRestoreService.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/TuvimaCloudRestoreService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/Backups/CloudRestoredServerKeyRotationWorker.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); this is a log line naming it."),
        new("src/MediaEngine.Application/Backups/PendingRestoreImportService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); these are log lines naming it."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaIdRestoredKeyRotation.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); these are log lines naming it."),
        new("config/tuvima_cloud_backup.json", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/StandInTuvimaCloud.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/TuvimaCloudBackupService.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/BackupSettingsManager.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/IBackupDestination.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Application/Backups/TuvimaCloudBackupStore.cs", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima Cloud", "Tuvima Cloud is the company's own storage service for backups (Tuvima Cloud backup spec); the name is the product's."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "stored with Tuvima. Tuvima can't read it", "The company, which cannot read or reset a sealed cloud backup (Tuvima Cloud backup spec D2, D3): the plain no-recovery wording."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Tuvima can't reset it", "The company, which cannot read or reset a sealed cloud backup (Tuvima Cloud backup spec D2, D3): the plain no-recovery wording."),
        new("src/MediaEngine.Web/Resources/SharedStrings.resx", "Chat is part of Tuvima.", "The company's subscription: the one quiet line on the Watch together Chat card, worded by Locked spec watch-together-v2 D16."),
        new("src/MediaEngine.Api/Endpoints/WatchTogetherChatEndpoints.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); these are the Engine's action summaries for developers."),
        new("src/MediaEngine.Application/TuvimaId/TuvimaSocialClient.cs", "Tuvima Social", "Tuvima Social is the company's separate chat service (its own product, not this app); these are log lines naming it (contract section 14)."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherChatRooms.cs", "Tuvima Social", "Tuvima Social is the company's separate chat service (its own product, not this app); these are log lines naming it (contract section 14)."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherChatService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherAccessService.cs", "Tuvima ID", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app), so people see it by that name."),
        new("src/MediaEngine.Web/Services/WatchTogether/WatchTogetherChatWording.cs", "through Tuvima", "Tuvima is the company that runs chat for self-hosted apps: the first-use card and its one line are fixed by Locked specs watch-together-v3 D15 and v4 D28."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherChatCardService.cs", "through Tuvima", "Tuvima is the company that runs chat for self-hosted apps: the first-use card is fixed by Locked specs watch-together-v3 D15 and v5 D34."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherChatCardService.cs", "Tuvima can read it", "Tuvima is the company that runs chat: the first-use card must say who can read it (watch-together-v3 D15)."),
        new("src/MediaEngine.Application/WatchTogether/WatchTogetherChatCardService.cs", "Tuvima staff", "Tuvima is the company whose staff never review chat (watch-together-v3 D15)."),
        new("clients/android/core/src/main/java/com/tuvima/library/core/WatchTogetherChatWording.kt", "through Tuvima", "Tuvima is the company that runs chat for self-hosted apps; the first-use offer line is fixed by Locked specs watch-together-v3 D15 and v5 D34."),
        new("clients/android/core/src/test/java/com/tuvima/library/core/WatchTogetherChatKeeperTest.kt", "Tuvima ID was asked", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); this is a code comment or test name, not words a person reads."),
        new("clients/apple/Shared/WatchTogetherChatModels.swift", "through Tuvima", "Tuvima is the company that runs chat for self-hosted apps; the first-use offer line is fixed by Locked specs watch-together-v3 D15 and v5 D34."),
        new("clients/apple/Shared/WatchTogetherChatModels.swift", "Tuvima ID to chat", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); the chat sign-in code screen names it (watch-together-v5 D38)."),
        new("clients/apple/Tests/TuvimaCoreTests/TVChatPanelTests.swift", "Tuvima ID to chat", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); the chat sign-in code screen names it (watch-together-v5 D38)."),
        new("clients/apple/Tests/TuvimaCoreTests/WatchTogetherChatFakes.swift", "Chat goes through Tuvima", "Tuvima is the company that runs chat for self-hosted apps; the first-use offer line is fixed by Locked specs watch-together-v3 D15 and v5 D34."),
        new("clients/tv-web/player.js", "Tuvima ID, no plan", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); this is a code comment or test name, not words a person reads."),
        new("clients/tv-web/watch-together-chat.js", "through Tuvima", "Tuvima is the company that runs chat for self-hosted apps; the first-use offer line is fixed by Locked specs watch-together-v3 D15 and v5 D34."),
        new("clients/tv-web/watch-together-chat.js", "Tuvima ID could not be asked", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); this is a code comment or test name, not words a person reads."),
        new("clients/tv-web/watch-together-chat.js", "Tuvima ID to chat", "Tuvima ID is the name of the separate Tuvima sign-in service (its own product, not this app); the chat sign-in code screen names it (watch-together-v5 D38)."),
    ];

    [Fact]
    public void UserFacingStrings_DoNotNameTheAppTuvima()
    {
        var root = FindRepoRoot();
        var violations = new List<string>();

        foreach (var (relativePath, lines) in ScannedFiles(root))
        {
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (!AppNamePattern().IsMatch(line) || IsAllowed(relativePath, line))
                {
                    continue;
                }

                violations.Add($"{relativePath}:{index + 1}: {line.Trim()}");
            }
        }

        Assert.True(
            violations.Count == 0,
            "These strings call the app \"Tuvima\". The app is called Library; use \"Library\", or add the line to the "
            + "allowlist with a reason when it is the company, the brand or a technical name:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void EveryAllowedUse_StillExists()
    {
        var root = FindRepoRoot();
        var files = ScannedFiles(root).ToList();

        var stale = Allowed
            .Where(allowed => !files.Any(file => file.RelativePath.StartsWith(allowed.Path, StringComparison.Ordinal)
                && file.Lines.Any(line => line.Contains(allowed.LineContains, StringComparison.Ordinal))))
            .Select(allowed => $"{allowed.Path}: {allowed.LineContains}")
            .ToList();

        Assert.True(stale.Count == 0, "Remove these allowlist entries; the text they allow is gone:\n" + string.Join('\n', stale));
    }

    private static bool IsAllowed(string relativePath, string line) =>
        Allowed.Any(allowed => relativePath.StartsWith(allowed.Path, StringComparison.Ordinal)
            && line.Contains(allowed.LineContains, StringComparison.Ordinal));

    private static IEnumerable<(string RelativePath, string[] Lines)> ScannedFiles(string root)
    {
        foreach (var scannedRoot in ScannedRoots)
        {
            var directory = Path.Combine(root, scannedRoot.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relativePath = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                var fileName = Path.GetFileName(path);
                var isRokuManifest = fileName == "manifest" && relativePath.StartsWith("clients/roku/", StringComparison.Ordinal);
                if ((!ScannedExtensions.Contains(Path.GetExtension(path)) && !isRokuManifest)
                    || SkippedFolders.Any(folder => ("/" + relativePath).Contains(folder, StringComparison.Ordinal)))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                if (!text.Contains("Tuvima", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return (relativePath, WithoutComments(text, Path.GetExtension(path), isRokuManifest));
            }
        }
    }

    /// <summary>Blanks out comments, keeping line numbers, so only code, markup and strings are checked.</summary>
    private static string[] WithoutComments(string text, string extension, bool isRokuManifest)
    {
        var withoutBlocks = BlockCommentPattern().Replace(text, match => new string('\n', match.Value.Count(character => character == '\n')));
        var lineComment = extension is ".brs" || isRokuManifest ? "'" : "//";
        return withoutBlocks
            .Split('\n')
            .Select(line => line.TrimStart().StartsWith(lineComment, StringComparison.Ordinal) ? string.Empty : line.TrimEnd('\r'))
            .ToArray();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }

    /// <summary>"Tuvima" as a word: not part of an identifier (TuvimaClient), a namespace (Tuvima.Library), a path or a URL.</summary>
    [GeneratedRegex(@"(?<![\w./\\-])Tuvima(?![\w/\\]|\.\w)")]
    private static partial Regex AppNamePattern();

    [GeneratedRegex(@"/\*.*?\*/|@\*.*?\*@|<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex BlockCommentPattern();

    private sealed record AllowedUse(string Path, string LineContains, string Reason);
}
