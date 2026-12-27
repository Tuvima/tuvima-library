package com.tuvima.library.core

import org.json.JSONArray
import org.json.JSONObject

data class BeaconDevice(val binding: ProfileBinding, val id: String, val asset: String, val title: String,
                        val seconds: Double, val duration: Double, val state: String) {
    fun sameSession(other: BeaconDevice) = binding == other.binding && id == other.id && asset == other.asset
    fun request(reveal: String?): JSONObject = JSONObject().apply {
        put("profile", binding.profileId)
        put("seconds", seconds)
        if (duration.isFinite() && duration > 0 && seconds <= duration) put("percent", seconds / duration * 100)
        if (reveal != null) put("reveal", reveal)
    }
    companion object {
        fun read(binding: ProfileBinding, devices: JSONArray) = buildList {
            for (index in 0 until devices.length()) {
                val item = devices.getJSONObject(index)
                val seconds = item.getDouble("positionSeconds")
                val state = item.getString("playbackState")
                if (!seconds.isFinite() || seconds < 0 || state !in listOf("playing", "paused")) continue
                val device = if (item.isNull("deviceName")) item.getString("client") else item.getString("deviceName")
                val title = item.optJSONObject("item")?.optString("title", "") ?: ""
                add(BeaconDevice(binding, item.getString("deviceId"), item.getString("assetId"),
                    listOf(device, title).filter { it.isNotBlank() }.joinToString(" · "),
                    seconds, item.optDouble("durationSeconds", 0.0), state))
            }
        }
    }
}
