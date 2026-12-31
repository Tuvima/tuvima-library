package com.tuvima.library.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.activity.compose.LocalActivity
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import com.tuvima.library.core.BeaconDevice
import com.tuvima.library.core.TuvimaClient
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import org.json.JSONObject

@Composable
internal fun BeaconEntry(client: TuvimaClient, liveOnly: Boolean = false) {
    var show by remember(client) { mutableStateOf(false) }
    var available by remember(client) { mutableStateOf(false) }
    val owner = LocalActivity.current as? LifecycleOwner ?: return
    LaunchedEffect(owner, client, show) {
        if (liveOnly && !show) owner.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            try {
                while (true) {
                    available = runCatching { client.beaconDevices().isNotEmpty() }.getOrDefault(false)
                    delay(15000)
                }
            } finally { available = false }
        }
    }
    if (!liveOnly || available) OutlinedButton(onClick = { show = true }) {
        Text(if (liveOnly) "Now playing · Follow along in Beacon" else "Beacon · Follow along")
    }
    if (show) Dialog(onDismissRequest = { show = false }) {
        Surface(shape = MaterialTheme.shapes.large) {
            Column(Modifier.padding(16.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TextButton(onClick = { show = false }) { Text("Close Beacon") }
                val lifecycle by owner.lifecycle.currentStateFlow.collectAsState()
                if (lifecycle.isAtLeast(Lifecycle.State.STARTED)) BeaconBody(client)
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
    var guideInitialized by remember(session) { mutableStateOf(false) }
    var guide by remember(session) { mutableStateOf<String?>(null) }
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
                    if (!guideInitialized) {
                        guide = next.optString("initialGuide").takeUnless { next.isNull("initialGuide") }
                        guideInitialized = true
                    }
                    if (next.rows("guides").none { it.optString("collection") == guide }) guide = null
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
                guide = null
                status = "Updates paused. Retrying…"
            }
            delay(4000)
        }
    }
    Text(status)
    if (session == null) {
        BeaconLookup(client)
        devices.forEach { device ->
            Text(device.title + " · " + device.state)
            Button(onClick = { session = device }) { Text("Follow along") }
        }
        return
    }
    TextButton(onClick = { session = null; lens = null; reveal = null }) { Text("Stop following") }
    val view = lens ?: return
    Text(view.optString("source") + " · " + (position ?: 0.0).toInt() + " s", style = MaterialTheme.typography.titleMedium)
    devices.firstOrNull { session?.sameSession(it) == true }?.let { Text(it.title + " · " + it.state) }
    Text("Lens")
    Text(when (view.optString("mode")) {
        "everything" -> "Unrestricted"
        "up_to_progress" -> "Balanced"
        else -> "Strict"
    })
    val scene = view.optJSONObject("scene")
    if (mode == "Quick view" && scene != null) {
        Text(scene.getString("name"), style = MaterialTheme.typography.titleMedium)
        if (!scene.isNull("performer")) Text(scene.getString("performer"))
        Text("Speaking · " + if (scene.isNull("speaker")) "Not identified" else scene.getString("speaker"))
        scene.rows("connections").firstOrNull { it.optString("kind") == "Family" }?.let {
            Text("Family · " + it.getString("name"))
        }
        Text(scene.getString("line"))
        scene.rows("earlier").firstOrNull()?.let { Text("Earlier · " + it.getString("line")) }
    } else if (mode == "Quick view") view.optJSONArray("cast")?.let { cast ->
        if (cast.length() > 0) Text((0 until cast.length()).joinToString(", ") { cast.getString(it) })
    }
    val guides = view.rows("guides")
    if (guides.isNotEmpty()) {
        Text("Guides")
        guides.distinctBy { it.optString("collection") }.forEach { item ->
            TextButton(onClick = { guide = item.getString("collection") }) { Text(item.getString("name")) }
        }
        guides.filter { it.optString("collection") == guide }.forEach { item ->
            Text("Personal connection")
            Text(item.getString("title"))
            Text(item.getString("note"))
            key(item.getString("target")) { BeaconLookup(client, item.getString("target")) }
        }
    }
    val tabs = listOf("Quick view", "Explore this moment", "Explore the World", "Bookmarks")
    tabs.forEach { tab -> TextButton(onClick = { mode = tab; focus = null }) { Text(tab) } }
    if (mode != tabs.first() || guide != null) TextButton(onClick = { guide = null; mode = tabs.first(); focus = null; reveal = null }) { Text("Back to live") }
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
    if (mode == tabs[2] && focus != null) rows.firstOrNull()?.optJSONObject("article")?.let {
        if (it.optString("aliases").isNotEmpty()) Text(it.optString("aliases"))
        Text(it.optString("introduction"))
        Text(it.optString("reference"))
    }
    if (rows.isEmpty() && (mode != "Quick view" || scene == null)) Text("No confirmed connections here.")
    if (focus != null) TextButton(onClick = { focus = null }) { Text("All connections") }
    rows.take(if (mode == tabs.first()) 3 else rows.size).forEach { row ->
        val text = listOf("name", "label", "target").joinToString(" ") { row.optString(it) }
        if (mode == tabs[2] && focus == null) TextButton(onClick = { focus = row.getString("from") }) { Text(row.getString("name")) }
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
            TextButton(onClick = { reveal = ids.getString(index) }) { Text("Reveal this detail") }
        }
    }
}

