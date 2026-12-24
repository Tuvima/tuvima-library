package com.tuvima.library.mobile

import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.tuvima.library.core.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

// Detail pages are overlays. Refresh the grid beneath them when an edit is committed.
internal var playlistRevision by mutableIntStateOf(0)
    private set

@Composable
internal fun PlaylistActions(client: TuvimaClient, id: String? = null, saved: (PlaylistDraft) -> Unit) {
    val app = LocalContext.current.applicationContext as TuvimaMobileApplication
    val binding = client.profileBinding() ?: return
    var action by remember(binding, id) { mutableStateOf<String?>(null) }
    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 8.dp),
        verticalAlignment = Alignment.CenterVertically) {
        if (client.canEditPlaylists()) {
            if (id == null) {
                TextButton(onClick = { action = "new" }) { Text("New playlist") }
                TextButton(onClick = { action = "smart" }) { Text("New smart playlist") }
                if (app.audio.queue.isNotEmpty() && !AudioBridge.now.value.isAudiobook) {
                    TextButton(onClick = { action = "queue" }) { Text("Save queue") }
                }
            } else TextButton(onClick = { action = "load" }) { Text("Edit playlist") }
        } else if (id == null) Text("Pair with playlist editing enabled to make changes.", Modifier.padding(8.dp))
        if (id != null) PlaylistSyncToggle(app, client, binding, id)
    }
    action?.let { initial ->
        val draft = remember { PlaylistDraft(id = id ?: java.util.UUID.randomUUID().toString(),
            rules = if (initial == "smart") listOf(PlaylistCondition()) else emptyList()) }
        val assets = remember {
            // The player may have resolved only its current window of a long queue.
            if (initial == "queue") (MusicResume.snapshot?.invoke()?.tracks ?: app.audio.queue).map { it.assetId }
            else emptyList()
        }
        PlaylistEditor(client, binding, draft, initial, assets, close = { action = null }) {
            action = null
            playlistRevision++
            saved(it)
        }
    }
}

