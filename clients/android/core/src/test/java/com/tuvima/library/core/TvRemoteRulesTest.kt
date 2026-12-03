package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TvRemoteRulesTest {
    // ---- Back goes up one level and only leaves from Home after a question ----

    @Test
    fun backOnAPageWithAScreenAboveGoesUpOneLevel() {
        for (kind in listOf(TvScreenKind.Browse, TvScreenKind.Error, TvScreenKind.Home)) {
            assertEquals(TvBackOutcome.GoUp, TvBackRules.outcome(kind, hasHistory = true, loadCancelable = false, confirmShowing = false))
        }
    }

    @Test
    fun backOnHomeAsksBeforeLeavingTheApp() {
        assertEquals(
            TvBackOutcome.ConfirmExit,
            TvBackRules.outcome(TvScreenKind.Home, hasHistory = false, loadCancelable = false, confirmShowing = false),
        )
    }

    @Test
    fun backOnTheQuestionStaysInTheApp() {
        assertEquals(
            TvBackOutcome.DismissConfirm,
            TvBackRules.outcome(TvScreenKind.Home, hasHistory = false, loadCancelable = false, confirmShowing = true),
        )
    }

    @Test
    fun backWhileAPageLoadsCancelsTheLoadInsteadOfClosingTheApp() {
        assertEquals(
            TvBackOutcome.CancelLoad,
            TvBackRules.outcome(TvScreenKind.Loading, hasHistory = true, loadCancelable = true, confirmShowing = false),
        )
    }

    @Test
    fun backWhileTheFirstPageLoadsAsksBeforeLeaving() {
        assertEquals(
            TvBackOutcome.ConfirmExit,
            TvBackRules.outcome(TvScreenKind.Loading, hasHistory = false, loadCancelable = false, confirmShowing = false),
        )
    }

    @Test
    fun backOnPairingGoesUpToTheAddressScreen() {
        assertEquals(
            TvBackOutcome.ToServer,
            TvBackRules.outcome(TvScreenKind.Pairing, hasHistory = false, loadCancelable = false, confirmShowing = false),
        )
    }

    @Test
    fun backOnTheAddressScreenWithNothingAboveAsksBeforeLeaving() {
        assertEquals(
            TvBackOutcome.ConfirmExit,
            TvBackRules.outcome(TvScreenKind.Server, hasHistory = false, loadCancelable = false, confirmShowing = false),
        )
    }

    // ---- focus keys stay stable ----

    @Test
    fun focusKeysKeepEachIdAndNumberRepeats() {
        assertEquals(listOf("a", "b", "a#2", "a#3"), TvFocusKeys.unique(listOf("a", "b", "a", "a")))
    }

    @Test
    fun focusKeysNeverCollideAndDoNotChangeWhenAnItemIsAppended() {
        val before = TvFocusKeys.unique(listOf("x", "y", "x"))
        val after = TvFocusKeys.unique(listOf("x", "y", "x", "z"))
        assertEquals(before, after.take(3))
        assertEquals(after.size, after.toSet().size)
    }

    // ---- long rows wrap ----

    @Test
    fun aLongRowWrapsFromTheLastTileToTheFirst() {
        assertEquals(0, TvRowWrap.target(count = 24, index = 23, right = true))
        assertEquals(23, TvRowWrap.target(count = 24, index = 0, right = false))
    }

    @Test
    fun aLongRowDoesNotWrapInTheMiddle() {
        assertNull(TvRowWrap.target(count = 24, index = 10, right = true))
        assertNull(TvRowWrap.target(count = 24, index = 10, right = false))
        assertNull(TvRowWrap.target(count = 24, index = 23, right = false))
        assertNull(TvRowWrap.target(count = 24, index = 0, right = true))
    }

    @Test
    fun aShortRowNeverWraps() {
        assertNull(TvRowWrap.target(count = TvRowWrap.MIN_ITEMS - 1, index = TvRowWrap.MIN_ITEMS - 2, right = true))
        assertEquals(0, TvRowWrap.target(count = TvRowWrap.MIN_ITEMS, index = TvRowWrap.MIN_ITEMS - 1, right = true))
    }

    // ---- row density ----

    @Test
    fun densityScalesTileSizesAndNormalLeavesThemAlone() {
        assertEquals(260, TvRowDensity.Normal.scaled(260))
        assertEquals(208, TvRowDensity.Compact.scaled(260))
        assertEquals(325, TvRowDensity.Large.scaled(260))
        assertTrue(TvRowDensity.Compact.scaled(178) < 178)
    }

    @Test
    fun densityIsReadFromItsKeyAndAnUnknownKeyIsNormal() {
        assertEquals(TvRowDensity.Compact, TvRowDensity.fromKey("compact"))
        assertEquals(TvRowDensity.Large, TvRowDensity.fromKey("large"))
        assertEquals(TvRowDensity.Normal, TvRowDensity.fromKey("huge"))
        assertEquals(TvRowDensity.Normal, TvRowDensity.fromKey(null))
    }

    // ---- reduce animation ----

    @Test
    fun reduceAnimationDefaultsOnForASlowDeviceAndOffForAFastOne() {
        val untouched = TvDisplaySettings()
        assertTrue(untouched.effectiveReduceAnimation(deviceIsSlow = true))
        assertFalse(untouched.effectiveReduceAnimation(deviceIsSlow = false))
    }

    @Test
    fun aChoiceTheTelevisionKeepsWinsOverTheDeviceDefault() {
        assertFalse(TvDisplaySettings(reduceAnimation = false).effectiveReduceAnimation(deviceIsSlow = true))
        assertTrue(TvDisplaySettings(reduceAnimation = true).effectiveReduceAnimation(deviceIsSlow = false))
    }

    @Test
    fun aLowRamFlagFewCoresOrLittleMemoryMakeADeviceSlow() {
        assertTrue(TvDeviceSpeed.isSlow(isLowRamDevice = true, cores = 8, totalMemoryMb = 4096))
        assertTrue(TvDeviceSpeed.isSlow(isLowRamDevice = false, cores = 2, totalMemoryMb = 4096))
        assertTrue(TvDeviceSpeed.isSlow(isLowRamDevice = false, cores = 8, totalMemoryMb = 1024))
        assertFalse(TvDeviceSpeed.isSlow(isLowRamDevice = false, cores = 4, totalMemoryMb = 2048))
        assertFalse(TvDeviceSpeed.isSlow(isLowRamDevice = false, cores = 4, totalMemoryMb = null))
    }
}