@Composable
private fun BeaconLookup(client: TuvimaClient, target: String? = null) {
    val owner = client.profileBinding() ?: return
    var query by remember(owner) { mutableStateOf("") }
    var work by remember(owner) { mutableStateOf<String?>(null) }
    var hits by remember(owner) { mutableStateOf(emptyList<com.tuvima.library.core.SearchHit>()) }
    var context by remember(owner) { mutableStateOf<JSONObject?>(null) }
    var unavailable by remember(owner) { mutableStateOf(false) }
    LaunchedEffect(owner, query, work) {
        hits = emptyList()
        context = null
        unavailable = false
        try {
            val id = work
            if (id != null) {
                val answer = client.beaconTitle(id, owner)
                ensureActive()
                context = answer
            } else if (query.trim().length >= 2) {
                delay(350)
                val result = client.searchResults(query.trim())
                ensureActive()
                if (client.profileBinding() == owner) hits = (listOfNotNull(result.topResult) +
                    result.sections.flatMap { it.hits }).filter { it.entityType.lowercase() in setOf("work", "movie", "tv-show", "album", "audiobook", "comic", "book") }.distinctBy { it.id }.take(10)
            }
        } catch (cancel: CancellationException) { throw cancel }
        catch (_: Exception) { unavailable = true }
    }
    if (target == null) {
        OutlinedTextField(query, { query = it; work = null }, label = { Text("Find a title") })
        hits.forEach { hit -> TextButton(onClick = { work = hit.id }) { Text(hit.title) } }
    } else if (work == null) TextButton(onClick = { work = target }) { Text("Explore title") }
    if (work != null) TextButton(onClick = { work = null }) { Text("Back") }
    if (unavailable) Text("Title unavailable")
    context?.let { item ->
        if (!item.getString("workId").equals(work, true)) return@let
        Text(item.getString("title") + " · No live timing")
        val id = item.getString("workId")
        var number by remember(owner, id) { mutableStateOf("") }
        var choice by remember(owner, id) { mutableStateOf<Pair<String, Int?>?>(null) }
        var lookup by remember(owner, id, choice) { mutableStateOf<JSONObject?>(null) }
        var failed by remember(owner, id, choice) { mutableStateOf(false) }
        val kinds = when (item.optString("kind")) {
            "book" -> listOf("chapter", "page")
            "comic" -> listOf("page")
            "audiobook" -> listOf("chapter")
            "episode" -> listOf("episode")
            else -> emptyList()
        }
        TextButton(onClick = { choice = "confirmed" to null }) { Text("Use last confirmed device position") }
        if (kinds.isNotEmpty()) {
            OutlinedTextField(number, { if (it.length <= 6) number = it }, label = { Text("Number in this copy") })
            for (kind in kinds) {
                TextButton(enabled = (number.toIntOrNull() ?: 0) in 1..100000,
                    onClick = { choice = kind to number.toIntOrNull() }) { Text("Look up $kind") }
            }
        }
        LaunchedEffect(owner, id, choice) {
            val source = choice ?: return@LaunchedEffect
            while (true) {
                try {
                    val next = client.beaconLookup(id, owner, source.first, source.second)
                    ensureActive()
                    lookup = next
                    failed = false
                } catch (cancel: CancellationException) { throw cancel }
                catch (_: Exception) { lookup = null; failed = true }
                delay(8000)
            }
        }
        if (choice == null) {
            item.optJSONArray("cast")?.let { cast ->
                if (cast.length() > 0) Text((0 until cast.length()).joinToString(", ") { cast.getString(it) })
            }
            item.optJSONObject("whosHere")?.rows("characters")?.forEach { Text(it.optString("name")) }
        } else {
            TextButton(onClick = { choice = null }) { Text("Back to title") }
            if (failed) Text("No confirmed position for this copy.")
            lookup?.let { view ->
                val at = view.getJSONObject("position")
                val source = if (at.isNull("device")) "Manual" else {
                    val time = java.time.OffsetDateTime.parse(at.getString("recorded"))
                    val minutes = java.time.Duration.between(time.toInstant(), java.time.Instant.now()).toMinutes().coerceAtLeast(0)
                    at.getString("device") + " · $minutes min ago"
                }
                val where = if (at.isNull("number")) at.optDouble("seconds").toInt().toString() + " s"
                    else at.getString("kind") + " " + at.getInt("number")
                Text("$source · $where · Saved progress unchanged")
                val links = view.rows("links").filter { it.optBoolean("forward") }
                if (links.isEmpty()) Text("No confirmed connections here.")
                links.take(8).forEach { link ->
                    Text(listOf("name", "label", "target").joinToString(" ") { link.optString(it) })
                }
                view.rows("marks").forEach { Text(it.optString("label")) }
            }
        }
    }
}
