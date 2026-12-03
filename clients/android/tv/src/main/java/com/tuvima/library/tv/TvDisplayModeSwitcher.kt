package com.tuvima.library.tv

import android.app.Activity
import android.os.Build
import android.view.Display
import com.tuvima.library.core.TvDisplayMode
import com.tuvima.library.core.TvFrameRateMatch

/**
 * "Match frame rate and resolution" on the television (spec hdr-and-surround, D5): asks the screen for the mode that fits the title
 * that is playing (`Window` preferred display mode) and puts the system's own choice back when playback ends. Which mode fits is
 * decided by [TvFrameRateMatch], which is unit-tested; this class only talks to Android. Whether a particular television actually
 * switches (and how long it goes dark) is up to its own firmware and is checked on a real device.
 */
internal class TvDisplayModeSwitcher(private val activity: Activity) {
    private var asked = false

    /** Asks for the mode that fits a title of this frame rate and size; returns true when a different mode was asked for. */
    fun match(frameRate: Double?, width: Int?, height: Int?): Boolean {
        val display = currentDisplay() ?: return false
        val modes = display.supportedModes.map { it.toTvMode() }
        val pick = TvFrameRateMatch.pick(modes, display.mode.toTvMode(), frameRate, width, height) ?: return false
        setPreferred(pick.id)
        return true
    }

    /** Puts the screen back to the system's own choice, if this screen asked for something else. */
    fun restore() {
        if (asked) setPreferred(TvFrameRateMatch.SYSTEM_DEFAULT_MODE_ID)
    }

    private fun setPreferred(id: Int) {
        val attributes = activity.window.attributes
        if (attributes.preferredDisplayModeId == id) return
        attributes.preferredDisplayModeId = id
        activity.window.attributes = attributes
        asked = id != TvFrameRateMatch.SYSTEM_DEFAULT_MODE_ID
    }

    @Suppress("DEPRECATION")
    private fun currentDisplay(): Display? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) activity.display else activity.windowManager.defaultDisplay

    private fun Display.Mode.toTvMode() = TvDisplayMode(modeId, physicalWidth, physicalHeight, refreshRate)
}
