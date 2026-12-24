package com.tuvima.library.mobile

import android.app.Application
import android.os.Build
import com.tuvima.library.core.DeviceAudio
import com.tuvima.library.core.ClientCapabilities
import com.tuvima.library.core.NetworkChangeWatcher
import com.tuvima.library.core.PreferencesServerAddressStore
import com.tuvima.library.core.SecureTokenStore
import com.tuvima.library.core.StorageCap
import com.tuvima.library.core.OkHttpChatSocketFactory
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.WatchTogetherChatController
import com.tuvima.library.core.WatchTogetherChatKeeper
import com.tuvima.library.core.WatchTogetherRoom
import com.tuvima.library.core.watchTogetherApi
import com.tuvima.library.core.watchTogetherChatApi
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow

class TuvimaMobileApplication : Application() {
    internal val cameraBackup by lazy { CameraBackup(this) }

    @Volatile
    var client: TuvimaClient? = null
        private set

    override fun onCreate() {
        super.onCreate()
        savedServer()?.let(::connect)
        // Home or outside address: move to whichever answers whenever the phone changes network (Wi-Fi to mobile data and back).
        NetworkChangeWatcher(this, CoroutineScope(SupervisorJob() + Dispatchers.Default)) {
            client?.refreshServerAddress()
        }.start()
    }

    /** Set when the Engine revoked this device's sign-in; the shell then returns to pairing and clears the flag. */
    internal val sessionRevoked = MutableStateFlow(false)

    fun connect(serverAddress: String): TuvimaClient {
        client?.takeIf { it.isPaired() && serverAddress == savedServer() }?.let { return it }
        if (serverAddress != savedServer() && cameraBackup.policy.value != null) cameraBackup.clear()
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putString("server", serverAddress).apply()
        return TuvimaClient(
            serverAddress = serverAddress,
            clientId = "tuvima-mobile",
            clientName = "Library for Android",
            clientVersion = BuildConfig.VERSION_NAME,
            deviceName = Build.MODEL,
            deviceClass = "mobile",
            capabilities = ClientCapabilities(
                containers = listOf("mp4", "m4a", "mp3", "ogg", "webm", "mpegts", "mkv", "m4v"),
                subtitleFormats = listOf("webvtt", "vtt", "srt"),
                videoCodecs = listOf("h264", "hevc", "vp9", "av1"),
                audioCodecs = DeviceAudio.playable(this, listOf("aac", "mp3", "flac", "opus", "vorbis", "ac3", "eac3")),
                maxWidth = 3840,
                maxHeight = 2160,
                maxAudioChannels = 8,
                supportsHdr = true,
                supportsPlaybackSpeed = true,
                supportsOfflineDownloads = true,
            ),
            tokenStore = SecureTokenStore(this),
            addressStore = PreferencesServerAddressStore(this),
        ).also { created ->
            // A revoked device behaves like a sign-out: the client has already cleared its tokens; the downloads and
            // unsent records of every person on this phone go with it, then the app returns to pairing.
            created.onSessionRevoked = {
                if (client === created) cameraBackup.clear()
                offline.clearAll()
                sessionRevoked.value = true
            }
            client = created
        }
    }

    fun savedServer(): String? = getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getString("server", null)

    /** Whether the person ticked "photos and videos" before pairing. Off unless they opt in. */
    fun photosOptIn(): Boolean = getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getBoolean("photos_opt_in", false)

    fun backupOptIn(): Boolean = getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getBoolean("backup_opt_in", false)

    fun setPhotosOptIn(value: Boolean, backup: Boolean) {
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putBoolean("backup_opt_in", value && backup).apply()
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putBoolean("photos_opt_in", value).apply()
    }

    /** How many bytes offline downloads may use on this phone; new downloads are blocked once it is reached. */
    fun storageCapBytes(): Long =
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getLong("storage_cap_bytes", StorageCap.DEFAULT_BYTES)

    var chargeForAudio: Boolean
        get() = getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getBoolean("audio_charging", false)
        set(value) {
            getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putBoolean("audio_charging", value).apply()
        }

