package com.tuvima.library.core

import android.util.Log
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URLEncoder
import java.net.URL
import java.nio.charset.StandardCharsets
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import kotlin.concurrent.thread
import kotlin.coroutines.resume

class TuvimaClient(
    serverAddress: String,
    private val clientId: String,
    private val clientName: String,
    private val clientVersion: String,
    private val deviceName: String,
    private val deviceClass: String,
    private val capabilities: ClientCapabilities,
    private val tokenStore: SecureTokenStore,
    private val addressStore: ServerAddressStore = ServerAddressStore.None,
) {
    /**
     * The home address: what the person typed at pairing. It is the server's stable identity (saved sign-in tokens are keyed
     * to it), so it never changes when the app moves to the outside address and back.
     */
    val serverOrigin: String = ServerOrigins.normalize(serverAddress)
    private val addresses = ServerAddresses(serverOrigin, addressStore.loadOutside(serverOrigin))
    private val addressMutex = Mutex()

    @Volatile
    private var lastFruitlessRecheckMs = 0L

    /** The address requests use right now: the home address while it answers, otherwise the outside address. */
    val currentOrigin: String get() = addresses.current

    /** The address the server announced for use away from home, or null when it announced none. */
    val outsideOrigin: String? get() = addresses.outside

    private val refreshMutex = Mutex()
    private val session = SessionHolder(tokenStore.load()?.takeIf { it.first == serverOrigin }?.second)

    /**
     * Called (on a background thread) after the Engine refused to refresh this device's sign-in and the tokens were cleared.
     * The app clears its per-profile offline data and returns to pairing.
     */
    @Volatile
    var onSessionRevoked: (() -> Unit)? = null
    private var discovery: Discovery? = null

    suspend fun discover(): Discovery {
        // Settle on the address that answers first, so this and every later request go to it.
        refreshServerAddress()
        val json = requestJson("GET", DISCOVERY_PATH, authenticated = false)
        // Pairing and app start are the only places the outside address is learned. While nobody is signed in (pairing) the
        // answer is authoritative, so re-pairing picks up a removed outside address; once paired, an answer can only replace
        // it with a new valid address, never clear it.
        rememberOutside(json.optionalString("outside_address"), clearWhenNone = !isPaired())
        val value = Discovery(
            serverName = json.optString("server_name", "Library"),
            apiBaseUrl = json.getString("api_base_url"),
            deviceAuthorizationEndpoint = json.getString("device_authorization_endpoint"),
            tokenEndpoint = json.getString("token_endpoint"),
            verificationUri = json.getString("verification_uri"),
            supportedApiVersions = json.optJSONArray("supported_api_versions")?.strings().orEmpty(),
            capabilities = json.optJSONArray("capabilities")?.strings().orEmpty().toSet(),
            outsideAddress = addresses.outside,
        )
        require("1" in value.supportedApiVersions) { "This server does not advertise API v1." }
        discovery = value
        return value
    }

    /**
     * Checks which of the two addresses answers and switches to it: home first (a short check), then the outside address.
     * Call it on app start, when the phone's network changes, and after a connection failure. A request already running
     * keeps the address it started with; the new address applies to the next one. Returns true when the address changed.
     */
    suspend fun refreshServerAddress(): Boolean = addressMutex.withLock {
        val before = addresses.current
        val chosen = ServerAddressSelector.choose(addresses.home, addresses.outside, before, ::isReachable)
        addresses.select(chosen)
        addresses.current != before
    }

    /**
     * A URL for [url] on the address in use right now. Media3 data sources, download workers and image loaders call it for
     * every request, so a URL built while the other address was in use (a playlist, a queued item, a saved artwork link)
     * still reaches the server.
     */
    fun resolveUrl(url: String): String = addresses.rebase(url)

    private fun rememberOutside(announced: String?, clearWhenNone: Boolean) {
        if (addresses.updateOutside(announced, clearWhenNone)) addressStore.saveOutside(serverOrigin, addresses.outside)
    }

    /**
     * A bearer token for a request to [url], or null when [url] is not on the home or outside address. Players ask per
     * request, so a playlist, a redirect or a subtitle link that names another host never receives the device's token.
     */
    suspend fun streamBearerTokenFor(url: String): String? = if (addresses.owns(url)) authenticatedToken() else null

    /**
     * After a connection failure on [failedOrigin]: when an outside address is known and another request has not already
     * moved on, checks the addresses once. Returns true when the address in use is now a different one.
     */
    private suspend fun switchAfterFailure(failedOrigin: String): Boolean {
        if (addresses.outside == null) return false
        return addressMutex.withLock {
            if (addresses.current != failedOrigin) return@withLock true
            // Several requests fail together when the phone leaves home; only the first one pays for the check.
            val now = System.nanoTime() / 1_000_000
            if (now - lastFruitlessRecheckMs < RECHECK_COOLDOWN_MS) return@withLock false
            val chosen = ServerAddressSelector.choose(addresses.home, addresses.outside, failedOrigin, ::isReachable)
            addresses.select(chosen)
            val moved = addresses.current != failedOrigin
            if (!moved) lastFruitlessRecheckMs = now
            moved
        }
    }

    /**
     * Runs [block] against the address in use. A connection failure (not an HTTP error) triggers one recheck of the
     * addresses; a GET is then tried once more on the address that answers. Other methods are not repeated: the next
     * request simply uses the new address.
     */
    private suspend fun <T> withFailover(method: String, block: suspend (origin: String) -> T): T {
        val origin = addresses.current
        return try {
            block(origin)
        } catch (error: IOException) {
            if (!switchAfterFailure(origin) || method != "GET") throw error
            block(addresses.current)
        }
    }

    /**
     * Asks [origin] for its discovery answer within [ServerAddressSelector.PROBE_TIMEOUT_MS]; a bare 200 from a captive portal
     * does not count. A check only answers "does it respond": it never changes the stored outside address.
     */
    private suspend fun isReachable(origin: String): Boolean {
        val answer = fetchDiscoveryQuickly(origin) ?: return false
        val json = try {
            JSONObject(answer)
        } catch (error: org.json.JSONException) {
            Log.d(TAG, "$origin answered the address check with something that is not JSON", error)
            return false
        }
        return json.has("api_base_url")
    }

    private suspend fun fetchDiscoveryQuickly(origin: String): String? {
        var connection: HttpURLConnection? = null
        return try {
            val opened = (URL(origin + DISCOVERY_PATH).openConnection() as HttpURLConnection).apply {
                connectTimeout = ServerAddressSelector.PROBE_TIMEOUT_MS
                readTimeout = ServerAddressSelector.PROBE_TIMEOUT_MS
                setRequestProperty("Accept", "application/json")
            }
            connection = opened
            // Name resolution is not covered by the connection timeouts, so the whole check also has a budget; running out of
            // it closes the connection, which ends the blocked read.
            withTimeoutOrNull(ServerAddressSelector.PROBE_TIMEOUT_MS + PROBE_GRACE_MS) {
                suspendCancellableCoroutine<String?> { waiting ->
                    waiting.invokeOnCancellation { opened.disconnect() }
                    thread(isDaemon = true, name = "tuvima-address-check") {
                        val text = try {
                            if (opened.responseCode in 200..299) opened.inputStream.bufferedReader().use { it.readText() } else null
                        } catch (error: IOException) {
                            // An unreachable address is the expected answer of this check.
                            Log.d(TAG, "$origin did not answer the address check", error)
                            null
                        } catch (error: Exception) {
                            // Anything else on this thread would crash the app; it counts as unreachable, and is logged.
                            Log.w(TAG, "The address check for $origin failed unexpectedly", error)
                            null
                        }
                        waiting.resume(text)
                    }
                }
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            Log.w(TAG, "The address check for $origin could not be started", error)
            null
        } finally {
            connection?.disconnect()
        }
    }

    suspend fun beginPairing(scopes: String): PairingSession {
        val endpoints = discovery ?: discover()
        val body = JSONObject()
            .put("client_id", clientId)
            .put("client_name", clientName)
            .put("client_version", clientVersion)
            .put("device_name", deviceName)
            .put("device_class", deviceClass)
            .put("scope", scopes)
            .put("request_playlist_editing", deviceClass == "mobile")
            .put("capabilities", capabilities.toJson())
        val json = requestJson("POST", endpoints.deviceAuthorizationEndpoint, body, authenticated = false)
        return PairingSession(
            deviceCode = json.getString("device_code"),
            userCode = json.getString("user_code"),
            verificationUri = json.getString("verification_uri"),
            verificationUriComplete = json.getString("verification_uri_complete"),
            expiresInSeconds = json.getInt("expires_in"),
            pollingIntervalSeconds = json.getInt("interval"),
        )
    }

    suspend fun pollPairing(session: PairingSession): PairingPollResult {
        val endpoint = (discovery ?: discover()).tokenEndpoint
        return try {
            val json = requestJson(
                "POST",
                endpoint,
                JSONObject()
                    .put("grant_type", DEVICE_GRANT)
                    .put("client_id", clientId)
                    .put("device_code", session.deviceCode),
                authenticated = false,
            )
            PairingPollResult.Authorized(acceptToken(json))
        } catch (error: TuvimaHttpException) {
            val json = runCatching { JSONObject(error.responseBody) }.getOrDefault(JSONObject())
            val code = json.optString("error", "request_failed")
            if (code == "authorization_pending" || code == "slow_down") {
                PairingPollResult.Pending(json.optInt("interval", session.pollingIntervalSeconds))
            } else {
                PairingPollResult.Failed(code, json.optionalString("error_description"))
            }
        }
    }

    suspend fun beaconDevices(): List<BeaconDevice> {
        val binding = profileBinding() ?: throw ProfileChangedException()
        val response = requestJson("GET", "/api/v1/companion/devices")
        if (binding != profileBinding() || !binding.profileId.equals(response.getString("profileId"), true))
            throw ProfileChangedException()
        return BeaconDevice.read(binding, response.getJSONArray("devices"))
    }

    suspend fun beaconTitle(work: String, binding: ProfileBinding): JSONObject {
        if (binding != profileBinding()) throw ProfileChangedException()
        val result = requestJson("GET", "/api/v1/companion/context?workId=" + java.util.UUID.fromString(work))
        if (binding != profileBinding() || !work.equals(result.getString("workId"), true)) throw ProfileChangedException()
        return result
    }

    suspend fun beaconLens(device: BeaconDevice, reveal: String?): JSONObject {
        if (device.binding != profileBinding()) throw ProfileChangedException()
        val result = requestJson("POST", "/api/v1/companion/lens/" + java.util.UUID.fromString(device.asset), device.request(reveal))
        if (device.binding != profileBinding()) throw ProfileChangedException()
        return result
    }

    suspend fun beaconLookup(work: String, owner: ProfileBinding, kind: String, number: Int?): JSONObject {
        if (owner != profileBinding()) throw ProfileChangedException()
        val source = JSONObject().put("byWork", true).put("kind", kind).put("number", number)
        val body = JSONObject().put("profile", owner.profileId).put("device", "").put("source", source)
        val result = requestJson("POST", "/api/v1/companion/lens/" + java.util.UUID.fromString(work), body)
        if (owner != profileBinding() || !work.equals(result.getString("work"), true) || result.isNull("position"))
            throw ProfileChangedException()
        return result
    }

    suspend fun home(): DisplayPage = parseDisplayPage(requestJson("GET", "/api/v1/display/home"))

    suspend fun continuePage(lane: String): DisplayPage =
        parseDisplayPage(requestJson("GET", "/api/v1/display/continue?lane=${encode(lane)}"))

    suspend fun browse(lane: String, mediaType: String? = null, query: String? = null): DisplayPage {
        val parameters = buildList {
            add("lane=${encode(lane)}")
            mediaType?.let { add("mediaType=${encode(it)}") }
            query?.takeIf(String::isNotBlank)?.let { add("q=${encode(it)}") }
        }
        return parseDisplayPage(requestJson("GET", "/api/v1/display/browse?${parameters.joinToString("&")}"))
    }

    suspend fun search(query: String): JSONObject =
        requestJson("GET", "/api/v1/display/search?q=${encode(query)}")

    suspend fun details(entityType: String, id: String): JSONObject =
        requestJson("GET", "/api/v1/details/${encode(entityType)}/${encode(id)}")

    /**
     * `start=0` asks for a converted stream that begins at the start of the film. Without it the Engine begins the stream at the
     * resume point (the Dashboard adds that point back; the apps do not), and the app's own jump to the resume point then lands twice
     * as far in, or past the end (issue 1509). The app jumps to the resume point itself.
     */
    suspend fun playbackManifest(assetId: String, connectionPath: String): PlaybackManifest =
        parseManifest(
            requestJson(
                "GET",
                "/api/v1/playback/${encode(assetId)}/manifest?connectionPath=${encode(connectionPath)}&start=0",
            ),
        )

    /**
     * The manifest of a personal video (a Photos clip) by its View item id. It names one direct stream of the original
     * and carries no resume point, tracks or segments. A 403 means the device was not given the photo scopes.
     */
    suspend fun viewItemPlayback(id: String): PlaybackManifest {
        val json = try {
            requestJson("GET", ClientRoutes.viewPlayback(id))
        } catch (error: TuvimaHttpException) {
            if (error.statusCode == 403) throw PhotoAccessDeniedException()
            throw error
        }
        return parseManifest(json)
    }

    /**
     * A bearer token that is valid right now, refreshed when it is about to expire. A stream that outlives one token (a
     * long clip, a seek hours later) asks again for every request so the token never goes into a URL or goes stale.
     */
    suspend fun streamBearerToken(): String = authenticatedToken()

    private fun parseManifest(json: JSONObject): PlaybackManifest {
        val resume = json.optJSONObject("resume")
        return PlaybackManifest(
            assetId = json.getString("assetId"),
            recommendedDelivery = json.getString("recommendedDelivery"),
            directPlaySupported = json.optBoolean("directPlaySupported"),
            directStreamUrl = absolute(json.optionalString("directStreamUrl")),
            hlsUrl = absolute(json.optionalString("hlsUrl")),
            hlsStatus = json.optionalString("hlsStatus"),
            hlsExpiresAt = json.optionalString("hlsExpiresAt"),
            resumeSeconds = resume?.optDouble("positionSeconds")?.takeUnless(Double::isNaN),
            durationSeconds = resume?.optDouble("durationSeconds")?.takeUnless(Double::isNaN),
            offlineVariants = json.optJSONArray("offlineVariants")?.objects { variant ->
                OfflineVariant(
                    id = variant.getString("id"),
                    assetId = variant.getString("assetId"),
                    status = variant.getString("status"),
                    downloadUrl = absolute(variant.optionalString("downloadUrl")),
                    fileSizeBytes = variant.optLong("fileSizeBytes").takeIf { it > 0 },
                    profileKey = variant.optionalString("profileKey"),
                    container = variant.optionalString("container"),
                    sourceHash = variant.optionalString("sourceHash"),
                    audioCodec = variant.optionalString("audioCodec"),
                    expiresAtMs = OfflineLogic.parseIsoMillis(variant.optionalString("expiresAt")),
                )
            }.orEmpty(),
            warnings = json.optJSONArray("warnings")?.strings().orEmpty(),
            audioTracks = parseAudioTracks(json.optJSONArray("audioTracks")),
            subtitleTracks = parseSubtitleTracks(json.optJSONArray("subtitleTracks"), ::absolute),
            trackGainDb = json.optDouble("trackGainDb").takeIf { it.isFinite() },
            albumGainDb = json.optDouble("albumGainDb").takeIf { it.isFinite() },
            chapters = parseChapters(json.optJSONArray("chapters")),
            segments = parsePlaybackSegments(json.optJSONArray("segments")),
            sourceExtension = json.optionalString("sourceExtension")?.takeIf(String::isNotBlank),
            conversionReason = json.optionalString("conversionReason")?.takeIf(String::isNotBlank),
            mediaType = json.optionalString("mediaType"),
            videoFacts = parsePlaybackTechnical(json),
            playbackRung = json.optJSONObject("playbackPath")?.optionalString("rung"),
        )
    }

    /**
     * The watching and subtitle preferences of the profile this device is using. Read-only. The route may not exist on an
     * older Engine, and playback must never wait on it, so a 404 or any other failure gives the defaults.
     */
    suspend fun playbackPreferences(): PlaybackPreferences =
        try {
            parsePlaybackPreferences(requestJson("GET", "/api/v1/devices/current/playback-preferences"))
        } catch (error: kotlin.coroutines.cancellation.CancellationException) {
            throw error
        } catch (error: Exception) {
            // Preferences are a convenience: defaults are the documented answer to a missing route or a failed call.
            PlaybackPreferences.Default
        }

    /**
     * Whether a subtitle (or lyrics) source is switched on for the item, from settings alone. The entry "Find subtitles…" is
     * shown only for `Ready`. A failed call (an older Engine, a profile that may not ask, a network error) means no entry:
     * playback never waits on it and nothing is searched.
     */
    suspend fun textTrackSources(assetId: String, kind: TextTrackKind = TextTrackKind.Subtitles): TextTrackSources =
        try {
            parseTextTrackSources(requestJson("GET", ClientRoutes.textTrackSources(assetId, kind)))
        } catch (error: kotlin.coroutines.cancellation.CancellationException) {
            throw error
        } catch (error: Exception) {
            // The check only decides whether to draw an entry; the answer to any failure is the hidden entry.
            TextTrackSources.Unavailable
        }

    /** The other results the sources offer for the item, in the Engine's order (the best match first). */
    suspend fun textTrackAlternatives(
        assetId: String,
        kind: TextTrackKind = TextTrackKind.Subtitles,
        language: String? = null,
    ): TextTrackAlternatives =
        parseTextTrackAlternatives(requestJson("GET", ClientRoutes.textTrackAlternatives(assetId, kind, language)))

    /** Reads one result's first lines (and for a subtitle file its timing check). Nothing is saved. */
    suspend fun textTrackAlternativePreview(
        assetId: String,
        provider: String,
        sourceId: String,
        kind: TextTrackKind = TextTrackKind.Subtitles,
        language: String? = null,
    ): TextTrackAlternativePreview =
        parseTextTrackAlternativePreview(
            requestJson("GET", ClientRoutes.textTrackAlternativePreview(assetId, provider, sourceId, kind, language)),
        )

    /** The song's lyrics tracks (the track list holds subtitle tracks too; [LyricsFollow.pickTrack] chooses one). */
    suspend fun lyricsTracks(assetId: String): List<LyricsTrackInfo> =
        parseLyricsTrackList(requestArray("GET", ClientRoutes.textTracks(assetId)))

    /** One text track's file as text (a lyrics file). */
    suspend fun textTrackText(assetId: String, trackId: String): String =
        requestText("GET", ClientRoutes.textTrackFile(assetId, trackId), null, authenticated = true)

    /** Uses one result. The choice is Library-wide and the previous one is kept so Go back works once. */
    suspend fun chooseTextTrackAlternative(assetId: String, request: ChooseTextTrackRequest): TextTrackChoiceResult =
        parseTextTrackChoice(requestJson("POST", ClientRoutes.chooseTextTrackAlternative(assetId), request.toJson()))

    /** The title's bookmarks as the Engine lists them for this profile: Mine are `isYours`, Global are `inEveryone`. */
    suspend fun bookmarks(workId: String): List<TvBookmark> =
        TvBookmarks.parse(requestArray("GET", ClientRoutes.bookmarks(workId)), ::absolute)

    /** Saves one of the person's own bookmarks (the body is [TvBookmarks.createBody]) and returns it. */
    suspend fun createBookmark(workId: String, body: JSONObject): TvBookmark =
        TvBookmarks.parseOne(requestJson("POST", ClientRoutes.bookmarks(workId), body), ::absolute)

    /** Renames one of the person's own bookmarks and changes its note (the body is [PhoneBookmarks.updateBody]) and returns it. */
    suspend fun updateBookmark(bookmarkId: String, body: JSONObject): TvBookmark =
        TvBookmarks.parseOne(requestJson("PUT", ClientRoutes.bookmark(bookmarkId), body), ::absolute)

    /** Deletes one of the person's own bookmarks. Returns the HTTP status; 204 is success. */
    suspend fun deleteBookmark(bookmarkId: String): Int = requestStatus("DELETE", ClientRoutes.bookmark(bookmarkId), null)

    suspend fun heartbeat(payload: JSONObject): JSONObject =
        requestJson("POST", "/api/v1/player/heartbeat", payload)

    suspend fun albumRadio(id: String): PlayQueueRequest? {
        val batch = requestJson("POST", "/api/v1/music/radio", JSONObject().put("kind", "album").put("id", id))
        val songs = batch.getJSONArray("items")
        val queue = (0 until songs.length()).mapNotNull { index ->
            val row = songs.getJSONObject(index)
            val asset = row.optionalString("asset_id") ?: return@mapNotNull null
            QueueTrack(asset, row.getString("title"), row.optionalString("artist"), row.optionalString("album"),
                workId = row.getString("work_id"))
        }
        return PlayQueue.playAll(queue, false, "Album radio")
    }

    suspend fun playerState(): JSONObject = requestJson("GET", "/api/v1/player/state")

    suspend fun replaceQueue(payload: JSONObject): JSONObject =
        requestJson("POST", "/api/v1/player/queue/replace", payload)

    suspend fun requestOfflineVariant(assetId: String, profileKey: String = OfflineLogic.QUALITY_MOBILE): JSONObject =
        requestJson(
            "POST",
            "/api/v1/playback/${encode(assetId)}/encode",
            JSONObject().put("profileKey", profileKey),
        )

    /** A film's smaller copies and where each stands, for the Download sheet. */
    suspend fun filmVersions(workId: String): FilmVersions =
        parseFilmVersions(requestJson("GET", ClientRoutes.filmVersions(workId)))

    suspend fun encodeJobs(): JSONArray = requestArray("GET", "/api/v1/playback/encode/jobs")

    // ---- Offline downloads: the device download list, next episodes and offline progress replay ----

    /** What the Engine believes this device stores. A variant missing from it has expired on the Engine. */
    suspend fun deviceDownloads(): List<ServerDownloadEntry> =
        parseDeviceDownloads(requestJson("GET", ClientRoutes.DEVICE_DOWNLOADS))

    /** Tells the Engine this device now stores a variant. Returns the HTTP status; 204 is success. */
    suspend fun reportDownloadStored(assetId: String, variantId: String, storedBytes: Long, storedAtMs: Long): Int =
        requestStatus(
            "POST",
            ClientRoutes.DEVICE_DOWNLOADS,
            JSONObject()
                .put("asset_id", assetId)
                .put("variant_id", variantId)
                .put("stored_bytes", storedBytes)
                .put("stored_at", OfflineLogic.formatIsoUtc(storedAtMs)),
        )

    /** Tells the Engine this device no longer stores a variant. Returns the HTTP status; 204 is success. */
    suspend fun reportDownloadDeleted(variantId: String): Int =
        requestStatus("DELETE", ClientRoutes.deviceDownload(variantId), null)

    /**
     * Tells the Engine this device keeps a photo (its 2048 px preview). Returns the HTTP status; 204 is success, 404 means
     * the photo is gone or this person cannot see it, 403 means the token has no photo access, 409 the list is full.
     */
    suspend fun reportPhotoStored(itemId: String, storedBytes: Long, storedAtMs: Long): Int =
        requestStatus(
            "POST",
            ClientRoutes.DEVICE_DOWNLOADS,
            JSONObject()
                .put("kind", OfflineKind.Photo.wire)
                .put("photo_item_id", itemId)
                .put("stored_bytes", storedBytes)
                .put("stored_at", OfflineLogic.formatIsoUtc(storedAtMs)),
        )

    /** Tells the Engine this device no longer keeps a photo. Returns the HTTP status; 204 is success, 404 means it was not listed. */
    suspend fun reportPhotoDeleted(itemId: String): Int =
        requestStatus("DELETE", ClientRoutes.devicePhotoDownload(itemId), null)

    /** The owned episodes that follow [afterAssetId] in the show's watch order. */
    suspend fun nextEpisodes(showId: String, afterAssetId: String, count: Int = 3): NextEpisodes =
        parseNextEpisodes(requestJson("GET", ClientRoutes.nextEpisodes(showId, afterAssetId, count)), ::absolute)

    suspend fun readingManifest(assetId: String): ReadingManifest =
        OfflineReading.manifest(requestJson("GET", ClientRoutes.readingManifest(assetId)))

    suspend fun readingResume(assetId: String, hash: String): ReadingResume = try {
        OfflineReading.resume(requestJson("GET", ClientRoutes.progress(assetId)), hash)
    } catch (failure: TuvimaHttpException) {
        if (failure.statusCode == 404) ReadingResume(0, null) else throw failure
    }

    suspend fun replayReading(assetId: String, hash: String, body: JSONObject): ReadingResume =
        OfflineReading.resume(requestJson("PUT", ClientRoutes.progress(assetId), body), hash)

    suspend fun sendReadingNote(assetId: String, body: JSONObject) {
        requestJson("POST", ClientRoutes.readingNotes(assetId), body)
    }

    /** The Engine's progress for an asset, or null when it has none (HTTP 404). */
    suspend fun serverProgress(assetId: String): ServerProgress? = try {
        parseServerProgress(requestJson("GET", ClientRoutes.progress(assetId)))
    } catch (error: TuvimaHttpException) {
        if (error.statusCode == 404) null else throw error
    }

    /**
     * Replays progress recorded offline (`offline: true` with `client_timestamp`). The Engine keeps the later of its own
     * record and this one and answers 200 with the state that stands; [OfflineLogic.isServerWon] tells which it was.
     */
    suspend fun replayOfflineProgress(entry: OfflineProgressEntry, expectedRevision: Long): ServerProgress {
        val recordedAt = OfflineLogic.formatIsoUtc(entry.recordedAtMs)
        val extended = JSONObject()
            .put("position_seconds", OfflineLogic.formatSeconds(entry.positionSeconds))
            .put("playback_state", "paused")
            .put("player_client", "tuvima-android")
            .put("updated_at", recordedAt)
        entry.durationSeconds?.let { extended.put("duration_seconds", OfflineLogic.formatSeconds(it)) }
        val body = JSONObject()
            .put("progress_pct", entry.progressPct)
            .put("expected_revision", expectedRevision)
            .put("offline", true)
            .put("client_timestamp", recordedAt)
            .put("extended_properties", extended)
        return parseServerProgress(requestJson("PUT", ClientRoutes.progress(entry.assetId), body))
    }

    // ---- App screens: Home, Libraries, Details, View, Collections, profiles (all under /api/v1) ----

    /** The Home shelves without the full catalogue, which a phone does not need; [limit] asks for smaller rows (a television). */
    suspend fun homeShelves(limit: Int? = null): DisplayPage =
        parseDisplayPage(requestJson("GET", ClientRoutes.home(includeCatalog = false, limit = limit)))

    /** The next page of one Home row that came back with `hasMore` (spec tv-speed-and-remote-navigation D7). */
    suspend fun homeShelfPage(key: String, offset: Int, limit: Int): DisplayShelfPage =
        parseDisplayShelfPage(requestJson("GET", ClientRoutes.homeShelfPage(key, offset, limit)), ::absolute)

    /** Home's shelves and its hero slides from one read. */
    suspend fun homeContent(): HomeContent {
        val json = requestJson("GET", ClientRoutes.home(includeCatalog = false))
        return HomeContent(parseDisplayPage(json), HomeHeroLogic.parse(json, ::absolute))
    }

    /** Continue across every lane, most recent first. */
    suspend fun continueAll(limit: Int = 24): DisplayPage =
        parseDisplayPage(requestJson("GET", ClientRoutes.continueAll(limit)))

    /** The cards of one group or collection; they carry the asset ids that a collection item list does not. */
    suspend fun groupCards(collectionId: String): DisplayPage =
        parseDisplayPage(requestJson("GET", ClientRoutes.group(collectionId)))

    /**
     * Work id to the file that plays it, for the works of one collection. A collection's own item list names works
     * but not files; the group's cards carry both. Empty when the group cannot be read.
     */
    suspend fun playableAssetsByWork(collectionId: String): Map<String, String> {
        val page = runCatching { groupCards(collectionId) }.getOrNull() ?: return emptyMap()
        return mapPlayableAssets(page.shelves.flatMap { it.items })
    }

    /** One page of a library lane with the Dashboard's sort and filters applied by the Engine. */
    suspend fun browsePage(query: BrowseQuery): BrowsePage {
        val json = requestJson("GET", ClientRoutes.browse(query))
        val catalog = json.optJSONArray("catalog")?.objects(::parseCard).orEmpty()
        val cards = catalog.ifEmpty {
            json.optJSONArray("shelves")?.objects(::parseShelf).orEmpty().flatMap { it.items }
        }
        val facets = json.optJSONObject("facets")
        return BrowsePage(
            cards = cards,
            totalCount = json.optInt("totalCount", cards.size),
            genres = facets?.optJSONArray("genres")?.strings().orEmpty(),
            creators = facets?.optJSONArray("creators")?.strings().orEmpty(),
            years = facets?.optJSONArray("years")?.strings().orEmpty(),
        )
    }

    /** One page of the Albums or Artists shelf of Listen (`display/shelves/{key}`). */
    suspend fun listenShelfPage(key: String, cursor: String? = null, offset: Int = 0, limit: Int = ListenLogic.SHELF_PAGE): DisplayShelfPage =
        parseDisplayShelfPage(requestJson("GET", ClientRoutes.listenShelf(key, cursor, offset, limit)), ::absolute)

    /** The Music home of Listen as shelves (the car list reads it); the Engine applies the profile's limits. */
    suspend fun listenHome(): DisplayPage = parseDisplayPage(requestJson("GET", ClientRoutes.listenHome()))

    /**
     * Every song the profile has hearted, in the person's own order: the Engine's favourites filter gives the songs, and the saved list
     * (read first) gives the order, as the Dashboard does.
     */
    suspend fun favoriteSongs(): List<DisplayCard> {
        val saved = savedItems()
        var cards = emptyList<DisplayCard>()
        for (page in 0 until ListenLogic.FAVORITES_MAX_PAGES) {
            val result = browsePage(ListenLogic.favoritesQuery(offset = cards.size))
            val merged = ListenLogic.mergeCards(cards, result.cards)
            val grew = merged.size > cards.size
            cards = merged
            if (!grew || cards.size >= result.totalCount) break
        }
        return ListenLogic.orderFavorites(cards, saved)
    }

    /** The search overlay's answer for [query], sectioned by kind. */
    suspend fun searchResults(query: String): SearchResults =
        SearchLogic.parse(requestJson("GET", ClientRoutes.search(query)), ::absolute)

    /** People named in the signed-in person's own photos and videos. Throws [PhotoAccessDeniedException] when photos were not allowed. */
    suspend fun viewPeoplePage(cursor: String? = null, limit: Int = ViewDiscoveryLogic.PAGE_SIZE): ViewPeoplePage =
        photoCall { parseViewPeoplePage(requestJson("GET", ClientRoutes.viewPeople(cursor, limit))) }

    /** The photos and videos that carry one person's name. */
    suspend fun viewPersonItems(key: String, cursor: String? = null, limit: Int = 100): ViewItemPage =
        photoCall { parseViewItemPage(requestJson("GET", ClientRoutes.viewPersonItems(key, cursor, limit))) }

    /** Places the signed-in person's photos and videos cluster around. */
    suspend fun viewPlacesPage(cursor: String? = null, limit: Int = ViewDiscoveryLogic.PAGE_SIZE): ViewPlacesPage =
        photoCall { parseViewPlacesPage(requestJson("GET", ClientRoutes.viewPlaces(cursor, limit))) }

    /** The photos and videos of one place cluster, newest first ([key] is a place's `key`). Throws [PhotoAccessDeniedException] when photos were not allowed. */
    suspend fun viewPlaceItems(key: String, cursor: String? = null, limit: Int = 100): ViewItemPage =
        photoCall { parseViewItemPage(requestJson("GET", ClientRoutes.viewPlaceItems(key, cursor, limit))) }

    /** The profile's own playlists, pinned first and then in the profile's saved order (read only). */
    suspend fun playlistsPage(cursor: String? = null, limit: Int = PlaylistsLogic.LIST_PAGE): PlaylistsPage =
        parsePlaylistsPage(requestJson("GET", ClientRoutes.playlists(cursor, limit)))

    /** One page of a playlist's songs in the order it was saved. A playlist that is not the profile's own answers 404. */
    suspend fun playlistSongsPage(id: String, cursor: String? = null, limit: Int = PlaylistsLogic.SONGS_PAGE): PlaylistSongsPage =
        parsePlaylistSongsPage(requestJson("GET", ClientRoutes.playlistItems(id, cursor, limit)), ::absolute)

    // My List (`/api/v1/profile-state/saved`), the active profile's saved titles.

    /** Everything the profile has saved (My List titles; songs hearted as Favorites share the list). */
    suspend fun savedItems(): List<SavedItem> =
        parseSavedItems(requestArray("GET", ClientRoutes.PROFILE_SAVED))

    /** The active profile's Like or Dislike on a song, or null when it has neither. */
    suspend fun songReaction(songId: String): SongReaction? {
        val text = requestText("GET", ClientRoutes.profileReaction(SavedKind.Song, songId), null, authenticated = true)
        if (text.isBlank()) return null
        return SongReaction.fromWire(JSONObject(text).opt("reaction"))
    }

    /** Sets (or, with null, takes away) the profile's Like or Dislike on a song. True when the Engine accepted it. */
    suspend fun setSongReaction(songId: String, reaction: SongReaction?): Boolean =
        if (reaction == null) {
            requestStatus("DELETE", ClientRoutes.profileReaction(SavedKind.Song, songId), null) in 200..299
        } else {
            requestStatus("PUT", ClientRoutes.profileReactionSet(SavedKind.Song, songId, reaction), JSONObject()) in 200..299
        }

    /** The saved titles the profile has finished, which Remove finished would take. */
    suspend fun finishedSavedItems(): List<SavedItem> =
        parseSavedItems(requestArray("GET", ClientRoutes.PROFILE_SAVED_FINISHED))

    /** Saves one title. True when the Engine accepted it (it is also true when it was already saved). */
    suspend fun saveItem(key: SavedKey): Boolean =
        requestStatus("PUT", ClientRoutes.profileSaved(key.kind, key.id), JSONObject()) in 200..299

    /** Takes one title off My List. True when the Engine accepted it (also when it was not saved). */
    suspend fun unsaveItem(key: SavedKey): Boolean =
        requestStatus("DELETE", ClientRoutes.profileSaved(key.kind, key.id), null) in 200..299

    /** Takes several titles off My List and returns exactly what was taken, with the saved dates, so Undo can put them back. */
    suspend fun removeSavedItems(keys: List<SavedKey>): List<SavedItem> =
        parseSavedItems(JSONArray(requestText("POST", ClientRoutes.PROFILE_SAVED_REMOVE, removeSavedBody(keys), authenticated = true)))

    /** Saves titles again with their original dates (Undo). Returns what was restored. */
    suspend fun restoreSavedItems(items: List<SavedItem>): List<SavedItem> =
        parseSavedItems(JSONArray(requestText("POST", ClientRoutes.PROFILE_SAVED_RESTORE, restoreSavedBody(items), authenticated = true)))

    /** One page of the My List grid with the Dashboard's sort and kind filter applied by the Engine. */
    suspend fun myListPage(sort: MyListSort? = null, type: String? = null, offset: Int = 0, limit: Int = MyListLogic.PAGE_SIZE): MyListPage =
        MyListLogic.parsePage(requestJson("GET", ClientRoutes.myListGrid(sort?.wire, type, offset, limit)), ::absolute)

    /** One page of Recently added, a cursor at a time. */
    suspend fun recentPage(type: String? = null, cursor: String? = null, limit: Int = 18): RecentPage =
        RecentlyAddedLogic.parsePage(requestJson("GET", ClientRoutes.recent(type, cursor, limit)), ::absolute)

    suspend fun detailPage(entityType: String, id: String): DetailModel =
        parseDetailModel(requestJson("GET", ClientRoutes.details(entityType, id)), ::absolute)

    /** The newest-first photo and video timeline. Throws [PhotoAccessDeniedException] when photos were not allowed. */
    suspend fun viewTimeline(cursor: String? = null, limit: Int = 100): ViewTimelinePage =
        photoCall { parseViewTimelinePage(requestJson("GET", ClientRoutes.viewTimeline(cursor, limit))) }

    suspend fun viewGalleries(): ViewGalleries =
        photoCall { parseViewGalleries(requestJson("GET", ClientRoutes.VIEW_GALLERIES)) }

    suspend fun viewGalleryItems(galleryId: String, cursor: String? = null, limit: Int = 100): ViewItemPage =
        photoCall { parseViewItemPage(requestJson("GET", ClientRoutes.viewGalleryItems(galleryId, cursor, limit))) }

    suspend fun viewItem(id: String): ViewItem =
        photoCall { parseViewItem(requestJson("GET", ClientRoutes.viewItem(id))) }

    /** JPEG bytes of a thumbnail; [size] snaps to 160, 320 or 640. */
    suspend fun viewThumbnail(id: String, size: Int = 320): ByteArray =
        photoCall { authenticatedBytes(ClientRoutes.viewThumbnail(id, size)) }

    /** JPEG bytes of a larger preview; [size] snaps to 1280 or 2048. */
    suspend fun viewPreview(id: String, size: Int = 2048): ByteArray =
        photoCall { authenticatedBytes(ClientRoutes.viewPreview(id, size)) }

    /** The Collections catalogue the Dashboard shows, one page at a time. */
    suspend fun collectionsPage(cursor: String? = null, limit: Int = 24): CollectionsPage =
        parseCollectionsPage(requestJson("GET", ClientRoutes.collections(cursor, limit)), ::absolute)

    suspend fun collectionItems(collectionId: String, cursor: String? = null, limit: Int = 24): CollectionItemsPage =
        parseCollectionItemsPage(
            requestJson("GET", ClientRoutes.collectionItems(collectionId, cursor, limit)),
            ::absolute,
        )

    /** A Universe by Wikidata QID, with its member shelves. */
    suspend fun universe(qid: String): UniverseDetail =
        parseUniverseDetail(requestJson("GET", ClientRoutes.universe(qid)), ::absolute, qid)

    // ---- Watch Together (spec watch-together-v5, WP4): the app polls and reports; see WatchTogetherApi for the calls that never throw ----

    /** The invitations waiting for the signed-in person. */
    suspend fun watchTogetherInvites(): List<WatchTogetherInvite> =
        parseWatchTogetherInvites(requestJson("GET", ClientRoutes.WATCH_TOGETHER_INVITES))

    /** The room as a member sees it. */
    suspend fun watchTogetherSession(sessionId: String): WatchTogetherSession =
        parseWatchTogetherSession(requestJson("GET", ClientRoutes.watchTogetherSession(sessionId)))

    /** Joins a room the person was invited to. */
    suspend fun joinWatchTogether(sessionId: String): WatchTogetherSession =
        parseWatchTogetherSession(requestJson("POST", ClientRoutes.watchTogetherJoin(sessionId), JSONObject()))

    /** Turns an invitation down. Returns the HTTP status; 204 is success. */
    suspend fun declineWatchTogether(sessionId: String): Int =
        requestStatus("POST", ClientRoutes.watchTogetherDecline(sessionId), JSONObject())

    /** Leaves a room. Returns the HTTP status; 204 is success. */
    suspend fun leaveWatchTogether(sessionId: String): Int =
        requestStatus("POST", ClientRoutes.watchTogetherLeave(sessionId), JSONObject())

    /** Plays, pauses, seeks, changes the speed or changes the title for everyone, and returns the room as it is now. */
    suspend fun controlWatchTogether(sessionId: String, request: WatchTogetherControl): WatchTogetherSession =
        parseWatchTogetherSession(requestJson("POST", ClientRoutes.watchTogetherControl(sessionId), request.toJson()))

    /** Tells the Engine where this player is; the answer says what to do to stay within about 1.5 seconds of the room. */
    suspend fun reportWatchTogether(sessionId: String, positionSeconds: Double, isBuffering: Boolean): WatchTogetherSyncAdvice =
        parseWatchTogetherAdvice(
            requestJson("POST", ClientRoutes.watchTogetherReport(sessionId), watchTogetherReportBody(positionSeconds, isBuffering)),
        )

    /** Whether chat is available and on for a room, and why not (hidden means this person is not signed in with Tuvima ID: draw no chat at all). */
    suspend fun watchTogetherChatStatus(sessionId: String): WatchTogetherChatStatus =
        parseWatchTogetherChatStatus(requestJson("GET", ClientRoutes.watchTogetherChat(sessionId)))

    /** Turns chat on or off for the room (any member may). Off closes the chat room and leaves playback alone. */
    suspend fun setWatchTogetherChat(sessionId: String, on: Boolean): WatchTogetherChatStatus =
        parseWatchTogetherChatStatus(requestJson("POST", ClientRoutes.watchTogetherChat(sessionId), watchTogetherChatSwitchBody(on)))

    /** A fresh seat ticket for this person's own profile. The ticket works once and for two minutes: ask again for every connection. */
    suspend fun watchTogetherChatSeat(sessionId: String): WatchTogetherChatSeat =
        parseWatchTogetherChatSeat(requestJson("POST", ClientRoutes.watchTogetherChatSeat(sessionId), JSONObject()))

    /** The first-use card's wording and whether this profile has agreed (kept on the Engine, one answer on every device). */
    suspend fun watchTogetherChatCard(): WatchTogetherChatCard =
        parseWatchTogetherChatCard(requestJson("GET", ClientRoutes.WATCH_TOGETHER_CHAT_CARD))

    /** Records that this profile agreed to the card (true) or asked to see it again (false). */
    suspend fun setWatchTogetherChatCard(agreed: Boolean): WatchTogetherChatCard =
        parseWatchTogetherChatCard(requestJson("PUT", ClientRoutes.WATCH_TOGETHER_CHAT_CARD, watchTogetherChatCardBody(agreed)))

    /** The people this paired app may switch to. */
    suspend fun deviceProfiles(): List<DeviceProfile> =
        parseDeviceProfiles(requestJson("GET", ClientRoutes.DEVICE_PROFILES))

    /**
     * Switches this app to another person without re-pairing. On success the client holds and stores the new
     * tokens; each refusal (PIN needed 428, not allowed 403, already active 409, locked 429) is a typed result.
     */
    suspend fun switchProfile(profileId: String, pin: String? = null): SwitchProfileResult {
        val body = JSONObject().put("profile_id", profileId)
        if (!pin.isNullOrBlank()) body.put("pin", pin)
        // While the switch is pending, a refused refresh is never taken for a revocation: the Engine's switch revokes every
        // token of the device, so a refresh sent with the previous profile's refresh token is refused with invalid_grant.
        session.beginSwitch()
        var finished = false
        return try {
            val answer = requestJson("POST", ClientRoutes.SWITCH_PROFILE, body)
            val value = parseToken(answer)
            // Taken under the refresh lock (not held during the request, which may itself refresh): a refresh in flight
            // for the previous profile finishes first, so its result can never overwrite the new profile's token. Nothing
            // is stored when the device was signed out while the switch was in flight.
            val stored = refreshMutex.withLock {
                finished = true
                session.finishSwitch(value) { tokenStore.save(serverOrigin, it) }
            }
            if (stored) {
                SwitchProfileResult.Switched(value)
            } else {
                SwitchProfileResult.Failed(0, "signed_out", "This device was signed out while the profile was being switched.")
            }
        } catch (error: TuvimaHttpException) {
            val json = runCatching { JSONObject(error.responseBody) }.getOrDefault(JSONObject())
            classifySwitchFailure(
                error.statusCode,
                json.optionalString("error"),
                json.optionalString("error_description"),
            )
        } finally {
            if (!finished) session.finishSwitch(null)
        }
    }

    /** Removes this device on the server (all its tokens stop working at once). Call [signOut] afterwards. */
    suspend fun revokeCurrentDevice() {
        val deviceId = session.current()?.deviceId ?: error("This device is not paired.")
        requestText("DELETE", ClientRoutes.revokeDevice(deviceId), null, authenticated = true)
    }

    fun currentProfileId(): String? = session.current()?.profileId

    fun currentDeviceId(): String? = session.current()?.deviceId

    fun canEditPlaylists() = session.current()?.scope?.split(' ')?.contains("playlists.write") == true

    suspend fun editPlaylist(binding: ProfileBinding, action: String, draft: PlaylistDraft,
        search: String = "", assets: List<String> = emptyList()): PlaylistDraft {
        if (profileBinding() != binding) throw ProfileChangedException()
        val payload = draft.request(binding.profileId, action, search, assets)
        val response = requestJson("POST", "/api/v1/playlists/edit", payload)
        if (profileBinding() != binding) throw ProfileChangedException()
        return PlaylistDraft.parse(response)
    }

    /** The signed-in profile plus a change counter; background work binds to this (see [SyncGuard]) and compares it later. */
    fun profileBinding(): ProfileBinding? = session.binding()

    /** True when the device was given the photo scopes at pairing. */
    fun hasPhotoAccess(): Boolean = session.current()?.let { PhotoScopes.grantedIn(it.scope) } ?: false

    fun backupDeviceId(): String? = session.current()?.takeIf { "view.upload" in it.scope.split(' ') }?.deviceId

    suspend fun backupAssignment(): BackupAssignment =
        parseBackupAssignment(requestJson("GET", ClientRoutes.VIEW_BACKUP))

    suspend fun confirmBackup(profileId: String, revision: Long, pin: String?): BackupAssignment =
        parseBackupAssignment(requestJson("PUT", ClientRoutes.VIEW_BACKUP,
            JSONObject().put("profile_id", profileId).put("revision", revision).put("pin", pin)))

    suspend fun reportBackup(owner: String, revision: Long, report: BackupReport) {
        requestText("PUT", ClientRoutes.VIEW_BACKUP_PROGRESS, report.body(owner, revision), authenticated = true)
    }

    suspend fun resumeBackup(
        name: String, size: Long, digest: String, owner: String, revision: Long, companionOf: String? = null,
    ): TransferStatus = parseTransferStatus(requestJson("POST", ClientRoutes.VIEW_TRANSFERS,
        backupOriginalBody(name, size, digest, owner, revision, companionOf)))

    suspend fun sendBackupChunk(id: String, offset: Long, bytes: ByteArray): TransferStatus =
        parseTransferStatus(JSONObject(requestText("PUT", ClientRoutes.viewChunk(id, offset), null, true, bytes)))

    suspend fun completeBackup(id: String): TransferStatus =
        parseTransferStatus(JSONObject(requestText("POST", ClientRoutes.viewComplete(id), null, true, byteArrayOf())))

    private suspend fun <T> photoCall(block: suspend () -> T): T = try {
        block()
    } catch (error: TuvimaHttpException) {
        throw if (error.statusCode == 403) PhotoAccessDeniedException() else error
    }

    suspend fun authenticatedBytes(path: String): ByteArray = withFailover("GET") { origin ->
        withContext(Dispatchers.IO) {
            val connection = openConnection(origin, path, "GET", authenticatedToken())
            try {
                checkResponse(connection)
                connection.inputStream.use { it.readBytes() }
            } finally {
                connection.disconnect()
            }
        }
    }

    /** Fetch only the paired Engine's caption for this asset. An optional track cannot redirect the bearer. */
    suspend fun offlineSubtitle(assetId: String, url: String): ByteArray? = withContext(Dispatchers.IO) {
        val path = OfflineSubtitles.path(assetId, url, addresses) ?: return@withContext null
        val connection = openConnection(addresses.current, path, "GET", authenticatedToken()).apply {
            instanceFollowRedirects = false
            connectTimeout = 3_000
            readTimeout = 5_000
            setRequestProperty("Accept", "text/vtt")
        }
        try {
            if (connection.responseCode != HttpURLConnection.HTTP_OK ||
                !connection.contentType?.substringBefore(';').equals("text/vtt", ignoreCase = true)) return@withContext null
            val result = connection.inputStream.use { OfflineSubtitles.read(it, connection.contentLengthLong) }
            requireBoundProfile()
            result
        } finally {
            connection.disconnect()
        }
    }

    suspend fun currentAccessToken(): String = authenticatedToken()

    fun isPaired(): Boolean = session.current() != null

    suspend fun downloadToFile(path: String, destination: File, onProgress: (Long, Long?) -> Unit = { _, _ -> }): Unit =
        withContext(Dispatchers.IO) {
            // The address is read once, when the download starts. A download that loses its connection checks the addresses
            // and stops; the download worker's retry resumes the file (by range) on whichever address answers.
            val origin = addresses.current
            destination.parentFile?.mkdirs()
            val existing = destination.takeIf(File::exists)?.length() ?: 0L
            var connection = openConnection(origin, path, "GET", authenticatedToken()).apply {
                if (existing > 0) setRequestProperty("Range", "bytes=$existing-")
            }
            try {
                if (connection.responseCode == HttpURLConnection.HTTP_UNAUTHORIZED) {
                    connection.disconnect()
                    connection = openConnection(origin, path, "GET", refreshToken(force = true)).apply {
                        if (existing > 0) setRequestProperty("Range", "bytes=$existing-")
                    }
                }
                // 416: the file on disk already holds every byte the Engine has.
                if (existing > 0 && connection.responseCode == HTTP_RANGE_NOT_SATISFIABLE) return@withContext
                checkResponse(connection)
                val append = existing > 0 && connection.responseCode == HttpURLConnection.HTTP_PARTIAL
                val initial = if (append) existing else 0L
                val total = connection.getHeaderField("Content-Range")
                    ?.substringAfterLast('/')?.toLongOrNull()
                    ?: connection.contentLengthLong.takeIf { it >= 0 }?.plus(initial)
                FileOutputStream(destination, append).use { output ->
                    connection.inputStream.use { input ->
                        val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
                        var copied = initial
                        while (true) {
                            val count = input.read(buffer)
                            if (count < 0) break
                            // A paused or stopped download must stop at once, not after the file ends.
                            ensureActive()
                            output.write(buffer, 0, count)
                            copied += count
                            onProgress(copied, total)
                        }
                    }
                }
            } catch (error: IOException) {
                switchAfterFailure(origin)
                throw error
            } finally {
                connection.disconnect()
            }
        }

    fun signOut() {
        // The token store is cleared in the same critical section, so a late save cannot bring the sign-in back.
        session.clear { tokenStore.clear() }
    }

    /** Sends a request and returns only the HTTP status (no body is read); a 401 is retried once with a fresh token. */
    private suspend fun requestStatus(method: String, path: String, body: JSONObject?): Int =
        withFailover(method) { origin ->
            withContext(Dispatchers.IO) {
                var connection = openConnection(origin, path, method, authenticatedToken(), body)
                try {
                    if (connection.responseCode == HttpURLConnection.HTTP_UNAUTHORIZED) {
                        connection.disconnect()
                        connection = openConnection(origin, path, method, refreshToken(force = true), body)
                    }
                    connection.responseCode
                } finally {
                    connection.disconnect()
                }
            }
        }

    private suspend fun requestJson(
        method: String,
        path: String,
        body: JSONObject? = null,
        authenticated: Boolean = true,
    ): JSONObject = JSONObject(requestText(method, path, body, authenticated))

    private suspend fun requestArray(method: String, path: String): JSONArray =
        JSONArray(requestText(method, path, null, authenticated = true))

    private suspend fun requestText(
        method: String,
        path: String,
        body: JSONObject?,
        authenticated: Boolean,
        bytes: ByteArray? = null,
    ): String = withFailover(method) { origin ->
        withContext(Dispatchers.IO) {
            val credential = if (authenticated) authenticatedToken() else null
            var connection = openConnection(origin, path, method, credential, body, bytes)
            try {
                if (connection.responseCode == HttpURLConnection.HTTP_UNAUTHORIZED && authenticated) {
                    connection.disconnect()
                    connection = openConnection(origin, path, method, refreshToken(force = true), body, bytes)
                }
                checkResponse(connection)
                connection.inputStream.bufferedReader().use { it.readText() }
            } finally {
                connection.disconnect()
            }
        }
    }

    /** Refuses to go on when the calling work is bound to a profile that is no longer the one signed in. */
    private suspend fun requireBoundProfile() {
        val bound = currentCoroutineContext()[BoundProfile] ?: return
        if (profileBinding() != bound.binding) throw ProfileChangedException()
    }

    private suspend fun authenticatedToken(): String {
        requireBoundProfile()
        val current = session.current() ?: error("This device is not paired.")
        return if (current.expiresSoon()) refreshToken() else current.accessToken
    }

    private suspend fun refreshToken(force: Boolean = false): String = refreshMutex.withLock {
        requireBoundProfile()
        // The token, its binding and the switch generation in one atomic read: the refresh result is stored only if the
        // session still matches, and a refusal is judged against the switch generation seen here.
        val snapshot = session.snapshot() ?: error("This device is not paired.")
        val current = snapshot.token
        if (!force && !current.expiresSoon()) return@withLock current.accessToken
        val endpoint = (discovery ?: discover()).tokenEndpoint
        val json = try {
            requestJson(
                "POST",
                endpoint,
                JSONObject()
                    .put("grant_type", "refresh_token")
                    .put("client_id", clientId)
                    .put("refresh_token", current.refreshToken),
                authenticated = false,
            )
        } catch (error: TuvimaHttpException) {
            val code = runCatching { JSONObject(error.responseBody).optString("error") }.getOrNull()?.takeIf { it.isNotEmpty() }
            if (SessionLogic.classifyRefreshFailure(error.statusCode, code) == RefreshFailureKind.Revoked) {
                // The device was revoked or its grant changed: drop the sign-in and tell the app, which clears the offline data.
                // Not when a profile switch is pending or happened since this attempt began (the Engine's switch revokes the
                // old tokens, so the refusal is expected and transient: the next refresh uses the new profile's token), and
                // only when this is still the token that was refused. The check and the drop are one step under the lock.
                if (session.clearIfRevoked(snapshot) { tokenStore.clear() }) {
                    onSessionRevoked?.invoke()
                    throw SessionRevokedException()
                }
            }
            throw error
        }
        acceptToken(json, snapshot.binding).accessToken
    }

    private fun acceptToken(json: JSONObject, expected: ProfileBinding? = null): ClientToken {
        val value = parseToken(json)
        // Stored and saved in one critical section, so a sign-out can never be undone by a late save.
        session.accept(value, expected) { tokenStore.save(serverOrigin, it) }
        return value
    }

    private fun parseToken(json: JSONObject): ClientToken {
        return ClientToken(
            accessToken = json.getString("access_token"),
            refreshToken = json.getString("refresh_token"),
            expiresAtEpochSeconds = System.currentTimeMillis() / 1000 + json.getLong("expires_in"),
            scope = json.getString("scope"),
            deviceId = json.getString("device_id"),
            profileId = json.getString("profile_id"),
        )
    }

    private fun openConnection(
        origin: String,
        path: String,
        method: String,
        bearer: String?,
        body: JSONObject? = null,
        bytes: ByteArray? = null,
    ): HttpURLConnection = (URL(addresses.resolve(path, origin) ?: error("A request path is required.")).openConnection() as HttpURLConnection).apply {
        requestMethod = method
        connectTimeout = 15_000
        readTimeout = 30_000
        setRequestProperty("Accept", "application/json")
        bearer?.let { setRequestProperty("Authorization", "Bearer $it") }
        if (path == ClientRoutes.VIEW_BACKUP || path == ClientRoutes.VIEW_BACKUP_PROGRESS || path.startsWith(ClientRoutes.VIEW_TRANSFERS)) {
            instanceFollowRedirects = false
        }
        if (bytes != null) {
            doOutput = true
            setFixedLengthStreamingMode(bytes.size)
            setRequestProperty("Content-Type", "application/octet-stream")
            outputStream.use { it.write(bytes) }
        } else if (body != null) {
            doOutput = true
            setRequestProperty("Content-Type", "application/json; charset=utf-8")
            outputStream.use { it.write(body.toString().toByteArray(Charsets.UTF_8)) }
        }
    }

    private fun checkResponse(connection: HttpURLConnection) {
        if (connection.responseCode in 200..299) return
        val body = connection.errorStream?.bufferedReader()?.use { it.readText() }.orEmpty()
        throw TuvimaHttpException(connection.responseCode, body)
    }

    private fun parseDisplayPage(json: JSONObject): DisplayPage = DisplayPage(
        key = json.optString("key"),
        title = json.optString("title", "Library"),
        subtitle = json.optionalString("subtitle"),
        shelves = json.optJSONArray("shelves")?.objects(::parseShelf).orEmpty(),
    )

    private fun parseShelf(json: JSONObject): DisplayShelf = parseDisplayShelf(json, ::absolute)

    private fun parseCard(json: JSONObject): DisplayCard = parseDisplayCard(json, ::absolute)

    /** A server path as an absolute URL on the address in use now (parsed models carry these; [resolveUrl] fixes stale ones). */
    private fun absolute(path: String?): String? = addresses.resolve(path)

    private companion object {
        const val DEVICE_GRANT = "urn:ietf:params:oauth:grant-type:device_code"
        const val HTTP_RANGE_NOT_SATISFIABLE = 416
        const val DISCOVERY_PATH = "/.well-known/tuvima"
        const val TAG = "TuvimaClient"

        /** Budget on top of the connection timeouts for the whole address check, which name resolution can otherwise exceed. */
        const val PROBE_GRACE_MS = 500L

        /** After a check that found nothing better, requests failing in the same moment do not each repeat it. */
        const val RECHECK_COOLDOWN_MS = 5_000L

        fun encode(value: String): String = URLEncoder.encode(value, StandardCharsets.UTF_8.toString())
    }
}

internal fun <T> JSONArray.objects(mapper: (JSONObject) -> T): List<T> = buildList {
    for (index in 0 until length()) optJSONObject(index)?.let { add(mapper(it)) }
}
