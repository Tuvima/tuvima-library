package com.tuvima.library.core

/**
 * The Engine's five chat calls, as an interface so the chat can be driven (and tested) without a network. They answer like the room's own
 * calls ([WatchTogetherCall]): `Ok`, `Refused` with the Engine's code (see [WatchTogetherChatErrors]) or `Down`. A 503 ("chat is unavailable",
 * the chat service could not be asked) arrives as `Down`: the quiet "Chat is unavailable" and worth asking again later. Chat text is never in
 * any of them.
 */
interface WatchTogetherChatApi {
    suspend fun status(sessionId: String): WatchTogetherCall<WatchTogetherChatStatus>

    suspend fun setChat(sessionId: String, on: Boolean): WatchTogetherCall<WatchTogetherChatStatus>

    suspend fun seat(sessionId: String): WatchTogetherCall<WatchTogetherChatSeat>

    suspend fun card(): WatchTogetherCall<WatchTogetherChatCard>

    suspend fun setCardAgreed(agreed: Boolean): WatchTogetherCall<WatchTogetherChatCard>
}

/** The chat calls through this paired app's authenticated client. */
fun TuvimaClient.watchTogetherChatApi(): WatchTogetherChatApi = object : WatchTogetherChatApi {
    override suspend fun status(sessionId: String): WatchTogetherCall<WatchTogetherChatStatus> =
        watchTogetherCall { watchTogetherChatStatus(sessionId) }

    override suspend fun setChat(sessionId: String, on: Boolean): WatchTogetherCall<WatchTogetherChatStatus> =
        watchTogetherCall { setWatchTogetherChat(sessionId, on) }

    override suspend fun seat(sessionId: String): WatchTogetherCall<WatchTogetherChatSeat> =
        watchTogetherCall { watchTogetherChatSeat(sessionId) }

    override suspend fun card(): WatchTogetherCall<WatchTogetherChatCard> =
        watchTogetherCall { watchTogetherChatCard() }

    override suspend fun setCardAgreed(agreed: Boolean): WatchTogetherCall<WatchTogetherChatCard> =
        watchTogetherCall { setWatchTogetherChatCard(agreed) }
}
