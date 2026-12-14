package com.tuvima.library.core

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

class WatchTogetherChatKeeperTest {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val engine = FakeChatEngine()
    private val client = Any()
    private val keeper = WatchTogetherChatKeeper(scope, FakeChatSockets())

    @After
    fun tearDown() = scope.cancel()

    @Test
    fun theSameProfileOnTheSameClientKeepsTheSameChat() {
        assertSame(keeper.controller(client, "p1") { engine }, keeper.controller(client, "p1") { engine })
    }

    @Test
    fun anotherProfileGetsAFreshChatAndTheOldOneIsClosedWithItsPass() = runBlocking {
        val first = keeper.controller(client, "p1") { engine }
        first.follow("session-1")
        assertTrue(!first.state.value.hidden)
        val second = keeper.controller(client, "p2") { engine }
        assertNotSame(first, second)
        // The first chat was closed: nothing of it is left to draw.
        assertTrue(first.state.value.hidden)
        assertEquals(null, second.state.value.status)
    }

    @Test
    fun anAppThatDoesNotKnowWhereTuvimaIdIsOffersNoCode() = runBlocking {
        engine.card = chatCard(agreed = true)
        val chat = keeper.controller(client, "p1") { engine }
        chat.follow("session-1")
        chat.openPanel()
        assertEquals(ChatSignInState.Unavailable, chat.state.value.signIn)
    }

    @Test
    fun anAppTheEngineHasToldWhereTuvimaIdIsAsksItForACode() = runBlocking {
        val asked = mutableListOf<String>()
        val http = object : TuvimaIdHttp {
            override suspend fun get(url: String): TuvimaIdReply {
                asked.add(url)
                return TuvimaIdReply(404, "")
            }

            override suspend fun postForm(url: String, fields: Map<String, String>) = TuvimaIdReply(404, "")
        }
        engine.status = WatchTogetherCall.Ok(chatStatus(tuvimaIdAddress = "https://id.example/", tuvimaIdClientId = "tuvima-library"))
        engine.card = chatCard(agreed = true)
        val chat = WatchTogetherChatKeeper(scope, FakeChatSockets(), http).controller(client, "p1") { engine }
        chat.follow("session-1")
        chat.openPanel()
        until("Tuvima ID was asked") { asked.isNotEmpty() }
        assertTrue(asked.single().startsWith("https://id.example/"))
    }
}
