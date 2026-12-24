package com.tuvima.library.mobile

import android.util.AtomicFile
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import com.tuvima.library.core.*
import java.io.File
import java.util.UUID
import kotlinx.coroutines.*
import org.json.JSONArray
import org.json.JSONObject

/** A local music checkpoint is independent of book progress. Only explicit handoff replaces a server queue. */
internal object MusicResume {
    var snapshot: (() -> PlayQueueRequest?)? = null
    var directory: File? = null
    private val io = Dispatchers.IO.limitedParallelism(1)
    private val writes = CoroutineScope(SupervisorJob() + io)
    private fun file(dir: File, server: String, id: String) =
        AtomicFile(File(dir, "music-" + UUID.nameUUIDFromBytes("$server/$id".toByteArray()) + ".json"))

    fun save(client: TuvimaClient?) {
        val dir = directory ?: return
        val owner = client?.profileBinding() ?: return
        val request = snapshot?.invoke() ?: return
        val destination = file(dir, client.serverOrigin, owner.profileId)
        writes.launch {
            val bytes = PlayQueue.toJson(request).toByteArray()
            runCatching {
                val stream = destination.startWrite()
                try {
                    stream.write(bytes)
                    destination.finishWrite(stream)
                } catch (failure: Exception) {
                    destination.failWrite(stream)
                }
            }
        }
    }

    suspend fun transfer(app: TuvimaMobileApplication, client: TuvimaClient, action: String): String {
        val owner = client.profileBinding() ?: return "Sign in again."
        val source = if (action == "Send") snapshot?.invoke() ?: return "Start a music queue first." else null
        return try {
            val request = withContext(io + BoundProfile(owner)) {
                if (action == "Resume") {
                    val bytes = file(app.noBackupFilesDir, client.serverOrigin, owner.profileId).readFully()
                    return@withContext requireNotNull(PlayQueue.fromJson(String(bytes, Charsets.UTF_8)))
                }
                val state = client.playerState()
                require(state.getString("profileId").equals(owner.profileId, true))
                if (source != null) {
                    val items = JSONArray()
                    source.tracks.forEachIndexed { i, track ->
                        items.put(JSONObject().put("assetId", track.assetId).put("workId", requireNotNull(track.workId))
                            .put("positionSeconds", if (i == source.startIndex) source.resumeMs / 1000.0 else 0.0))
                    }
                    val result = client.replaceQueue(JSONObject().put("profileId", owner.profileId).put("client", "android").put("items", items)
                        .put("startIndex", source.startIndex).put("expectedStateVersion", state.getLong("stateVersion")))
                    require(result.getJSONArray("queue").length() == items.length())
                    return@withContext null
                }
                val current = state.getString("currentQueueItemId")
                val rows = state.getJSONArray("queue")
                var index = -1
                val tracks = List(rows.length()) { i ->
                    val row = rows.getJSONObject(i)
                    require(row.getString("mediaType").equals("music", true) && !row.isNull("assetId"))
                    if (row.getString("queueItemId") == current) index = i
                    QueueTrack(row.getString("assetId"), row.getString("title"), row.optString("artist").takeUnless { it == "null" },
                        row.optString("album").takeUnless { it == "null" }, workId = row.getString("workId"))
                }
                require(index >= 0)
                PlayQueueRequest(tracks, index, sourceName = "Library queue",
                    resumeMs = (state.optDouble("positionSeconds", 0.0) * 1000).toLong().coerceAtLeast(0))
            }
            if (app.client !== client || client.profileBinding() != owner) return "Profile changed."
            if (request == null) return "Queue saved to Library."
            require(request.tracks.isNotEmpty())
            app.audio.playQueue(request)
            ""
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            when (action) {
                "Resume" -> "No saved music for this profile on this phone."
                "Send" -> "Could not save. Check the queue and your access."
                else -> "No playable Library music queue was available."
            }
        }
    }
}

@Composable
internal fun MusicResumeBar(client: TuvimaClient) {
    val app = LocalContext.current.applicationContext as TuvimaMobileApplication
    val scope = rememberCoroutineScope()
    var message by remember(client) { mutableStateOf("") }
    var busy by remember(client) { mutableStateOf(false) }
    var confirm by remember(client) { mutableStateOf(false) }
    fun runAction(action: String) {
        busy = true
        scope.launch {
            try { message = MusicResume.transfer(app, client, action) } finally { busy = false }
        }
    }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
        TextButton(enabled = !busy, onClick = { runAction("Resume") }) { Text("Resume music") }
        TextButton(enabled = !busy, onClick = { runAction("Load") }) { Text("From Library") }
        TextButton(enabled = !busy, onClick = { confirm = true }) { Text("Send") }
    }
    if (message.isNotBlank()) Text(message)
    if (confirm) AlertDialog(onDismissRequest = { confirm = false }, title = { Text("Replace your Library queue?") },
        text = { Text("Other devices on this profile can resume the current music queue and position.") },
        confirmButton = { TextButton(onClick = { confirm = false; runAction("Send") }) { Text("Replace") } },
        dismissButton = { TextButton(onClick = { confirm = false }) { Text("Cancel") } })
}
