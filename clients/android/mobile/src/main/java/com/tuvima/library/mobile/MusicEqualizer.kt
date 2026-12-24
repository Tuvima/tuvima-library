package com.tuvima.library.mobile

import android.content.Context
import android.content.SharedPreferences
import android.media.audiofx.Equalizer
import androidx.compose.foundation.layout.Box
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext

private const val KEY = "music_equalizer"
private val choices = listOf("Off", "Warm", "Bright", "Vocals")
private var unavailable by mutableStateOf(false)
private fun Context.musicSettings() = getSharedPreferences("tuvima_mobile", Context.MODE_PRIVATE)

/** One effect on this player's music session only. Never attach effects to global output (session zero). */
internal class MusicEqualizer : SharedPreferences.OnSharedPreferenceChangeListener {
    private var effect: Equalizer? = null
    private var session = 0
    private lateinit var settings: SharedPreferences

    fun bind(context: Context) {
        settings = context.musicSettings()
        settings.registerOnSharedPreferenceChangeListener(this)
    }

    override fun onSharedPreferenceChanged(preferences: SharedPreferences, key: String?) {
        if (key == KEY) applySelection()
    }

    fun attach(audioSession: Int) {
        if (session == audioSession) return
        session = audioSession
        applySelection()
    }

    private fun applySelection() {
        runCatching { effect?.release() }
        effect = null
        unavailable = false
        val preset = settings.getString(KEY, "Off")
        if (session <= 0 || preset !in choices || preset == "Off") return
        try {
            val eq = Equalizer(0, session)
            effect = eq
            val range = eq.bandLevelRange
            check(eq.numberOfBands > 0 && eq.hasControl())
            for (index in 0 until eq.numberOfBands.toInt()) {
                val band = index.toShort()
                val hz = eq.getCenterFreq(band) / 1000
                // Attenuate complementary bands to leave headroom.
                val cut = when (preset) {
                    "Warm" -> hz >= 2000
                    "Bright" -> hz <= 400
                    else -> hz < 300 || hz > 4000
                }
                val level = if (cut) -400 else 0
                eq.setBandLevel(band, level.coerceIn(range.first().toInt(), range.last().toInt()).toShort())
            }
            eq.setEnabled(true)
            check(eq.enabled)
        } catch (_: RuntimeException) {
            runCatching { effect?.release() }
            effect = null
            unavailable = true
        }
    }

    fun close() {
        if (::settings.isInitialized) settings.unregisterOnSharedPreferenceChangeListener(this)
        runCatching { effect?.release() }
        effect = null
    }
}

@Composable
internal fun MusicEqualizerButton() {
    val settings = LocalContext.current.musicSettings()
    var choice by remember { mutableStateOf(settings.getString(KEY, "Off")) }
    var open by remember { mutableStateOf(false) }
    Box {
        TextButton(onClick = { open = true }) { Text(if (unavailable) "EQ !" else "EQ") }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            if (unavailable) DropdownMenuItem(text = { Text("Unavailable on this output") }, onClick = {}, enabled = false)
            choices.forEach { option ->
                DropdownMenuItem(text = { Text(if (choice == option) "✓ $option" else option) }, onClick = {
                    settings.edit().putString(KEY, option).apply()
                    choice = option
                    open = false
                })
            }
        }
    }
}
