package com.tuvima.library.tv

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import com.tuvima.library.core.TvRowDensity
import kotlinx.coroutines.delay

/** What the person chose in Settings (row density, Reduce animation), as the screens read it. */
internal data class TvDisplay(val density: TvRowDensity = TvRowDensity.Normal, val reduceAnimation: Boolean = false)

internal val LocalTvDisplay = compositionLocalOf { TvDisplay() }

/**
 * Where focus and scroll were on each screen of the television app, so a screen that is shown again (Back from a title page, a
 * page that finished loading more) puts focus on the tile that had it instead of jumping to the first one (spec D5).
 * One instance lives as long as the person's trail of screens; it is cleared when Home is loaded fresh.
 */
internal class TvFocusMemory {
    private val last = HashMap<String, String>()
    private val pending = HashMap<String, String>()
    private val lists = HashMap<String, LazyListState>()
    private val grids = HashMap<String, LazyGridState>()

    fun remember(screen: String, key: String) { last[screen] = key }

    /** The next tile of [screen] composed with this key takes focus (once). */
    fun focusNext(screen: String, key: String) { pending[screen] = key }

    /** Arms the screen as it is shown: the tile that had focus last time takes it again. */
    fun arm(screen: String) {
        val key = last[screen]
        if (key == null) pending.remove(screen) else pending[screen] = key
    }

    fun claim(screen: String, key: String): Boolean {
        if (pending[screen] != key) return false
        pending.remove(screen)
        return true
    }

    fun disarm(screen: String) { pending.remove(screen) }

    fun list(id: String): LazyListState = lists.getOrPut(id) { LazyListState() }

    fun grid(id: String): LazyGridState = grids.getOrPut(id) { LazyGridState() }

    fun clear() {
        last.clear(); pending.clear(); lists.clear(); grids.clear()
    }
}

internal class TvFocusScope(val screen: String, val memory: TvFocusMemory)

/** The default scope belongs to no screen (previews, a screen shown outside [ProvideTvFocus]); nothing is restored from it. */
internal val LocalTvFocus = compositionLocalOf { TvFocusScope("unscoped", TvFocusMemory()) }

/** Wraps a screen so its tiles can remember and restore focus. */
@Composable
internal fun ProvideTvFocus(screen: String, memory: TvFocusMemory, content: @Composable () -> Unit) {
    val scope = remember(screen, memory) { TvFocusScope(screen, memory).also { memory.arm(screen) } }
    // A tile that was never composed (scrolled far away) must not take focus long after the screen came back.
    LaunchedEffect(scope) {
        delay(FOCUS_CLAIM_WINDOW_MS)
        memory.disarm(screen)
    }
    CompositionLocalProvider(LocalTvFocus provides scope) { content() }
}

private const val FOCUS_CLAIM_WINDOW_MS = 1_500L

/** The shape of the page that is loading, so the placeholder looks like what is coming (spec section 4). */
internal enum class TvSkeletonShape { None, Rows, Grid, Detail, List }

private val SkeletonColor = Color(0xFF241D32)

/** A quiet block of the colour of an empty tile. It pulses slowly unless Reduce animation is on. */
@Composable
private fun SkeletonBlock(modifier: Modifier) {
    val display = LocalTvDisplay.current
    val shape = RoundedCornerShape(12.dp)
    if (display.reduceAnimation) {
        Spacer(modifier.background(SkeletonColor, shape))
    } else {
        val pulse = rememberInfiniteTransition(label = "skeleton")
        val alpha by pulse.animateFloat(
            initialValue = 0.45f,
            targetValue = 1f,
            animationSpec = infiniteRepeatable(tween(durationMillis = 900, easing = LinearEasing), RepeatMode.Reverse),
            label = "skeleton-alpha",
        )
        Spacer(modifier.alpha(alpha).background(SkeletonColor, shape))
    }
}

/** Placeholder shapes for a page that is loading. They take no focus, so Back and the remote behave as on the real page. */
@Composable
internal fun TvSkeleton(shape: TvSkeletonShape) {
    val density = LocalTvDisplay.current.density
    val tileWidth = density.scaled(260).dp
    val tileHeight = density.scaled(178).dp
    when (shape) {
        TvSkeletonShape.None -> Unit
        TvSkeletonShape.Rows -> Column(Modifier.padding(horizontal = 64.dp), verticalArrangement = Arrangement.spacedBy(28.dp)) {
            repeat(2) {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    SkeletonBlock(Modifier.width(240.dp).height(28.dp))
                    Row(horizontalArrangement = Arrangement.spacedBy(18.dp)) {
                        repeat(5) { SkeletonBlock(Modifier.size(width = tileWidth, height = tileHeight)) }
                    }
                }
            }
        }
        TvSkeletonShape.Grid -> Column(Modifier.padding(horizontal = 64.dp), verticalArrangement = Arrangement.spacedBy(18.dp)) {
            repeat(2) {
                Row(horizontalArrangement = Arrangement.spacedBy(18.dp)) {
                    repeat(6) { SkeletonBlock(Modifier.size(width = density.scaled(200).dp, height = density.scaled(300).dp)) }
                }
            }
        }
        TvSkeletonShape.Detail -> Column(Modifier.padding(horizontal = 72.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            SkeletonBlock(Modifier.width(520.dp).height(48.dp))
            SkeletonBlock(Modifier.width(320.dp).height(24.dp))
            SkeletonBlock(Modifier.width(720.dp).height(96.dp))
        }
        TvSkeletonShape.List -> Column(Modifier.padding(horizontal = 64.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            repeat(5) { SkeletonBlock(Modifier.width(900.dp).height(64.dp)) }
        }
    }
}

/** The line of words that says what is loading. */
@Composable
internal fun TvLoadingMessage(message: String) {
    Text(message, style = MaterialTheme.typography.titleMedium)
}
