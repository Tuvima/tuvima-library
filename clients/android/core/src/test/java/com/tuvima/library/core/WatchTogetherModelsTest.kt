package com.tuvima.library.core

import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException

/** The Watch Together wire shapes, written the way the Engine's contract (WatchTogetherContracts.cs) serializes them. */
class WatchTogetherModelsTest {
    private val session = """
        {
          "sessionId": "5f1d2c3b-0000-4000-8000-000000000001",
          "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1",
          "workId": "5f1d2c3b-0000-4000-8000-0000000000b1",
          "state": "playing",
          "positionSeconds": 61.5,
          "rate": 1.25,
          "serverTimeUtc": "2026-12-10T10:00:00+00:00",
          "version": 7,
          "hostOnlyControl": true,
          "waitingForProfileId": null,
          "members": [
            { "profileId": "p-1", "displayName": "Maya", "avatarColor": "#8852FC", "isHost": true, "isBuffering": false, "isBehind": false },
            { "profileId": "p-2", "displayName": "Jordan", "avatarColor": null, "isHost": false, "isBuffering": true, "isBehind": true }
          ],
          "lastAction": { "profileId": "p-1", "displayName": "Maya", "action": "pause", "atUtc": "2026-12-10T10:00:00+00:00" },
          "extraFieldFromANewerEngine": 1
        }
    """.trimIndent()

    @Test
    fun aSessionReadsEveryFieldTheAppUses() {
        val room = parseWatchTogetherSession(JSONObject(session))
        assertEquals("5f1d2c3b-0000-4000-8000-000000000001", room.sessionId)
        assertEquals("5f1d2c3b-0000-4000-8000-0000000000a1", room.assetId)
        assertEquals("5f1d2c3b-0000-4000-8000-0000000000b1", room.workId)
        assertEquals(WatchTogetherPlayStates.PLAYING, room.state)
        assertEquals(61.5, room.positionSeconds, 0.0)
        assertEquals(1.25, room.rate, 0.0)
        assertEquals(7L, room.version)
        assertTrue(room.hostOnlyControl)
        assertNull(room.waitingForProfileId)
        assertEquals(listOf("Maya", "Jordan"), room.members.map { it.displayName })
        assertTrue(room.members[0].isHost)
        assertTrue(room.members[1].isBehind)
        assertEquals("pause", room.lastAction?.action)
    }

    @Test
    fun aSessionWithNoWorkIdOrEmptyGuidHasNoWorkId() {
        val empty = JSONObject(session).put("workId", "00000000-0000-0000-0000-000000000000")
        assertNull(parseWatchTogetherSession(empty).workId)
        val missing = JSONObject(session).apply { remove("workId") }
        assertNull(parseWatchTogetherSession(missing).workId)
    }

    @Test
    fun aSessionMissingItsOptionalPartsStillReadsWithTheEnginesDefaults() {
        val room = parseWatchTogetherSession(JSONObject("""{ "sessionId": "s", "assetId": "a" }"""))
        assertEquals(WatchTogetherPlayStates.PAUSED, room.state)
        assertEquals(1.0, room.rate, 0.0)
        assertTrue(room.members.isEmpty())
        assertNull(room.lastAction)
    }

    @Test
    fun invitationsReadTheirHostAndTime() {
        val list = parseWatchTogetherInvites(
            JSONObject(
                """{ "invites": [ { "sessionId": "s1", "assetId": "a1", "workId": null, "hostDisplayName": "Maya", "invitedAtUtc": "2026-12-10T10:00:00Z" } ] }""",
            ),
        )
        assertEquals(1, list.size)
        assertEquals("Maya", list[0].hostDisplayName)
        assertNull(list[0].workId)
        assertEquals(OfflineLogic.parseIsoMillis("2026-12-10T10:00:00Z"), list[0].invitedAtMs)
    }

    @Test
    fun noInvitationsReadsAsAnEmptyList() {
        assertTrue(parseWatchTogetherInvites(JSONObject("{}")).isEmpty())
    }

    @Test
    fun adviceReadsItsActionTargetAndVersion() {
        val advice = parseWatchTogetherAdvice(
            JSONObject(
                """{ "action": "seek", "targetPositionSeconds": 100.25, "speedFactor": 1.05, "driftSeconds": -4.5, "showCatchingUp": true,""" +
                    """ "suggestLowerQuality": false, "state": "playing", "rate": 1.0, "version": 12 }""",
            ),
        )
        assertEquals(WatchTogetherAdviceKinds.SEEK, advice.action)
        assertEquals(100.25, advice.targetPositionSeconds, 0.0)
        assertEquals(-4.5, advice.driftSeconds, 0.0)
        assertTrue(advice.showCatchingUp)
        assertFalse(advice.suggestLowerQuality)
        assertEquals(12L, advice.version)
    }

    @Test
    fun aControlRequestSendsOnlyWhatTheActionNeeds() {
        val seek = WatchTogetherControl(WatchTogetherControlActions.SEEK, positionSeconds = 90.5).toJson()
        assertEquals("seek", seek.getString("action"))
        assertEquals(90.5, seek.getDouble("positionSeconds"), 0.0)
        assertFalse(seek.has("rate"))
        assertFalse(seek.has("assetId"))

        val pause = WatchTogetherControl(WatchTogetherControlActions.PAUSE).toJson()
        assertEquals(setOf("action"), pause.keys().asSequence().toSet())
    }

