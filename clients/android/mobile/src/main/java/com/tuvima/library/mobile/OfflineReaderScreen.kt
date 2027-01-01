package com.tuvima.library.mobile

import android.graphics.Bitmap
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.unit.dp
import com.tuvima.library.core.DownloadRecord
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.SyncGuard
import com.tuvima.library.core.TuvimaClient
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID

@Composable
internal fun OfflineReaderScreen(
    record: DownloadRecord, client: TuvimaClient, offline: OfflineDownloads, store: OfflineStore, close: () -> Unit,
) {
    BackHandler { close() }
    val guard = remember(client, store) { SyncGuard.start(client::profileBinding) }
    val source = ReadingKey(record.readerDevice.orEmpty(), record.assetId, record.sourceHash.orEmpty(), record.readerSha256.orEmpty())
    fun accessible() = source.sha256.isNotEmpty() && guard?.isBound() == true && client.currentDeviceId() == source.device &&
        offline.store() === store && store.record(source.asset) == record &&
        record.expiresAtMs != null && !OfflineLogic.isExpired(record, System.currentTimeMillis())

    val scope = rememberCoroutineScope()
    var publication by remember(source) { mutableStateOf<ReadingPublication?>(null) }
    var local by remember(source) { mutableStateOf<ReadingState?>(null) }
    var index by remember(source) { mutableStateOf(0) }
    var message by remember(source) { mutableStateOf<String?>(null) }
    var busy by remember(source) { mutableStateOf(false) }
    val session = remember(source) { UUID.randomUUID().toString() }

    DisposableEffect(store, source, session) {
        store.reading.opened(session, source)
        onDispose { store.reading.closed(session) }
    }

    LaunchedEffect(source) {
        if (!accessible()) { close(); return@LaunchedEffect }
        try {
            val (book, state) = withContext(Dispatchers.IO) {
                val path = checkNotNull(offline.bookFiles().localBookFile(source.asset))
                check(accessible() && record.filePath == path)
                ReadingPublication.open(File(path)) to checkNotNull(store.reading.get(source))
            }
            if (!accessible()) { close(); return@LaunchedEffect }
            val position = readingPageIndex(book.pages, state.locator)
            if (position < 0 && state.locator != null) message = "This reader cannot place your saved position. Starting at the beginning."
            index = position.coerceAtLeast(0)
            local = state
            publication = book
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            message = "This file could not be opened. Try downloading it again."
        }
        while (accessible()) delay(1000)
        close()
    }

    Column(Modifier.fillMaxSize().padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            TextButton(onClick = close, enabled = !busy) { Text("Downloads") }
            Text(record.title, modifier = Modifier.weight(1f), maxLines = 2)
        }
        message?.let { Text(it) }
        val book = publication ?: return@Column
        if (!accessible()) return@Column
        val page = book.pages[index]
        val total = book.pages.size
        val label = if (page.text != null) "EPUB text" else "Page"
        var showNotes by remember(source) { mutableStateOf(false) }
        var draft by remember(source, index) { mutableStateOf("") }
        fun commit(next: Int, note: String? = null, finish: Boolean = false) {
            if (busy || !accessible()) return
            busy = true
            scope.launch {
                try {
                    val updated = withContext(Dispatchers.IO) {
                        if (!accessible()) return@withContext null
                        if (note != null) store.reading.save(source, page.point, note)
                        else store.reading.move(source, book.pages[next].point, if (finish) 100.0 else next * 100.0 / total,
                            System.currentTimeMillis(), session)
                    }
                    if (updated == null || !accessible()) { close(); return@launch }
                    local = updated
                    index = next
                    draft = ""
                    message = when {
                        note != null -> "Private note saved on this phone."
                        finish -> "Finished"
                        else -> null
                    }
                    showNotes = false
                    offline.scheduleSync()
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    message = "Could not save. Check free space and try again."
                } finally {
                    busy = false
                }
            }
        }
        if (local?.review == true) Text("Review the two saved positions in Library.")
        Text("$label ${index + 1} of $total", style = MaterialTheme.typography.labelLarge)
        key(index) {
            val text = page.text
            if (text != null) {
                Text(text, modifier = Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()),
                    style = MaterialTheme.typography.bodyLarge)
            } else {
                var picture by remember { mutableStateOf<Bitmap?>(null) }
                var failed by remember { mutableStateOf(false) }
                LaunchedEffect(index) {
                    try {
                        picture = withContext(Dispatchers.IO) { book.bitmap(index) }
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: Exception) {
                        failed = true
                    }
                }
                val bitmap = picture
                if (bitmap == null) Text(if (failed) "Cannot display this page." else "Opening…", Modifier.weight(1f))
                else Image(bitmap.asImageBitmap(), "Page ${index + 1}", Modifier.weight(1f).fillMaxWidth())
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            TextButton(onClick = { commit(index - 1) }, enabled = !busy && index > 0) { Text("Previous") }
            OutlinedButton(onClick = { showNotes = true }, enabled = !busy) { Text("Lens · Notes") }
            val last = index == total - 1
            Button(onClick = { if (last) commit(index, finish = true) else commit(index + 1) }, enabled = !busy) {
                Text(if (last) "Finish" else "Next")
            }
        }
        if (showNotes) {
            var lookup by remember(source, index) { mutableStateOf("") }
            var mentions by remember(source, index) { mutableStateOf<OfflineMentions?>(null) }
            var searching by remember(source, index) { mutableStateOf(false) }
            AlertDialog(
                onDismissRequest = { if (!busy) showNotes = false },
                title = { Text("Offline Lens") },
                text = {
                    Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        record.subtitle?.let { Text(it) }
                        OutlinedTextField(value = draft, onValueChange = { if (it.length <= 4000) draft = it },
                            label = { Text("Private note here") }, maxLines = 5)
                        if (page.text != null) {
                            OutlinedTextField(value = lookup, onValueChange = {
                                if (it.length <= 80) { lookup = it; mentions = null }
                            }, enabled = !searching, singleLine = true, label = { Text("Name or phrase") })
                            TextButton(enabled = !searching && lookup.trim().length >= 2, onClick = {
                                val term = lookup
                                val before = index
                                searching = true
                                scope.launch {
                                    try {
                                        val result = withContext(Dispatchers.Default) {
                                            earlierMentions(book.pages, before, term)
                                        }
                                        if (accessible() && index == before) mentions = result
                                    } finally {
                                        searching = false
                                    }
                                }
                            }) { Text("Find earlier mentions") }
                            mentions?.let { hits ->
                                Text("Earlier pages with a mention: " + hits.pages)
                                for ((at, hit) in hits.examples.withIndex()) {
                                    val whenSeen = if (at == 0) "First" else "Most recent"
                                    Text("$whenSeen · Page " + (hit.page + 1) + " · " + hit.excerpt)
                                }
                            }
                        }
                        Text("Notes on this phone through here", style = MaterialTheme.typography.titleSmall)
                        for ((at, note) in book.notesThrough(index, local?.notes.orEmpty())) {
                            Text("$label ${at + 1} · ${note.text}")
                        }
                    }
                },
                confirmButton = {
                    TextButton(onClick = { commit(index, draft.trim()) }, enabled = !busy && draft.isNotBlank()) { Text("Save") }
                },
                dismissButton = { TextButton(onClick = { showNotes = false }, enabled = !busy) { Text("Close") } },
            )
        }
    }
}
