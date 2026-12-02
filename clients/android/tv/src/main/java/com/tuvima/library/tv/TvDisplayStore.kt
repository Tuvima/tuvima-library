package com.tuvima.library.tv

import android.app.ActivityManager
import android.content.Context
import com.tuvima.library.core.TvDeviceSpeed
import com.tuvima.library.core.TvDisplaySettings
import com.tuvima.library.core.TvRowDensity

/**
 * Row density, Reduce animation and Match frame rate and resolution, kept on this television only (spec tv-speed-and-remote-navigation, D4 and D6; never sent to
 * the Engine). Reduce animation stays unset until the person chooses, which means "the device's default": on for a slow device.
 */
class TvDisplayStore(context: Context) {
    private val appContext = context.applicationContext
    private val prefs = appContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)

    /** Whether this television is below the speed threshold (low-RAM flag, few cores or little memory). */
    val deviceIsSlow: Boolean by lazy {
        val manager = appContext.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        val memoryMb = manager?.let { activityManager ->
            val info = ActivityManager.MemoryInfo()
            activityManager.getMemoryInfo(info)
            info.totalMem / (1024L * 1024L)
        }
        TvDeviceSpeed.isSlow(manager?.isLowRamDevice == true, Runtime.getRuntime().availableProcessors(), memoryMb)
    }

    fun load(): TvDisplaySettings = TvDisplaySettings(
        density = TvRowDensity.fromKey(prefs.getString(DENSITY, null)),
        reduceAnimation = prefs.takeIf { it.contains(REDUCE_ANIMATION) }?.getBoolean(REDUCE_ANIMATION, false),
        matchFrameRate = prefs.getBoolean(MATCH_FRAME_RATE, false),
    )

    fun save(settings: TvDisplaySettings) {
        prefs.edit().apply {
            putString(DENSITY, settings.density.key)
            if (settings.reduceAnimation == null) remove(REDUCE_ANIMATION) else putBoolean(REDUCE_ANIMATION, settings.reduceAnimation!!)
            putBoolean(MATCH_FRAME_RATE, settings.matchFrameRate)
        }.apply()
    }

    private companion object {
        const val FILE = "tv_display_settings"
        const val DENSITY = "row_density"
        const val REDUCE_ANIMATION = "reduce_animation"
        const val MATCH_FRAME_RATE = "match_frame_rate"
    }
}
