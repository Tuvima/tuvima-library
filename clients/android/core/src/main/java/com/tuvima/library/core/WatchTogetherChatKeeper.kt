package com.tuvima.library.core

import kotlinx.coroutines.CoroutineScope

/**
 * The one chat this app holds, for the profile that is signed in now (spec watch-together-v5 "the pass is held in memory only"). The chat pass
 * belongs to a person: a different profile (or a different paired client) gets a fresh controller and an empty pass, and the old chat is closed.
 * Where Tuvima ID is and which app the code is for come from the Engine's chat status (`tuvimaIdAddress`, `tuvimaIdClientId`); until it gives
 * both, the device sign-in cannot start and the panel says "Chat is unavailable" instead of showing a code.
 */
class WatchTogetherChatKeeper(
    private val scope: CoroutineScope,
    private val sockets: WatchTogetherChatSocketFactory,
    private val http: TuvimaIdHttp = UrlConnectionTuvimaIdHttp(),
    private val nowMs: () -> Long = System::currentTimeMillis,
) {
    private var current: WatchTogetherChatController? = null
    private var currentClient: Any? = null
    private var currentProfile: String? = null

    /**
     * The chat for the paired [client] (any object that stays the same while the app is signed in) and the profile in use. [api] is only asked
     * for when a new chat is made. Call it on the main thread.
     */
    fun controller(client: Any, profileId: String?, api: () -> WatchTogetherChatApi): WatchTogetherChatController {
        current?.takeIf { currentClient === client && currentProfile == profileId }?.let { return it }
        current?.close()
        val pass = ChatPassHolder(nowMs)
        return WatchTogetherChatController(
            api(), pass, null, sockets, scope, nowMs,
            signInAt = { address -> TuvimaIdDeviceSignIn(http, address, nowMs) },
        ).also {
            current = it
            currentClient = client
            currentProfile = profileId
        }
    }
}
