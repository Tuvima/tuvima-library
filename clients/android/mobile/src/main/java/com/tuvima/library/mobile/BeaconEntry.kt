package com.tuvima.library.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import com.tuvima.library.core.BeaconDevice
import com.tuvima.library.core.TuvimaClient
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import org.json.JSONObject

@Composable
internal fun BeaconEntry(client: TuvimaClient) {
    var show by remember(client) { mutableStateOf(false) }
    OutlinedButton(onClick = { show = true }) { Text("Beacon · Follow along") }
    if (show) Dialog(onDismissRequest = { show = false }) {
        Surface(shape = MaterialTheme.shapes.large) {
            Column(Modifier.padding(16.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TextButton(onClick = { show = false }) { Text("Close Beacon") }
                BeaconBody(client)
            }
        }
    }
}

private fun JSONObject.rows(key: String) = optJSONArray(key)?.let { list ->
    List(list.length()) { list.getJSONObject(it) }
}.orEmpty()

@Composable
private fun BeaconBody(client: TuvimaClient) {
    var devices by remember { mutableStateOf(emptyList<BeaconDevice>()) }
    var session by remember { mutableStateOf<BeaconDevice?>(null) }
    var lens by remember { mutableStateOf<JSONObject?>(null) }
    var reveal by remember { mutableStateOf<String?>(null) }
    var status by remember { mutableStateOf("Looking for sessions…") }
    var mode by remember(session) { mutableStateOf("Quick view") }
    var hidden by remember(session) { mutableStateOf(emptySet<String>()) }
    var focus by remember(session) { mutableStateOf<String?>(null) }
    var position by remember(session) { mutableStateOf<Double?>(null) }
    LaunchedEffect(client, session, reveal) {
        while (true) {
            try {
                val list = client.beaconDevices()
                ensureActive()
                devices = list
                status = if (list.isEmpty()) "Nothing playing" else "Now playing"
                val selected = session
                if (selected != null) {
                    val current = list.singleOrNull { selected.sameSession(it) }
                    if (current == null) {
                        lens = null
                        reveal = null
                        session = null
                        return@LaunchedEffect
                    }
                    if (current.seconds < (position ?: 0.0)) {
                        lens = null
                        focus = null
                        reveal = null
                    }
                    position = current.seconds
                    val next = client.beaconLens(current, reveal)
                    ensureActive()
                    if (lens?.optString("mode") != next.optString("mode") && reveal != null) {
                        lens = null
                        reveal = null
                    } else lens = next
                }
            } catch (cancel: CancellationException) { throw cancel }
            catch (_: Exception) {
                ensureActive()
                devices = emptyList()
                lens = null
                reveal = null
                status = "Session unavailable. Retrying…"
            }
            delay(4000)
        }
    }
    Text(status)
    if (session == null) {
        devices.forEach { device ->
            Text(device.title + " · " + device.state)
            Button(onClick = { session = device }) { Text("Follow along") }
        }
        return
    }
    TextButton(onClick = { session = null; lens = null; reveal = null }) { Text("Stop following") }
    val view = lens ?: return
    Text(view.optString("source") + " · " + (position ?: 0.0).toInt() + " s", style = MaterialTheme.typography.titleMedium)
    Text("Tuvima Lens")
    val tabs = listOf("Quick view", "Explore this moment", "Explore the World", "Bookmarks")
    tabs.forEach { tab -> TextButton(onClick = { mode = tab; focus = null }) { Text(tab) } }
    if (mode != tabs.first()) TextButton(onClick = { mode = tabs.first(); focus = null; reveal = null }) { Text("Back to live") }
    if (mode == "Bookmarks") {
        listOf("Personal", "Shared", "Library", "World").forEach { category ->
            Row {
                Checkbox(category !in hidden, { hidden = if (it) hidden - category else hidden + category })
                Text(category)
            }
            if (category !in hidden) view.rows("marks").filter { it.optString("category") == category }.forEach { Text(it.optString("label")) }
        }
        return
    }
    val rows = view.rows("links").filter { if (focus == null) it.optBoolean("forward", true) else it.optString("from") == focus }
    if (rows.isEmpty()) Text("No confirmed connections here.")
    if (focus != null) TextButton(onClick = { focus = null }) { Text("All connections") }
    rows.take(if (mode == tabs.first()) 3 else rows.size).forEach { row ->
        val text = listOf("name", "label", "target").joinToString(" ") { row.optString(it) }
        if (mode == tabs[2]) TextButton(onClick = { focus = row.getString("to") }) { Text(text) }
        else Text(text)
        if (mode == tabs[1]) Text(row.optString("reference"))
    }
    val detail = view.optJSONObject("detail")
    if (reveal != null) {
        if (detail?.optString("id") == reveal && detail != null) Text(listOf("name", "label", "target").joinToString(" ") { detail.optString(it) })
        TextButton(onClick = { reveal = null }) { Text("Hide detail") }
    } else view.optJSONArray("hidden")?.let { ids ->
        repeat(ids.length()) { index ->
            TextButton(onClick = { reveal = ids.getString(index) }) { Text("Reveal detail " + (index + 1)) }
        }
    }
}
