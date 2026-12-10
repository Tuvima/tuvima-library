package com.tuvima.library.core

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException

/** The app's own sign-in for chat (spec watch-together-v5 D38; contract 14.4): the device flow with scope `rooms`, against a stand-in for Tuvima ID. */
class TuvimaIdDeviceSignInTest {
    private class FakeId : TuvimaIdHttp {
        var discovery = """{"issuer":"https://id.example/","device_authorization_endpoint":"https://id.example/connect/device","token_endpoint":"https://id.example/connect/token"}"""
        var deviceReply = TuvimaIdReply(
            200,
            """{"device_code":"dev-1","user_code":"KQ7M-4TXD","verification_uri":"https://id.example/link","verification_uri_complete":"https://id.example/link?code=KQ7M-4TXD","expires_in":600,"interval":5}""",
        )
        val tokenReplies = ArrayDeque<TuvimaIdReply>()
        var tokenThrows = 0
        val gets = mutableListOf<String>()
        val posts = mutableListOf<Pair<String, Map<String, String>>>()

        override suspend fun get(url: String): TuvimaIdReply {
            gets.add(url)
            return TuvimaIdReply(200, discovery)
        }

        override suspend fun postForm(url: String, fields: Map<String, String>): TuvimaIdReply {
            posts.add(url to fields)
            if (url.endsWith("/device")) return deviceReply
            if (tokenThrows > 0) {
                tokenThrows -= 1
                throw IOException("dropped")
            }
            return tokenReplies.removeFirst()
        }
    }

    private val id = FakeId()
    private var clock = 1_000_000L
    private val sleeps = mutableListOf<Long>()

    private fun flow(clientId: String = "tuvima-library") = TuvimaIdDeviceSignIn(
        id,
        TuvimaIdAddress("https://id.example/", clientId),
        nowMs = { clock },
        sleep = {
            sleeps.add(it)
            clock += it
        },
    )

    private fun pending() = TuvimaIdReply(400, """{"error":"authorization_pending"}""")

    @Test
    fun theCodeIsAskedForAsLibrarysAppWithScopeRoomsOnlyAtTheAddressTheDiscoveryDocumentNames() = runBlocking {
        val start = flow().start() as DeviceCodeStart.Started
        assertEquals("https://id.example/.well-known/openid-configuration", id.gets.single())
        val (url, fields) = id.posts.single()
        assertEquals("https://id.example/connect/device", url)
        assertEquals(mapOf("client_id" to "tuvima-library", "scope" to "rooms"), fields)
        assertEquals("KQ7M-4TXD", start.code.userCode)
        assertEquals("https://id.example/link", start.code.verificationUri)
        assertEquals(clock + 600_000L, start.code.expiresAtMs)
    }

    @Test
    fun anAddressOnAnotherSiteIsNeverAsked() = runBlocking {
        id.discovery = """{"device_authorization_endpoint":"https://evil.example/connect/device","token_endpoint":"https://id.example/connect/token"}"""
        assertEquals(DeviceCodeStart.Unavailable, flow().start())
        assertTrue(id.posts.isEmpty())
    }

    @Test
    fun anAnswerThatIsNotACodeIsUnavailable() = runBlocking {
        id.deviceReply = TuvimaIdReply(400, """{"error":"invalid_client"}""")
        assertEquals(DeviceCodeStart.Unavailable, flow().start())
        id.deviceReply = TuvimaIdReply(200, "not json")
        assertEquals(DeviceCodeStart.Unavailable, flow().start())
    }

    @Test
    fun theTokenIsPolledAtTheIntervalUntilTheCodeIsApprovedAndThePassLastsSixHours() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenReplies.addAll(listOf(pending(), pending(), TuvimaIdReply(200, """{"access_token":"the-pass","token_type":"Bearer","expires_in":21600,"scope":"rooms"}""")))
        val result = signIn.awaitApproval(start.code) as DeviceSignInResult.Approved
        assertEquals("the-pass", result.pass)
        assertEquals(listOf(5_000L, 5_000L, 5_000L), sleeps)
        assertEquals(clock + 0L, result.expiresAtMs - 21_600_000L)
        val poll = id.posts.last().second
        assertEquals("urn:ietf:params:oauth:grant-type:device_code", poll["grant_type"])
        assertEquals("dev-1", poll["device_code"])
        assertEquals("tuvima-library", poll["client_id"])
    }

    @Test
    fun slowDownAddsFiveSecondsToEveryLaterWait() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenReplies.addAll(
            listOf(TuvimaIdReply(400, """{"error":"slow_down"}"""), pending(), TuvimaIdReply(200, """{"access_token":"p","expires_in":21600}""")),
        )
        signIn.awaitApproval(start.code)
        assertEquals(listOf(5_000L, 10_000L, 10_000L), sleeps)
    }

    @Test
    fun sayingNoAtTuvimaIdEndsItWithoutAPass() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenReplies.add(TuvimaIdReply(400, """{"error":"access_denied"}"""))
        assertEquals(DeviceSignInResult.Denied, signIn.awaitApproval(start.code))
    }

    @Test
    fun anExpiredTokenAnswerAndACodeThatRunsOutBothEndAsExpired() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenReplies.add(TuvimaIdReply(400, """{"error":"expired_token"}"""))
        assertEquals(DeviceSignInResult.Expired, signIn.awaitApproval(start.code))

        val slow = flow()
        val next = slow.start() as DeviceCodeStart.Started
        repeat(200) { id.tokenReplies.add(pending()) }
        assertEquals(DeviceSignInResult.Expired, slow.awaitApproval(next.code))
    }

    @Test
    fun aDroppedConnectionWhileWaitingIsNotTheEnd() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenThrows = 1
        id.tokenReplies.add(TuvimaIdReply(200, """{"access_token":"p","expires_in":21600}"""))
        assertTrue(signIn.awaitApproval(start.code) is DeviceSignInResult.Approved)
    }

    @Test
    fun anUnexpectedAnswerEndsItAsFailed() = runBlocking {
        val signIn = flow()
        val start = signIn.start() as DeviceCodeStart.Started
        id.tokenReplies.add(TuvimaIdReply(400, """{"error":"invalid_client"}"""))
        assertEquals(DeviceSignInResult.Failed, signIn.awaitApproval(start.code))
    }

    @Test
    fun thePassIsHeldInMemoryForSixHoursThenForgottenButRememberedAsEnded() {
        var now = 0L
        val holder = ChatPassHolder { now }
        assertNull(holder.current())
        assertFalse(holder.ended())
        holder.set("pass", 21_600_000L)
        assertEquals("pass", holder.current())
        now = 21_599_999L
        assertEquals("pass", holder.current())
        now = 21_600_000L
        assertNull(holder.current())
        assertTrue(holder.ended())
        holder.clear()
        assertFalse(holder.ended())
    }
}
