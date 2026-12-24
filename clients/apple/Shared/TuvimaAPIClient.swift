import Foundation
import Network

public actor TuvimaAPIClient {
    public nonisolated let origin: URL
    private let clientID: String
    private let clientName: String
    private let clientVersion: String
    private let deviceName: String
    private let capabilities: [String: Any]
    private let store: any TokenStoring
    private let session: URLSession
    private var discovery: Discovery?
    private var token: ClientToken?
    /// Counts profile changes and sign-outs, so background work bound to a profile can tell a switch (even a switch back).
    private var profileEpoch = 0
    /// The refresh being sent now, if any; every other caller that needs a fresh token waits for it.
    private var refreshTask: Task<ClientToken, Error>?
    /// Profile switches pending or done, so a refresh refused because of one is not taken for a revocation.
    private var switches = SwitchTracker()
    /// Called after the Engine refused to refresh this device's sign-in and the tokens were cleared; the app then clears
    /// its offline data and returns to pairing.
    private let onSessionRevoked: (@Sendable () -> Void)?

    /// The app id every Engine registers for phones and tablets (the Android phone app uses it too). The Engine refuses
    /// to pair an id it does not know.
    public static let phoneClientID = "tuvima-mobile"
    /// The app id every Engine registers for televisions (the Android TV app uses it too), and the device class it pairs
    /// with.
    public static let televisionClientID = "tuvima-tv"
    public static let televisionDeviceClass = "television"
    private let deviceClass: String

    public init(
        serverAddress: String,
        clientID: String = TuvimaAPIClient.phoneClientID,
        clientName: String = "Library for iOS",
        clientVersion: String,
        deviceName: String,
        deviceClass: String = "mobile",
        store: any TokenStoring = KeychainTokenStore(),
        session: URLSession? = nil,
        onSessionRevoked: (@Sendable () -> Void)? = nil
    ) throws {
        guard var components = URLComponents(string: serverAddress.contains("://") ? serverAddress : "https://\(serverAddress)"),
              let host = components.host else { throw TuvimaClientError.invalidServer }
        components.path = ""
        components.query = nil
        components.fragment = nil
        guard let origin = components.url else { throw TuvimaClientError.invalidServer }
        if origin.scheme != "https" && !Self.isLocalHost(host) { throw TuvimaClientError.insecureRemoteServer }
        self.origin = origin
        self.clientID = clientID
        self.clientName = clientName
        self.clientVersion = clientVersion
        self.deviceName = deviceName
        self.deviceClass = deviceClass
        self.store = store
        self.onSessionRevoked = onSessionRevoked
        self.token = store.load(for: origin)
        self.capabilities = [
            "schema_version": 1,
            "containers": ["mp4", "m4a", "mp3", "mov", "mpegts"],
            "video_codecs": ["h264", "hevc"],
            "audio_codecs": ["aac", "mp3", "alac", "flac", "ac3", "eac3"],
            "subtitle_formats": ["webvtt", "vtt"],
            "protocols": ["https", "http-range", "hls"],
            "max_width": 3840,
            "max_height": 2160,
            "max_audio_channels": 8,
            "supports_hdr": true,
            "supports_playback_speed": true,
            // A television keeps nothing for offline viewing.
            "supports_offline_downloads": deviceClass != Self.televisionDeviceClass,
        ]
        let configuration = URLSessionConfiguration.default
        configuration.waitsForConnectivity = true
        configuration.timeoutIntervalForRequest = 30
        self.session = session ?? URLSession(configuration: configuration)
    }

    public var isPaired: Bool { token != nil }

    public func discoverServer() async throws -> Discovery {
        let value: Discovery = try await get("/.well-known/tuvima", authenticated: false)
        guard value.supportedAPIVersions.contains("1") else { throw TuvimaClientError.unsupportedAPI }
        discovery = value
        return value
    }

    public func beginPairing(scopes: String) async throws -> PairingSession {
        let endpoints = try await endpoints()
        return try await post(endpoints.deviceAuthorizationEndpoint, json: [
            "client_id": clientID,
            "client_name": clientName,
            "client_version": clientVersion,
            "device_name": deviceName,
            "device_class": deviceClass,
            "scope": scopes,
            "request_playlist_editing": deviceClass == "mobile",
            "capabilities": capabilities,
        ], authenticated: false)
    }

    public func pollPairing(_ pairing: PairingSession) async throws -> PairingPoll {
        let endpoints = try await endpoints()
        do {
            let response: TokenResponse = try await post(endpoints.tokenEndpoint, json: [
                "grant_type": "urn:ietf:params:oauth:grant-type:device_code",
                "client_id": clientID,
                "device_code": pairing.deviceCode,
            ], authenticated: false)
            return .authorized(try accept(response))
        } catch TuvimaClientError.http(_, let body) {
            let error = try? JSONDecoder().decode(OAuthError.self, from: Data(body.utf8))
            if error?.error == "authorization_pending" || error?.error == "slow_down" {
                return .pending(interval: error?.interval ?? pairing.interval)
            }
            return .failed(code: error?.error ?? "request_failed", description: error?.errorDescription)
        }
    }

    public func home() async throws -> DisplayPage { try await get("/api/v1/display/home") }

    public func continuePage(lane: String) async throws -> DisplayPage {
        try await get("/api/v1/display/continue?lane=\(lane)")
    }

    public func browse(lane: String, mediaType: String? = nil) async throws -> DisplayPage {
        var components = URLComponents()
        components.queryItems = [URLQueryItem(name: "lane", value: lane)]
        if let mediaType { components.queryItems?.append(URLQueryItem(name: "mediaType", value: mediaType)) }
        return try await get("/api/v1/display/browse?\(components.percentEncodedQuery ?? "")")
    }

    public func search(query: String) async throws -> SearchResponse {
        var components = URLComponents()
        components.queryItems = [URLQueryItem(name: "q", value: query)]
        return try await get("/api/v1/display/search?\(components.percentEncodedQuery ?? "")")
    }

    public func details(entityType: String, id: UUID) async throws -> DetailPage {
        try await get(ClientRoutes.details(entityType: entityType, id: id))
    }

    // MARK: App screens (Home, Libraries, View, Collections, profiles)

    /// The Home shelves without the full catalogue, which a phone does not need.
    public func homeShelves(limit: Int? = nil) async throws -> DisplayPage { try await get(ClientRoutes.home(limit: limit)) }

    /// The next page of one Home row that came back with `hasMore` (spec tv-speed-and-remote-navigation D7).
    public func homeShelfPage(_ key: String, offset: Int, limit: Int = TVRowPaging.pageSize) async throws -> DisplayShelfPage {
        try await get(ClientRoutes.homeShelfPage(key, offset: offset, limit: limit))
    }

    /// Continue across every lane, most recent first.
    public func continueAll(limit: Int = 24) async throws -> DisplayPage {
        try await get(ClientRoutes.continueAll(limit: limit))
    }

    /// The cards of one group or collection; they carry the asset ids that a collection item list does not.
    public func groupCards(collectionID: UUID) async throws -> DisplayPage {
        try await get(ClientRoutes.group(collectionID))
    }

    /// One page of a library lane with the Dashboard's sort and filters applied by the Engine.
    public func browsePage(_ query: BrowseQuery) async throws -> BrowsePage {
        let response: BrowseResponse = try await get(ClientRoutes.browse(query))
        return response.page
    }

    /// The newest-first photo and video timeline. Throws `photoAccessDenied` when photos were not allowed.
    public func viewTimeline(cursor: String? = nil, limit: Int = 100) async throws -> ViewTimelinePage {
        try await getPhoto(ClientRoutes.viewTimeline(cursor: cursor, limit: limit))
    }

    public func viewGalleries() async throws -> ViewGalleries { try await getPhoto(ClientRoutes.viewGalleries) }

    public func viewGalleryItems(galleryID: UUID, cursor: String? = nil, limit: Int = 100) async throws -> ViewItemPage {
        try await getPhoto(ClientRoutes.viewGalleryItems(galleryID, cursor: cursor, limit: limit))
    }

    public func viewItem(id: UUID) async throws -> ViewItem { try await getPhoto(ClientRoutes.viewItem(id)) }

    /// A Collections catalogue page, the same list the Dashboard shows.
    public func collections(cursor: String? = nil, limit: Int = 24) async throws -> PagedList<CollectionEntry> {
        try await get(ClientRoutes.collections(cursor: cursor, limit: limit), keys: .convertFromSnakeCase)
    }

    public func collectionItems(id: UUID, cursor: String? = nil, limit: Int = 24) async throws -> PagedList<CollectionItem> {
        try await get(ClientRoutes.collectionItems(id, cursor: cursor, limit: limit), keys: .convertFromSnakeCase)
    }

    /// A Universe by Wikidata QID, with its member shelves.
    public func universe(qid: String) async throws -> UniverseDetail {
        guard let path = ClientRoutes.universe(qid) else { throw TuvimaClientError.invalidIdentifier }
        return try await get(path, keys: .convertFromSnakeCase)
    }

    /// Bytes of an artwork or photo path (relative to the server), fetched with the device's own credentials.
    public func fetchData(path: String) async throws -> Data {
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "GET"
        return try await sendRaw(request, authenticated: true)
    }

    /// Like `fetchData` for photo routes: a 403 becomes `photoAccessDenied`.
    public func fetchPhotoData(path: String) async throws -> Data {
        do { return try await fetchData(path: path) }
        catch let error as TuvimaClientError { throw Self.photoError(error) }
    }

    /// The people this paired app may switch to.
    public func deviceProfiles() async throws -> [DeviceProfile] {
        let response: DeviceProfilesResponse = try await get(ClientRoutes.deviceProfiles, keys: .convertFromSnakeCase)
        return response.profiles
    }

    /// Switches this app to another person without re-pairing. On success the client holds and stores the new
    /// tokens; each refusal (PIN needed 428, not allowed 403, already active 409, locked 429) is a typed result.
    public func switchProfile(profileID: UUID, pin: String? = nil) async -> SwitchProfileResult {
        var body: [String: Any] = ["profile_id": profileID.uuidString.lowercased()]
        if let pin, !pin.isEmpty { body["pin"] = pin }
        // While the switch is pending, a refused refresh is never taken for a revocation (see `SwitchTracker`).
        switches.begin()
        defer { switches.finish() }
        do {
            let response: TokenResponse = try await post(ClientRoutes.switchProfile, json: body)
            // Nothing is stored when the device was signed out while the switch was in flight.
            guard token != nil else {
                return .failed(
                    statusCode: 0,
                    code: "signed_out",
                    message: "This device was signed out while the profile was being switched."
                )
            }
            return .switched(try accept(response))
        } catch TuvimaClientError.http(let status, let text) {
            let error = try? JSONDecoder().decode(OAuthError.self, from: Data(text.utf8))
            return classifySwitchFailure(statusCode: status, code: error?.error, description: error?.errorDescription)
        } catch {
            return .failed(statusCode: 0, code: "request_failed", message: error.localizedDescription)
        }
    }

    /// The paired device's current token, for screens that show its scopes or profile.
    public var currentToken: ClientToken? { token }

    /// True when the device was given the photo scopes at pairing.
    public var hasPhotoAccess: Bool { token.map { PhotoScopes.grantedIn($0.scope) } ?? false }

    /// Removes this device on the server (all its tokens stop working at once). Call `signOut()` afterwards.
    public func revokeCurrentDevice() async throws {
        guard let deviceID = token?.deviceID else { throw TuvimaClientError.notPaired }
        var request = URLRequest(url: try resolve(ClientRoutes.revokeDevice(deviceID)))
        request.httpMethod = "DELETE"
        _ = try await sendRaw(request, authenticated: true)
    }

    public func playbackManifest(assetID: UUID, connectionPath: String = "local") async throws -> PlaybackManifest {
        try await get("/api/v1/playback/\(assetID.uuidString)/manifest?connectionPath=\(connectionPath)")
    }

    public func albumRadio(_ id: UUID) async throws -> [PlaybackQueueEntry] {
        struct Song: Decodable {
            let asset_id: UUID?
            let work_id: UUID
            let title: String
            let artist: String
            let album: String?
        }
        struct Batch: Decodable { let items: [Song] }
        let batch: Batch = try await post("/api/v1/music/radio", json: ["kind": "album", "id": id.uuidString])
        return batch.items.compactMap { song in
            guard let asset = song.asset_id else { return nil }
            return PlaybackQueueEntry(assetID: asset, title: song.title, subtitle: song.artist, artworkPath: nil,
                                      kind: .music, durationSeconds: nil, workID: song.work_id,
                                      artist: song.artist, album: song.album)
        }
    }

    public func requestOfflineVariant(assetID: UUID, profileKey: String = OfflineLogic.qualityMobile) async throws {
        let _: EncodeJobResponse = try await post(
            ClientRoutes.encodeJob(assetID),
            json: ["profileKey": profileKey]
        )
    }

    // MARK: Find another: lyrics and subtitle results (Find another on TV, WP7)

    /// Whether a lyrics or subtitle source is switched on for this item, from settings alone. Ask before showing the
    /// "Find subtitles…" row; nothing is searched.
    public func textTrackSources(assetID: UUID, kind: TextTrackKind) async throws -> TextTrackSourcesResponse {
        try await get(ClientRoutes.textTrackSources(assetID: assetID, kind: kind), keys: .convertFromSnakeCase)
    }

    /// The results the switched-on sources offer for this item, asked live. For subtitles pass the language to search.
    public func textTrackAlternatives(
        assetID: UUID,
        kind: TextTrackKind,
        language: String? = nil
    ) async throws -> TextTrackAlternativesResponse {
        try await get(
            ClientRoutes.textTrackAlternatives(assetID: assetID, kind: kind, language: language),
            keys: .convertFromSnakeCase
        )
    }

    /// Reads one result on request (a subtitle row other than the best match). Nothing is saved.
    public func previewTextTrackAlternative(
        assetID: UUID,
        kind: TextTrackKind,
        provider: String,
        sourceID: String,
        language: String? = nil
    ) async throws -> TextTrackAlternativePreviewResponse {
        try await get(
            ClientRoutes.textTrackPreview(assetID: assetID, kind: kind, provider: provider, sourceID: sourceID, language: language),
            keys: .convertFromSnakeCase
        )
    }

    /// Uses one result. The choice is Library-wide; the Engine answers `Updated` on success and refuses with a message.
    public func chooseTextTrackAlternative(
        assetID: UUID,
        _ request: ChooseTextTrackAlternativeRequest
    ) async throws -> TextTrackChoiceResponse {
        try await post(
            ClientRoutes.textTrackChoose(assetID: assetID),
            json: request.jsonObject,
            keys: .convertFromSnakeCase
        )
    }

    /// A film's smaller copies and where each stands, for the Download sheet (`GET /films/{workId}/versions`).
    public func filmVersions(workID: UUID) async throws -> FilmVersions {
        try await get(ClientRoutes.filmVersions(workID), keys: .convertFromSnakeCase)
    }

    // MARK: Offline downloads: the device download list, next episodes and offline progress replay

    /// What the Engine believes this device stores. A variant missing from it has expired on the Engine.
    public func deviceDownloads() async throws -> [ServerDownloadEntry] {
        let response: DeviceDownloadsResponse = try await get(ClientRoutes.deviceDownloads, keys: .convertFromSnakeCase)
        return response.downloads.map { $0.entry }
    }

    /// Tells the Engine this device now stores a variant. Returns the HTTP status; 204 is success.
    public func reportDownloadStored(assetID: UUID, variantID: UUID, storedBytes: Int64, storedAt: Date) async throws -> Int {
        var request = URLRequest(url: try resolve(ClientRoutes.deviceDownloads))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "asset_id": assetID.uuidString.lowercased(),
            "variant_id": variantID.uuidString.lowercased(),
            "stored_bytes": storedBytes,
            "stored_at": OfflineLogic.formatIsoUtc(storedAt),
        ] as [String: Any])
        return try await sendForStatus(request).status
    }

    /// Tells the Engine this device no longer stores a variant. Returns the HTTP status; 204 is success.
    public func reportDownloadDeleted(variantID: UUID) async throws -> Int {
        var request = URLRequest(url: try resolve(ClientRoutes.deviceDownload(variantID)))
        request.httpMethod = "DELETE"
        return try await sendForStatus(request).status
    }

    /// Tells the Engine this device keeps a photo (its 2048 px preview). Returns the HTTP status; 204 is success, 404
    /// means the photo is gone or this person cannot see it, 403 that the token has no photo access, 409 a full list.
    public func reportPhotoStored(itemID: UUID, storedBytes: Int64, storedAt: Date) async throws -> Int {
        var request = URLRequest(url: try resolve(ClientRoutes.deviceDownloads))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "kind": OfflineKind.photo.rawValue,
            "photo_item_id": itemID.uuidString.lowercased(),
            "stored_bytes": storedBytes,
            "stored_at": OfflineLogic.formatIsoUtc(storedAt),
        ] as [String: Any])
        return try await sendForStatus(request).status
    }

    /// Tells the Engine this device no longer keeps a photo. Returns the HTTP status; 204 is success, 404 = not listed.
    public func reportPhotoDeleted(itemID: UUID) async throws -> Int {
        var request = URLRequest(url: try resolve(ClientRoutes.devicePhotoDownload(itemID)))
        request.httpMethod = "DELETE"
        return try await sendForStatus(request).status
    }

    /// The owned episodes that follow `afterAssetID` in the show's watch order.
    public func nextEpisodes(showID: UUID, afterAssetID: UUID, count: Int = 3) async throws -> NextEpisodesResponse {
        try await get(
            ClientRoutes.nextEpisodes(showID: showID, afterAssetID: afterAssetID, count: count),
            keys: .convertFromSnakeCase
        )
    }

    /// The Engine's progress for an asset, or nil when it has none (HTTP 404).
    public func serverProgress(assetID: UUID) async throws -> ServerProgress? {
        var request = URLRequest(url: try resolve(ClientRoutes.progress(assetID)))
        request.httpMethod = "GET"
        let answer = try await sendForStatus(request)
        if answer.status == 404 { return nil }
        guard (200...299).contains(answer.status) else {
            throw TuvimaClientError.http(answer.status, String(decoding: answer.data, as: UTF8.self))
        }
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(ServerProgressWire.self, from: answer.data).progress
    }

    /// Replays progress recorded offline (`offline: true` with `client_timestamp`). The Engine keeps the later of its
    /// own record and this one and answers 200 with the state that stands; `OfflineLogic.isServerWon` tells which.
    public func replayOfflineProgress(_ entry: OfflineProgressEntry, expectedRevision: Int64) async throws -> ServerProgress {
        let recordedAt = OfflineLogic.formatIsoUtc(entry.recordedAt)
        var extended: [String: String] = [
            "position_seconds": OfflineLogic.formatSeconds(entry.positionSeconds),
            "playback_state": "paused",
            "player_client": clientID,
            "updated_at": recordedAt,
        ]
        if let duration = entry.durationSeconds { extended["duration_seconds"] = OfflineLogic.formatSeconds(duration) }
        var request = URLRequest(url: try resolve(ClientRoutes.progress(entry.assetId)))
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "progress_pct": entry.progressPct,
            "expected_revision": expectedRevision,
            "offline": true,
            "client_timestamp": recordedAt,
            "extended_properties": extended,
        ] as [String: Any])
        let wire: ServerProgressWire = try await send(request, authenticated: true, keys: .convertFromSnakeCase)
        return wire.progress
    }

    /// The device's own sign-in profile, or nil before pairing. Offline records are kept per person.
    public var currentProfileID: UUID? { token?.profileID }

    /// The signed-in profile plus a change counter; background work binds to this (see `SyncGuard`) and compares it later.
    public var profileBinding: ProfileBinding? {
        token.map { ProfileBinding(profileID: $0.profileID, epoch: profileEpoch) }
    }

    /// Refuses to go on when the calling work is bound (see `ProfileScope`) to a profile that is no longer signed in.
    private func requireBoundProfile() throws {
        guard let bound = ProfileScope.bound else { return }
        if profileBinding != bound { throw TuvimaClientError.profileChanged }
    }

    /// Sends an authenticated request and returns the status and body without treating a non-2xx answer as an error,
    /// so a caller can read 204, 404 and 409 for what they mean.
    private func sendForStatus(_ original: URLRequest) async throws -> (status: Int, data: Data) {
        var request = original
        guard let url = request.url, Self.isOwnServer(url, origin: origin) else { throw TuvimaClientError.invalidServer }
        let used = try await accessToken()
        request.setValue("Bearer \(used)", forHTTPHeaderField: "Authorization")
        var (data, response) = try await exchange(request)
        if (response as? HTTPURLResponse)?.statusCode == 401 {
            request.setValue(
                "Bearer \(try await accessToken(forceRefresh: true, rejecting: used))",
                forHTTPHeaderField: "Authorization"
            )
            (data, response) = try await exchange(request)
        }
        return ((response as? HTTPURLResponse)?.statusCode ?? 0, data)
    }

    public func playerQueue() async throws -> [PlayerQueueItem] {
        let state: PlayerState = try await get("/api/v1/player/state")
        return state.queue.filter {
            $0.mediaType.caseInsensitiveCompare("Music") == .orderedSame ||
                $0.mediaType.caseInsensitiveCompare("Audiobooks") == .orderedSame
        }
    }

    public func authorizedRequest(path: String) async throws -> URLRequest {
        var request = URLRequest(url: try resolve(path))
        // An address on another host (a picture or stream the server only points at) is asked for without the sign-in.
        if let url = request.url, Self.isOwnServer(url, origin: origin) {
            request.setValue("Bearer \(try await accessToken())", forHTTPHeaderField: "Authorization")
        }
        return request
    }

    public func absoluteURL(path: String) throws -> URL { try resolve(path) }

    public func heartbeat(assetID: UUID, isPlaying: Bool, position: Double, duration: Double?, rate: Double) async throws {
        var body: [String: Any] = [
            "assetId": assetID.uuidString,
            "isPlaying": isPlaying,
            "positionSeconds": position,
            "playbackRate": rate,
        ]
        if let duration { body["durationSeconds"] = duration }
        let _: IgnoredResponse = try await post("/api/v1/player/heartbeat", json: body)
    }

    public func signOut() {
        token = nil
        profileEpoch += 1
        store.clear(for: origin)
    }

    /// `rejected` is the access token a request just used and the Engine refused with 401: when the current token is no
    /// longer that one (another call already refreshed, or the profile was switched), it is used as is and nothing is sent.
    func accessToken(forceRefresh: Bool = false, rejecting rejected: String? = nil) async throws -> String {
        try requireBoundProfile()
        guard let current = token else { throw TuvimaClientError.notPaired }
        if let rejected, current.accessToken != rejected { return current.accessToken }
        if !forceRefresh && !current.expiresSoon { return current.accessToken }
        return try await refreshedToken(replacing: current).accessToken
    }

    /// One refresh at a time. Refresh tokens rotate, so a second concurrent use of the same refresh token looks like a
    /// replay to the Engine, which then revokes the whole token family. A caller that arrives while a refresh is in
    /// flight waits for it instead of sending its own. (A caller whose request was refused with a token that has since been
    /// replaced never gets here: `accessToken(rejecting:)` returns the newer token first.)
    private func refreshedToken(replacing current: ClientToken) async throws -> ClientToken {
        if let inFlight = refreshTask {
            let joined = try await inFlight.value
            try requireBoundProfile()
            return joined
        }
        let before = profileBinding
        let generation = switches.generation
        // Unstructured on purpose: a refresh that has been sent must finish and be stored even if its caller is cancelled.
        let task = Task<ClientToken, Error> {
            try await self.performRefresh(current, before: before, switchGeneration: generation)
        }
        refreshTask = task
        defer { refreshTask = nil }
        return try await task.value
    }

    private func performRefresh(
        _ current: ClientToken,
        before: ProfileBinding?,
        switchGeneration: Int
    ) async throws -> ClientToken {
        let endpoints = try await endpoints()
        let response: TokenResponse
        do {
            response = try await post(endpoints.tokenEndpoint, json: [
                "grant_type": "refresh_token",
                "client_id": clientID,
                "refresh_token": current.refreshToken,
            ], authenticated: false)
        } catch TuvimaClientError.http(let status, let body) {
            let code = (try? JSONDecoder().decode(OAuthError.self, from: Data(body.utf8)))?.error
            if SessionLogic.classifyRefreshFailure(statusCode: status, errorCode: code) == .revoked {
                // The device was revoked or its grant changed: drop the sign-in and tell the app, which clears the offline
                // data. Not when a profile switch is pending or happened since this attempt began (the Engine's switch
                // revokes the old tokens, so the refusal is expected and transient: the next refresh uses the new
                // profile's token), and only when this is still the sign-in that was refused.
                if switches.mayTreatRefusalAsRevoked(capturedGeneration: switchGeneration),
                   token?.refreshToken == current.refreshToken {
                    signOut()
                    onSessionRevoked?()
                    throw TuvimaClientError.sessionRevoked
                }
            }
            throw TuvimaClientError.http(status, body)
        }
        // The actor can run other calls while the answer was awaited: never store a refresh for a profile that was left.
        guard profileBinding == before else { throw TuvimaClientError.profileChanged }
        return try accept(response)
    }

    private func accept(_ response: TokenResponse) throws -> ClientToken {
        let value = ClientToken(
            accessToken: response.accessToken,
            refreshToken: response.refreshToken,
            expiresAt: Date().addingTimeInterval(response.expiresIn),
            scope: response.scope,
            deviceID: response.deviceID,
            profileID: response.profileID
        )
        if token?.profileID != value.profileID { profileEpoch += 1 }
        token = value
        try store.save(value, for: origin)
        return value
    }

    func endpoints() async throws -> Discovery {
        if let discovery { return discovery }
        return try await discoverServer()
    }

    func get<T: Decodable>(
        _ path: String,
        authenticated: Bool = true,
        keys: JSONDecoder.KeyDecodingStrategy = .useDefaultKeys
    ) async throws -> T {
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "GET"
        return try await send(request, authenticated: authenticated, keys: keys)
    }

    /// A GET on a photo route (snake_case): a 403 becomes `photoAccessDenied` so a screen can explain it.
    func getPhoto<T: Decodable>(_ path: String) async throws -> T {
        do { return try await get(path, keys: .convertFromSnakeCase) }
        catch let error as TuvimaClientError { throw Self.photoError(error) }
    }

    private static func photoError(_ error: TuvimaClientError) -> TuvimaClientError {
        if case .http(let status, _) = error, status == 403 { return .photoAccessDenied }
        return error
    }

    func post<T: Decodable>(
        _ path: String,
        json: [String: Any],
        authenticated: Bool = true,
        keys: JSONDecoder.KeyDecodingStrategy = .useDefaultKeys
    ) async throws -> T {
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: json)
        return try await send(request, authenticated: authenticated, keys: keys)
    }

    func send<T: Decodable>(
        _ original: URLRequest,
        authenticated: Bool,
        keys: JSONDecoder.KeyDecodingStrategy = .useDefaultKeys
    ) async throws -> T {
        let data = try await sendRaw(original, authenticated: authenticated)
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = keys
        return try decoder.decode(T.self, from: data)
    }

    func sendRaw(_ original: URLRequest, authenticated: Bool) async throws -> Data {
        var request = original
        var used: String?
        // The sign-in, and anything the app sends (a code, a refresh token, progress), goes only to the person's own
        // server. Another host may be read from, with nothing attached.
        let ownServer = request.url.map { Self.isOwnServer($0, origin: origin) } ?? false
        if !ownServer {
            guard (request.httpMethod ?? "GET") == "GET" else { throw TuvimaClientError.invalidServer }
            request.setValue(nil, forHTTPHeaderField: "Authorization")
        }
        let authenticated = authenticated && ownServer
        if authenticated {
            let bearer = try await accessToken()
            used = bearer
            request.setValue("Bearer \(bearer)", forHTTPHeaderField: "Authorization")
        }
        var (data, response) = try await exchange(request)
        if authenticated, (response as? HTTPURLResponse)?.statusCode == 401 {
            request.setValue(
                "Bearer \(try await accessToken(forceRefresh: true, rejecting: used))",
                forHTTPHeaderField: "Authorization"
            )
            (data, response) = try await exchange(request)
        }
        guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode) else {
            throw TuvimaClientError.http((response as? HTTPURLResponse)?.statusCode ?? 0, String(decoding: data, as: UTF8.self))
        }
        return data
    }

    func resolve(_ path: String) throws -> URL {
        if let absolute = URL(string: path), absolute.scheme != nil { return absolute }
        guard let resolved = URL(string: path, relativeTo: origin)?.absoluteURL else { throw TuvimaClientError.invalidServer }
        return resolved
    }

    /// Every request goes through here, so a redirect to another host never carries the sign-in.
    private func exchange(_ request: URLRequest) async throws -> (Data, URLResponse) {
        try await session.data(for: request, delegate: SignInRedirectGuard(origin: origin))
    }

    /// Whether `url` is the person's own server: the same scheme, host and port as the address they connected to.
    public static func isOwnServer(_ url: URL, origin: URL) -> Bool {
        func port(_ value: URL) -> Int { value.port ?? (value.scheme?.lowercased() == "http" ? 80 : 443) }
        return url.scheme?.lowercased() == origin.scheme?.lowercased()
            && url.host?.lowercased() == origin.host?.lowercased() && port(url) == port(origin)
    }

    /// A host that may be reached without encryption: this device, a `.local` name, or a home-network IPv4 address
    /// (10.x, 172.16 to 172.31, 192.168.x) written as four plain numbers. A name that merely starts with those digits
    /// is an ordinary internet name.
    static func isLocalHost(_ host: String) -> Bool {
        let name = host.lowercased()
        if name == "localhost" || name.hasSuffix(".local") { return true }
        let parts = name.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4 else { return false }
        let octets = parts.compactMap { part -> Int? in
            // A leading zero would be read as octal by the network, giving a different address from the one shown.
            guard !part.isEmpty, part.allSatisfy({ $0.isASCII && $0.isNumber }), part.count == 1 || part.first != "0",
                  let value = Int(part), value <= 255 else { return nil }
            return value
        }
        guard octets.count == 4 else { return false }
        return octets[0] == 10 || (octets[0] == 192 && octets[1] == 168)
            || (octets[0] == 172 && (16...31).contains(octets[1]))
    }
}

/// Drops the sign-in from a redirect that leaves the person's own server.
private final class SignInRedirectGuard: NSObject, URLSessionTaskDelegate {
    private let origin: URL

    init(origin: URL) { self.origin = origin }

    func urlSession(
        _ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void
    ) {
        var next = request
        if let url = next.url, TuvimaAPIClient.isOwnServer(url, origin: origin) {
            completionHandler(next)
        } else {
            next.setValue(nil, forHTTPHeaderField: "Authorization")
            // Only a read may follow: nothing the app was sending goes to another host.
            completionHandler((next.httpMethod ?? "GET") == "GET" ? next : nil)
        }
    }
}

private struct EncodeJobResponse: Decodable { let id: UUID }
private struct IgnoredResponse: Decodable {}
