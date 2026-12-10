package com.tuvima.library.core

import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.util.concurrent.TimeUnit

// The real WebSocket for chat (spec watch-together-v5, WP8): OkHttp (Apache 2.0), the one library added for it. It opens the address the Engine's
// seat ticket named (`wss://.../v1/rooms`, or `ws://` to a local run) and nothing else, sends and receives text frames only, and reports to the
// listener. It never logs a frame, a ticket or a pass.

class OkHttpChatSocketFactory : WatchTogetherChatSocketFactory {
    // Private, so the apps that call this never need OkHttp's own types on their class path.
    private val client: OkHttpClient = OkHttpClient.Builder()
        // A room can be quiet for a long time: no read timeout, and a ping keeps a dead connection from looking alive.
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .pingInterval(30, TimeUnit.SECONDS)
        .build()

    override fun open(address: String, listener: WatchTogetherChatSocketListener): WatchTogetherChatSocket {
        // OkHttp reads a ws:// or wss:// address as http:// or https://, and refuses anything it cannot parse (IllegalArgumentException).
        val request = Request.Builder().url(address).build()
        val socket = client.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) = listener.onOpen()

                override fun onMessage(webSocket: WebSocket, text: String) = listener.onMessage(text)

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(NORMAL_CLOSE, null)
                    listener.onClosed()
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) = listener.onClosed()

                // The close is the answer: the owner decides whether to retry. The failure's own text is not kept.
                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) = listener.onClosed()
            },
        )
        return object : WatchTogetherChatSocket {
            override fun send(text: String): Boolean = socket.send(text)

            override fun close() {
                socket.close(NORMAL_CLOSE, null)
            }
        }
    }

    private companion object {
        const val NORMAL_CLOSE = 1000
    }
}
