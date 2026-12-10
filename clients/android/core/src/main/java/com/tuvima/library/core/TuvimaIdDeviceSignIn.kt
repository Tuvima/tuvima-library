package com.tuvima.library.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URI
import java.net.URLEncoder

// The app's own sign-in for chat (spec watch-together-v5 D38; contract 14.4 "Or the app signs in for chat itself", ADR-0429): the device flow
// (RFC 8628) against Tuvima ID, as Library's app, with scope `rooms` only. The person approves a short code at Tuvima ID on any phone or
// computer, and the token that comes back is the chat pass: it lasts 6 hours, has no refresh token and signs the app in to no server. The pass is
// a bearer secret: it is held in memory only (see ChatPassHolder), sent to the room's first frame and nowhere else, and never stored or logged.
// A locally signed-in app (chat status "hidden") never calls this.

/** Where Tuvima ID is and which app the code is for. [issuerUrl] is the address as Tuvima ID publishes it (https, ending with a slash). */
data class TuvimaIdAddress(val issuerUrl: String, val clientId: String)

/** One reply from Tuvima ID. */
data class TuvimaIdReply(val status: Int, val body: String)

/** The few web calls the sign-in makes, as an interface so it is tested without a network. */
interface TuvimaIdHttp {
    suspend fun get(url: String): TuvimaIdReply

    /** POSTs [fields] as `application/x-www-form-urlencoded`. */
    suspend fun postForm(url: String, fields: Map<String, String>): TuvimaIdReply
}

/** The real one, over `HttpURLConnection` (no library). Only web addresses are opened, and a redirect is never followed. */
class UrlConnectionTuvimaIdHttp : TuvimaIdHttp {
    override suspend fun get(url: String): TuvimaIdReply = send(url, null)

    override suspend fun postForm(url: String, fields: Map<String, String>): TuvimaIdReply =
        send(url, fields.entries.joinToString("&") { (key, value) -> "${encode(key)}=${encode(value)}" })

    private suspend fun send(url: String, form: String?): TuvimaIdReply = withContext(Dispatchers.IO) {
        val address = URI(url).toURL()
        if (address.protocol != "https" && address.protocol != "http") throw IOException("Not a web address.")
        val connection = address.openConnection() as HttpURLConnection
        try {
            connection.requestMethod = if (form == null) "GET" else "POST"
            connection.connectTimeout = 15_000
            connection.readTimeout = 30_000
            connection.instanceFollowRedirects = false
            connection.setRequestProperty("Accept", "application/json")
            if (form != null) {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/x-www-form-urlencoded")
                connection.outputStream.use { it.write(form.toByteArray(Charsets.UTF_8)) }
            }
            val status = connection.responseCode
            val stream = if (status in 200..299) connection.inputStream else connection.errorStream
            TuvimaIdReply(status, stream?.bufferedReader()?.use { it.readText() }.orEmpty())
        } finally {
            connection.disconnect()
        }
    }

    private fun encode(value: String) = URLEncoder.encode(value, "UTF-8")
}

/** The code the person approves at Tuvima ID. [verificationUri] is the plain address to read out; [verificationUriComplete] has the code in it (a link or QR). */
data class DeviceCode(
    val userCode: String,
    val verificationUri: String,
    val verificationUriComplete: String?,
    val deviceCode: String,
    val expiresAtMs: Long,
    val intervalSeconds: Int,
)

sealed interface DeviceCodeStart {
    data class Started(val code: DeviceCode) : DeviceCodeStart

    /** Tuvima ID could not be reached, or answered something this app will not trust. */
    data object Unavailable : DeviceCodeStart
}

sealed interface DeviceSignInResult {
    /** [pass] is the chat pass; [expiresAtMs] is when it ends (6 hours after it was given). */
    data class Approved(val pass: String, val expiresAtMs: Long) : DeviceSignInResult

    /** The person said no at Tuvima ID. */
    data object Denied : DeviceSignInResult

    /** The code ran out before it was approved. */
    data object Expired : DeviceSignInResult

    /** Tuvima ID could not be reached for good, or answered something unexpected. */
    data object Failed : DeviceSignInResult
}