@Composable
private fun PlaylistEditor(client: TuvimaClient, binding: ProfileBinding, start: PlaylistDraft,
    initial: String, assets: List<String>, close: () -> Unit, saved: (PlaylistDraft) -> Unit) {
    val scope = rememberCoroutineScope()
    val app = LocalContext.current.applicationContext as TuvimaMobileApplication
    var draft by remember { mutableStateOf(start) }
    var base by remember { mutableStateOf(start) }
    var loaded by remember { mutableStateOf(initial == "new" || initial == "smart") }
    var busy by remember { mutableStateOf(false) }
    var conflict by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var search by remember { mutableStateOf("") }
    var results by remember { mutableStateOf<List<SongChoice>>(emptyList()) }
    val undo = remember { mutableStateListOf<PlaylistDraft>() }

    fun change(next: PlaylistDraft) {
        if (undo.size >= 25) undo.removeAt(0)
        undo.add(draft)
        draft = next
    }
    fun run(action: String) {
        if (busy) return
        busy = true
        message = null
        scope.launch {
            try {
                val reply = client.editPlaylist(binding, if (action == "reapply") "load" else action,
                    draft, search, assets)
                when (action) {
                    "search" -> {
                        results = reply.songs
                        if (results.isEmpty()) message = "No songs found."
                    }
                    "load", "queue", "reapply" -> {
                        draft = if (action == "reapply") draft.reapply(base, reply) else reply
                        base = reply
                        loaded = true
                        conflict = false
                        undo.clear()
                        if (action == "reapply") message = "Review your draft before saving. New songs from the other edit are included."
                    }
                    "delete" -> draft = reply
                    else -> {
                        if (app.keepPlaylist(client, binding, reply.id)) {
                            syncPlaylist(app, client, binding, reply.id)
                        }
                        saved(reply)
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                message = when ((failure as? TuvimaHttpException)?.statusCode) {
                    403 -> "Editing is unavailable for this profile or pairing."
                    404 -> "This playlist or one of its songs is unavailable."
                    409 -> {
                        conflict = true
                        "This playlist changed elsewhere. Reload it or review your edits on the latest version. Your order and removals may replace other changes."
                    }
                    422 -> "Edit these advanced rules on the Dashboard."
                    400 -> "Check the playlist name, songs and rules."
                    else -> "Could not finish. Try the same action again."
                }
            } finally {
                busy = false
            }
        }
    }
    LaunchedEffect(Unit) { if (!loaded) run(initial) }
    fun finish() {
        if (!busy) {
            if (draft.deleted) {
                app.setKeepPlaylist(client, binding, draft.id, false)
                saved(draft)
            } else close()
        }
    }
    Dialog(onDismissRequest = ::finish, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.systemBarsPadding().imePadding().padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = ::finish, enabled = !busy) { Text(if (draft.deleted) "Done" else "Cancel") }
                    Spacer(Modifier.weight(1f))
                    if (loaded && !draft.deleted) {
                        TextButton(onClick = { draft = undo.removeAt(undo.lastIndex) }, enabled = !busy && undo.isNotEmpty()) { Text("Undo") }
                        Button(onClick = { run(draft.saveAction) }, enabled = draft.valid && !busy && !conflict) { Text("Save") }
                    }
                }
                message?.let { Text(it) }
                when {
                    busy -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    !loaded -> TextButton(onClick = { run(initial) }) { Text("Retry") }
                    draft.deleted -> {
                        Text("Deleted " + draft.name)
                        Button(onClick = { run("restore") }) { Text("Undo delete") }
                    }
                    conflict -> Row {
                        TextButton(onClick = { run("load") }) { Text("Reload") }
                        TextButton(onClick = { run("reapply") }) { Text("Review my edits") }
                    }
                    else -> LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        item {
                            OutlinedTextField(draft.name, { change(draft.copy(name = it.take(150))) }, Modifier.fillMaxWidth(),
                                label = { Text("Playlist name") }, singleLine = true)
                            if (draft.revision.isNotEmpty()) {
                                Row {
                                    TextButton(onClick = { change(draft.duplicate()) }) { Text("Duplicate") }
                                    TextButton(onClick = { confirmDelete = true }) { Text("Delete") }
                                }
                            }
                        }
                        if (draft.rules.isNotEmpty()) {
                            item { Text("Include songs matching all rules") }
                            itemsIndexed(draft.rules) { index, rule ->
                                fun update(next: PlaylistCondition) = change(draft.copy(rules = draft.rules.toMutableList().apply { set(index, next) }))
                                Column {
                                    Row {
                                        RuleMenu(rule.field, listOf("artist", "album", "genre", "title", "composer", "year")) {
                                            update(PlaylistCondition(it, if (it == "year") "eq" else "contains", rule.value))
                                        }
                                        RuleMenu(rule.op, rule.operators) { update(rule.copy(op = it)) }
                                        if (draft.rules.size > 1) TextButton(onClick = {
                                            change(draft.copy(rules = draft.rules.toMutableList().apply { removeAt(index) }))
                                        }) { Text("Remove") }
                                    }
                                    OutlinedTextField(rule.value, { update(rule.copy(value = it.take(150))) },
                                        label = { Text(rule.field.replaceFirstChar { it.uppercase() }) }, singleLine = true)
                                }
                            }
                            if (draft.rules.size < 12) item {
                                TextButton(onClick = { change(draft.copy(rules = draft.rules + PlaylistCondition())) }) { Text("Add rule") }
                            }
                        } else {
                            item {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    OutlinedTextField(search, { search = it.take(150) }, Modifier.weight(1f),
                                        label = { Text("Song or artist") }, singleLine = true)
                                    TextButton(onClick = { run("search") }) { Text("Search") }
                                }
                            }
                            itemsIndexed(results) { _, song ->
                                TextButton(onClick = { change(draft.copy(songs = draft.songs + song)); results = emptyList() }) {
                                    Text("Add " + song.label)
                                }
                            }
                            item { Text("${draft.songs.size} songs", style = MaterialTheme.typography.titleMedium) }
                            itemsIndexed(draft.songs) { index, song ->
                                Column {
                                    Text("${index + 1}. " + song.label)
                                    Row {
                                        TextButton(onClick = { change(draft.move(index, index - 1)) }, enabled = index > 0) { Text("Up") }
                                        TextButton(onClick = { change(draft.move(index, index + 1)) }, enabled = index < draft.songs.lastIndex) { Text("Down") }
                                        TextButton(onClick = { change(draft.remove(index)) }) { Text("Remove") }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        if (confirmDelete) AlertDialog(onDismissRequest = { confirmDelete = false },
            title = { Text("Delete " + draft.name + "?") },
            confirmButton = { TextButton(onClick = { confirmDelete = false; run("delete") }) { Text("Delete") } },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel") } })
    }
}

@Composable
private fun RuleMenu(selected: String, options: List<String>, choose: (String) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    val labels = mapOf("eq" to "equals", "gte" to "at least", "lte" to "at most")
    Box {
        TextButton(onClick = { expanded = true }) { Text((labels[selected] ?: selected) + " ▾") }
        DropdownMenu(expanded, onDismissRequest = { expanded = false }) {
            options.forEach { value ->
                DropdownMenuItem(text = { Text(labels[value] ?: value) }, onClick = { expanded = false; choose(value) })
            }
        }
    }
}
