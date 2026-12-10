package com.tuvima.library.tv

import android.app.Application
import android.os.Build
import com.tuvima.library.core.DeviceAudio
import com.tuvima.library.core.ClientCapabilities
import com.tuvima.library.core.NetworkChangeWatcher
import com.tuvima.library.core.PreferencesServerAddressStore
import com.tuvima.library.core.SecureTokenStore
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

class TuvimaTvApplication : Application() {
    var client: TuvimaClient? = null
        private set

    /** Row density and Reduce animation, kept on this television only. */
    val displayStore: TvDisplayStore by lazy { TvDisplayStore(this) }

    override fun onCreate() {
        super.onCreate()
        // Home or outside address: move to whichever answers whenever the television changes network.
        NetworkChangeWatcher(this, CoroutineScope(SupervisorJob() + Dispatchers.Default)) {
            client?.refreshServerAddress()
        }.start()
    }

    /** The scope the player screen leaves a Watch Together room in when it closes (the screen's own scope is gone by then). */
    internal val togetherScope by lazy { CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate) }

    private var togetherRoom: WatchTogetherRoom? = null
    private var togetherClient: TuvimaClient? = null

    /**
     * The one Watch Together room this television is in, and the invitations waiting for the person (spec watch-together-v5 WP5). One per
     * paired client, shared by the browsing screens (which find invitations and join) and the player (which keeps in step); call it on the
     * main thread.
     */
    internal fun together(client: TuvimaClient): WatchTogetherRoom {
        togetherRoom?.takeIf { togetherClient === client }?.let { return it }
        return WatchTogetherRoom(client.watchTogetherApi(), activeProfileId = { client.currentProfileId() }).also {
            togetherRoom = it
            togetherClient = client
        }
    }

    // Watch Together chat (spec watch-together-v5 WP10): one chat for the profile in use, in memory only. A television reads and reacts, never writes.
    // Where Tuvima ID is and which app the device sign-in code is for come from the Engine's chat status; until it gives them the overlay says
    // "Chat is unavailable" in place of the code.
    private val chatKeeper by lazy { WatchTogetherChatKeeper(togetherScope, OkHttpChatSocketFactory()) }

    /** The chat for the signed-in profile (a different profile gets a new one, with no pass). Call it on the main thread. */
    internal fun chat(client: TuvimaClient): WatchTogetherChatController =
        chatKeeper.controller(client, client.currentProfileId()) { client.watchTogetherChatApi() }

    fun connect(serverAddress: String): TuvimaClient {
        getSharedPreferences("tuvima_tv", MODE_PRIVATE).edit().putString("server", serverAddress).apply()
        return TuvimaClient(
            serverAddress = serverAddress,
            clientId = "tuvima-tv",
            clientName = "Library for Android TV",
            clientVersion = BuildConfig.VERSION_NAME,
            deviceName = Build.MODEL,
            deviceClass = "television",
            capabilities = ClientCapabilities(
                containers = listOf("mp4", "mpegts"),
                videoCodecs = listOf("h264", "hevc", "vp9", "av1"),
                audioCodecs = DeviceAudio.playable(this, listOf("aac", "ac3", "eac3", "opus")),
                maxWidth = 3840,
                maxHeight = 2160,
                maxAudioChannels = 8,
                supportsHdr = true,
            ),
            tokenStore = SecureTokenStore(this),
            addressStore = PreferencesServerAddressStore(this),
        ).also { client = it }
    }

    fun savedServer(): String? = getSharedPreferences("tuvima_tv", MODE_PRIVATE).getString("server", null)

    /** Whether the person ticked "photos and videos" before pairing. Off unless they opt in. */
    fun photosOptIn(): Boolean = getSharedPreferences("tuvima_tv", MODE_PRIVATE).getBoolean("photos_opt_in", false)

    fun setPhotosOptIn(value: Boolean) {
        getSharedPreferences("tuvima_tv", MODE_PRIVATE).edit().putBoolean("photos_opt_in", value).apply()
    }
}
