package com.tuvima.library.mobile

import android.content.Context
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import com.tuvima.library.core.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// Only store playlist IDs. Sign-out, a new pairing or switching profiles must never transfer a download preference.
private fun TuvimaMobileApplication.preferences() = getSharedPreferences("kept_playlists", Context.MODE_PRIVATE)
private fun key(client: TuvimaClient, binding: ProfileBinding) =
    "${client.serverOrigin}|${client.currentDeviceId()}|${binding.profileId}|"

internal fun TuvimaMobileApplication.keepPlaylist(client: TuvimaClient, binding: ProfileBinding, id: String) =
    this.client === client && client.profileBinding() == binding &&
        preferences().getBoolean(key(client, binding) + id.lowercase(), false)

internal fun TuvimaMobileApplication.setKeepPlaylist(client: TuvimaClient, binding: ProfileBinding, id: String, keep: Boolean) {
    if (this.client !== client || client.profileBinding() != binding) return
    val entry = key(client, binding) + id.lowercase()
    val editor = preferences().edit()
    if (keep) editor.putBoolean(entry, true) else editor.remove(entry)
    editor.apply()
}

internal suspend fun syncKeptPlaylists(app: TuvimaMobileApplication, client: TuvimaClient) {
    val binding = client.profileBinding() ?: return
    val prefix = key(client, binding)
    app.preferences().all.keys.filter { it.startsWith(prefix) }.forEach {
        syncPlaylist(app, client, binding, it.removePrefix(prefix))
    }
}

internal suspend fun syncPlaylist(app: TuvimaMobileApplication, client: TuvimaClient, binding: ProfileBinding, id: String): String {
    // Reconcile additions only. Removing a song may leave another playlist or a manual download relying on its file.
    return try {
        val children = if (id == "favorites") {
            withContext(BoundProfile(binding)) { client.favoriteSongs() }.mapNotNull { card ->
                val track = PlayQueue.trackOf(card) ?: return@mapNotNull null
                DetailChild(track.workId, track.assetId, track.title, track.artist, track.artworkUrl,
                    "musicTrack", null, "favorites", "Favorites")
            }
        } else {
            val songs = mutableListOf<PlaylistSong>()
            val cursors = mutableSetOf<String>()
            var cursor: String? = null
            do {
                if (!app.keepPlaylist(client, binding, id)) return ""
                val page = withContext(BoundProfile(binding)) { client.playlistSongsPage(id, cursor) }
                songs.addAll(page.items)
                cursor = PlaylistsLogic.cursorFor(page)
                if (page.hasMore && (cursor == null || !cursors.add(cursor) || cursors.size >= PlaylistsLogic.MAX_SONG_PAGES))
                    return "Playlist incomplete. Try again later."
            } while (cursor != null)
            PlaylistsLogic.downloadChildren(songs)
        }
        val outcome = withContext(Dispatchers.IO) {
            if (!app.keepPlaylist(client, binding, id)) null
            else app.offline.enqueueBatch(null, null, children, binding.profileId)
        } ?: return ""
        OfflineBatchLogic.message(outcome.plan, OfflineBatchLogic.noun(children, outcome.plan.toQueue.size))
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (_: Exception) {
        "Could not sync. Will retry when you reopen Library."
    }
}

@Composable
internal fun PlaylistSyncToggle(app: TuvimaMobileApplication, client: TuvimaClient, binding: ProfileBinding, id: String) {
    var keep by remember(binding, id) { mutableStateOf(app.keepPlaylist(client, binding, id)) }
    var message by remember(binding, id) { mutableStateOf("") }
    LaunchedEffect(keep, binding, id) {
        message = if (keep) syncPlaylist(app, client, binding, id) else ""
    }
    TextButton(onClick = {
        keep = !keep
        app.setKeepPlaylist(client, binding, id, keep)
    }) { Text(if (keep) "Stop syncing downloads" else "Keep downloaded") }
    if (message.isNotEmpty()) Text(message)
}