    @Test
    fun aTitleChangeSendsTheWorkIdOnlyWhenItIsAGuid() {
        val withGuid = WatchTogetherControl(
            WatchTogetherControlActions.CHANGE_TITLE, assetId = "asset-b", workId = "5f1d2c3b-0000-4000-8000-0000000000b1",
        ).toJson()
        assertEquals("5f1d2c3b-0000-4000-8000-0000000000b1", withGuid.getString("workId"))

        val notAGuid = WatchTogetherControl(WatchTogetherControlActions.CHANGE_TITLE, assetId = "asset-b", workId = "tt12345").toJson()
        assertFalse(notAGuid.has("workId"))
        assertEquals("asset-b", notAGuid.getString("assetId"))
    }

    @Test
    fun aReportNeverSendsANegativePosition() {
        val body = watchTogetherReportBody(-3.0, isBuffering = true)
        assertEquals(0.0, body.getDouble("positionSeconds"), 0.0)
        assertTrue(body.getBoolean("isBuffering"))
    }

    @Test
    fun idsAreComparedWithoutCase() {
        assertTrue(WatchTogetherIds.same("ABCDEF00-0000-4000-8000-000000000001", "abcdef00-0000-4000-8000-000000000001"))
        assertFalse(WatchTogetherIds.same(null, "a"))
        assertFalse(WatchTogetherIds.same("a", null))
    }

    @Test
    fun aRefusalKeepsTheEnginesCodeAndSentence() {
        val call = WatchTogetherCalls.fromHttp(
            403,
            """{ "title": "Access denied.", "status": 403, "detail": "Ask a parent to let this profile join.", "code": "kid-not-allowed" }""",
        )
        assertEquals(WatchTogetherCall.Refused(WatchTogetherRefusals.KID_NOT_ALLOWED, "Ask a parent to let this profile join."), call)
    }

    @Test
    fun aRefusalWithNoCodeStillSaysWhichOfTheTwoItWas() {
        assertEquals(
            WatchTogetherRefusals.NOT_FOUND,
            (WatchTogetherCalls.fromHttp(404, "{}") as WatchTogetherCall.Refused).code,
        )
        assertEquals(
            WatchTogetherRefusals.FULL,
            (WatchTogetherCalls.fromHttp(409, "") as WatchTogetherCall.Refused).code,
        )
        val bad = WatchTogetherCalls.fromHttp(400, "not json") as WatchTogetherCall.Refused
        assertEquals(WatchTogetherRefusals.UNAVAILABLE, bad.code)
        assertEquals(WatchTogetherCalls.UNAVAILABLE_MESSAGE, bad.message)
    }

    @Test
    fun aServerErrorIsTheEngineBeingDownNotARefusal() {
        assertTrue(WatchTogetherCalls.fromHttp(500, "") is WatchTogetherCall.Down)
        assertTrue(WatchTogetherCalls.fromHttp(401, "") is WatchTogetherCall.Down)
    }

    @Test
    fun aCallThatThrowsBecomesAnAnswerInsteadOfEscaping() = runBlocking {
        val refused = watchTogetherCall<Int> { throw TuvimaHttpException(404, """{ "detail": "Gone." }""") }
        assertEquals(WatchTogetherCall.Refused(WatchTogetherRefusals.NOT_FOUND, "Gone."), refused)
        assertTrue(watchTogetherCall<Int> { throw IOException("offline") } is WatchTogetherCall.Down)
        assertTrue(watchTogetherCall<Int> { throw org.json.JSONException("bad") } is WatchTogetherCall.Down)
        assertTrue(watchTogetherCall<Int> { throw SessionRevokedException() } is WatchTogetherCall.Down)
        assertTrue(watchTogetherCall<Int> { error("This device is not paired.") } is WatchTogetherCall.Down)
        assertEquals(WatchTogetherCall.Ok(5), watchTogetherCall { 5 })
    }

    @Test
    fun aCancelledCallIsNeverSwallowed() {
        val cancelled = runCatching {
            runBlocking { watchTogetherCall<Int> { throw kotlinx.coroutines.CancellationException("stop") } }
        }.exceptionOrNull()
        assertTrue(cancelled is kotlinx.coroutines.CancellationException)
    }

    @Test
    fun theRoutesStayInsideApiV1() {
        val id = "5f1d2c3b-0000-4000-8000-000000000001"
        assertEquals("/api/v1/watch-together/invites", ClientRoutes.WATCH_TOGETHER_INVITES)
        assertEquals("/api/v1/watch-together/sessions/$id", ClientRoutes.watchTogetherSession(id))
        assertEquals("/api/v1/watch-together/sessions/$id/join", ClientRoutes.watchTogetherJoin(id))
        assertEquals("/api/v1/watch-together/sessions/$id/decline", ClientRoutes.watchTogetherDecline(id))
        assertEquals("/api/v1/watch-together/sessions/$id/leave", ClientRoutes.watchTogetherLeave(id))
        assertEquals("/api/v1/watch-together/sessions/$id/control", ClientRoutes.watchTogetherControl(id))
        assertEquals("/api/v1/watch-together/sessions/$id/report", ClientRoutes.watchTogetherReport(id))
    }
}