class TuvimaIdDeviceSignIn(
    private val http: TuvimaIdHttp,
    private val address: TuvimaIdAddress,
    private val nowMs: () -> Long = System::currentTimeMillis,
    private val sleep: suspend (Long) -> Unit = { delay(it) },
) {
    /** Reads Tuvima ID's discovery document and asks it for a code. Never throws (a failure is [DeviceCodeStart.Unavailable]). */
    suspend fun start(): DeviceCodeStart {
        try {
            val endpoints = discover() ?: return DeviceCodeStart.Unavailable
            val reply = http.postForm(
                endpoints.deviceAuthorization,
                mapOf("client_id" to address.clientId, "scope" to SCOPE),
            )
            if (reply.status !in 200..299) return DeviceCodeStart.Unavailable
            val json = JSONObject(reply.body)
            val userCode = json.optionalString("user_code") ?: return DeviceCodeStart.Unavailable
            val deviceCode = json.optionalString("device_code") ?: return DeviceCodeStart.Unavailable
            val verification = json.optionalString("verification_uri") ?: return DeviceCodeStart.Unavailable
            val expiresIn = json.optInt("expires_in", DEFAULT_CODE_SECONDS).takeIf { it > 0 } ?: DEFAULT_CODE_SECONDS
            val interval = json.optInt("interval", DEFAULT_INTERVAL_SECONDS).takeIf { it > 0 } ?: DEFAULT_INTERVAL_SECONDS
            lastTokenEndpoint = endpoints.token
            return DeviceCodeStart.Started(
                DeviceCode(userCode, verification, json.optionalString("verification_uri_complete"), deviceCode, nowMs() + expiresIn * 1000L, interval),
            )
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (unreachable: IOException) {
            return DeviceCodeStart.Unavailable
        } catch (unreadable: JSONException) {
            return DeviceCodeStart.Unavailable
        }
    }

    @Volatile
    private var lastTokenEndpoint: String? = null

    /** Polls until the person approves, says no, or the code runs out. Waits [DeviceCode.intervalSeconds] between asks (and 5 more after `slow_down`). */
    suspend fun awaitApproval(code: DeviceCode): DeviceSignInResult {
        val tokenEndpoint = lastTokenEndpoint ?: discover()?.token ?: return DeviceSignInResult.Failed
        var interval = code.intervalSeconds
        while (true) {
            if (nowMs() >= code.expiresAtMs) return DeviceSignInResult.Expired
            sleep(interval * 1000L)
            val reply = try {
                http.postForm(
                    tokenEndpoint,
                    mapOf("grant_type" to DEVICE_GRANT, "device_code" to code.deviceCode, "client_id" to address.clientId),
                )
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (hiccup: IOException) {
                // A dropped connection while waiting is not the end: the next ask tries again until the code runs out.
                continue
            }
            val json = try {
                JSONObject(reply.body)
            } catch (unreadable: JSONException) {
                return DeviceSignInResult.Failed
            }
            if (reply.status in 200..299) {
                val pass = json.optionalString("access_token") ?: return DeviceSignInResult.Failed
                val lifetime = json.optInt("expires_in", PASS_SECONDS).takeIf { it > 0 } ?: PASS_SECONDS
                return DeviceSignInResult.Approved(pass, nowMs() + lifetime * 1000L)
            }
            when (json.optString("error")) {
                "authorization_pending" -> Unit
                "slow_down" -> interval += SLOW_DOWN_SECONDS
                "access_denied" -> return DeviceSignInResult.Denied
                "expired_token" -> return DeviceSignInResult.Expired
                else -> return DeviceSignInResult.Failed
            }
        }
    }

    private class Endpoints(val deviceAuthorization: String, val token: String)

    /** The addresses come from `{issuer}.well-known/openid-configuration`, never hard-coded, and only on the issuer's own host. */
    private suspend fun discover(): Endpoints? {
        val issuer = address.issuerUrl.trim().takeIf { it.startsWith("https://") || it.startsWith("http://") } ?: return null
        val base = if (issuer.endsWith("/")) issuer else "$issuer/"
        val reply = http.get(base + DISCOVERY_PATH)
        if (reply.status !in 200..299) return null
        val json = try {
            JSONObject(reply.body)
        } catch (unreadable: JSONException) {
            return null
        }
        val host = hostOf(base) ?: return null
        val device = json.optionalString("device_authorization_endpoint")?.takeIf { hostOf(it) == host } ?: return null
        val token = json.optionalString("token_endpoint")?.takeIf { hostOf(it) == host } ?: return null
        return Endpoints(device, token)
    }

    private fun hostOf(url: String): String? = try {
        URI(url).host?.lowercase()
    } catch (malformed: java.net.URISyntaxException) {
        null
    }

    companion object {
        const val SCOPE = "rooms"
        const val DEVICE_GRANT = "urn:ietf:params:oauth:grant-type:device_code"
        private const val DISCOVERY_PATH = ".well-known/openid-configuration"
        private const val DEFAULT_CODE_SECONDS = 600
        private const val DEFAULT_INTERVAL_SECONDS = 5
        private const val SLOW_DOWN_SECONDS = 5

        /** The chat pass lasts 6 hours (contract 14.4). */
        const val PASS_SECONDS = 6 * 60 * 60
    }
}

/**
 * The chat pass, in memory only (spec v5 "no storage of chat"; D37). It forgets itself 6 hours after it was given; [ended] is true when a pass
 * that was held has run out (the quiet "Sign in again to keep chatting" line). [clear] forgets everything, including that one was ever held
 * (a profile switch or a sign-out).
 */
class ChatPassHolder(private val nowMs: () -> Long = System::currentTimeMillis) {
    private var pass: String? = null
    private var expiresAtMs = 0L
    private var held = false

    @Synchronized
    fun set(value: String, endsAtMs: Long) {
        pass = value
        expiresAtMs = endsAtMs
        held = true
    }

    /** The pass while it is still good; null otherwise. */
    @Synchronized
    fun current(): String? = pass?.takeIf { nowMs() < expiresAtMs }

    /** A pass was held and has run out. */
    @Synchronized
    fun ended(): Boolean = held && current() == null

    @Synchronized
    fun clear() {
        pass = null
        expiresAtMs = 0L
        held = false
    }
}