    var gainMode: String?
        get() = getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getString("music_gain", "off")
        set(value) {
            getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putString("music_gain", value).apply()
        }

    var audioDownloadProfile: String
        get() = com.tuvima.library.core.OfflineLogic.audioProfile(
            getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getString("downloads_audio", null),
        )
        set(value) {
            getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putString("downloads_audio", value).apply()
        }

    fun setStorageCapBytes(bytes: Long) {
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putLong("storage_cap_bytes", bytes).apply()
    }

    /** True when downloads wait for an unmetered connection (home Wi-Fi) instead of using mobile data. Off by default. */
    fun wifiOnlyDownloads(): Boolean =
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).getBoolean("downloads_wifi_only", false)

    fun setWifiOnlyDownloads(value: Boolean) {
        getSharedPreferences("tuvima_mobile", MODE_PRIVATE).edit().putBoolean("downloads_wifi_only", value).apply()
    }

    // The service runs in this process. Pass a single-use token across Binder, never a large playlist.
    private data class PendingQueue(
        val token: String,
        val binding: com.tuvima.library.core.ProfileBinding?,
        val request: com.tuvima.library.core.PlayQueueRequest,
    )
    private var pendingQueue: PendingQueue? = null
    @Volatile internal var queueGeneration = 0L
        private set

    @Synchronized internal fun stopFillingQueue() {
        pendingQueue = null
        queueGeneration++
    }

    @Synchronized internal fun offerQueue(request: com.tuvima.library.core.PlayQueueRequest): String {
        val token = java.util.UUID.randomUUID().toString()
        // A pending request must not truncate the playing queue or its checkpoint.
        pendingQueue = PendingQueue(token, client?.profileBinding(), request)
        return token
    }

    @Synchronized internal fun takeQueue(token: String?): com.tuvima.library.core.PlayQueueRequest? {
        val pending = pendingQueue ?: return null
        if (token != pending.token) return null
        pendingQueue = null
        return pending.request.takeIf { pending.binding != null && pending.binding == client?.profileBinding() }
    }

    /** Offline downloads: the queue, the local files and the reports back to the Engine. */
    internal val offline: OfflineDownloads by lazy { OfflineDownloads(this) }

    /** What this phone keeps for each person while they play (skip seconds, Autoplay, speed, subtitles): the Engine has no write route for these. */
    internal val playerChoices: PhoneDeviceStore by lazy { PhoneDeviceStore(this) }

    /** The scope the video screen leaves a Watch Together room in when it closes (the screen's own scope is gone by then). */
    internal val togetherScope by lazy { CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate) }

    private var togetherRoom: WatchTogetherRoom? = null
    private var togetherClient: TuvimaClient? = null

    /**
     * The one Watch Together room this phone is in, and the invitations waiting for the person (spec watch-together-v5 WP4). One per paired
     * client, shared by the shell (which finds invitations and joins) and the video screen (which keeps in step); call it on the main thread.
     */
    internal fun together(client: TuvimaClient): WatchTogetherRoom {
        togetherRoom?.takeIf { togetherClient === client }?.let { return it }
        return WatchTogetherRoom(client.watchTogetherApi(), activeProfileId = { client.currentProfileId() }).also {
            togetherRoom = it
            togetherClient = client
        }
    }

    // Watch Together chat (spec watch-together-v5 WP8): one chat for the profile in use, in memory only (no chat and no chat pass is ever stored).
    // Where Tuvima ID is and which app the device sign-in code is for come from the Engine's chat status; until it gives them the panel says
    // "Chat is unavailable" in place of the code.
    private val chatKeeper by lazy { WatchTogetherChatKeeper(togetherScope, OkHttpChatSocketFactory()) }

    /** The chat for the signed-in profile (a different profile gets a new one, with no pass). Call it on the main thread. */
    internal fun chat(client: TuvimaClient): WatchTogetherChatController =
        chatKeeper.controller(client, client.currentProfileId()) { client.watchTogetherChatApi() }

    /** The music and audiobook screens' hold on the media service: the mini player, the Now playing screen and every Play on a song or book. */
    internal val audio: AudioPlayerHost by lazy { AudioPlayerHost(this) }
}
