package com.tuvima.library.core

import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

data class SongChoice(val id: String, val label: String)

data class PlaylistCondition(val field: String = "artist", val op: String = "contains", val value: String = "") {
    val operators get() = if (field == "year") listOf("eq", "gte", "lte") else listOf("contains", "eq")
    val valid get() = op in operators && value.trim().isNotEmpty() &&
        (field != "year" || (value.trim().toIntOrNull() ?: 0) in 1..9999)
}

/** One ordered draft, including repeated queue entries. A network retry reuses the draft id and revision. */
data class PlaylistDraft(
    val id: String = UUID.randomUUID().toString(),
    val name: String = "",
    val revision: String = "",
    val deleted: Boolean = false,
    val songs: List<SongChoice> = emptyList(),
    val rules: List<PlaylistCondition> = emptyList(),
) {
    val saveAction get() = if (revision.isEmpty()) "create" else "save"
    val valid get() = name.isNotBlank() && rules.all { it.valid } && (songs.isEmpty() || rules.isEmpty())

    fun duplicate() = copy(id = UUID.randomUUID().toString(), name = "Copy of $name".take(150), revision = "")
    fun move(from: Int, to: Int) = copy(songs = songs.toMutableList().apply { add(to, removeAt(from)) })
    fun remove(index: Int) = copy(songs = songs.toMutableList().apply { removeAt(index) })

    // Carry over additions made elsewhere, counting occurrences, while keeping the order chosen here.
    fun reapply(base: PlaylistDraft, latest: PlaylistDraft): PlaylistDraft {
        val counts = base.songs.groupingBy { it.id }.eachCount().toMutableMap()
        val additions = latest.songs.filter {
            val left = counts[it.id] ?: 0
            counts[it.id] = left - 1
            left <= 0
        }
        return copy(revision = latest.revision, name = if (name == base.name) latest.name else name,
            songs = if (songs == base.songs) latest.songs else songs + additions,
            rules = if (rules == base.rules) latest.rules else rules)
    }

    internal fun request(profile: String, action: String, search: String, assets: List<String>) =
        JSONObject().put("profile_id", profile).put("action", action).put("id", id)
            .put("revision", revision).put("search", search).put("asset_ids", JSONArray(assets)).apply {
                if (action == "create" || action == "save") {
                    put("name", name.trim())
                    put("work_ids", JSONArray(songs.map { it.id }))
                    put("rules", JSONArray(rules.map {
                        JSONObject().put("field", it.field).put("op", it.op).put("value", it.value.trim())
                    }))
                }
            }

    companion object {
        fun parse(json: JSONObject): PlaylistDraft {
            val songs = json.getJSONArray("songs")
            val rules = json.getJSONArray("rules")
            return PlaylistDraft(json.getString("id"), json.getString("name"), json.getString("revision"),
                json.getBoolean("deleted"), List(songs.length()) {
                    val row = songs.getJSONObject(it)
                    SongChoice(row.getString("id"), row.getString("label"))
                }, List(rules.length()) {
                    val row = rules.getJSONObject(it)
                    PlaylistCondition(row.getString("field"), row.getString("op"), row.getString("value"))
                })
        }
    }
}
