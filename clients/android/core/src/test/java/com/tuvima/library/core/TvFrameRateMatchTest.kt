package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TvFrameRateMatchTest {
    private val uhd60 = TvDisplayMode(1, 3840, 2160, 60f)
    private val uhd24 = TvDisplayMode(2, 3840, 2160, 24f)
    private val uhd2398 = TvDisplayMode(3, 3840, 2160, 23.976f)
    private val uhd50 = TvDisplayMode(4, 3840, 2160, 50f)
    private val hd60 = TvDisplayMode(5, 1920, 1080, 60f)
    private val hd24 = TvDisplayMode(6, 1920, 1080, 24f)
    private val hd48 = TvDisplayMode(7, 1920, 1080, 48f)
    private val all = listOf(uhd60, uhd24, uhd2398, uhd50, hd60, hd24, hd48)

    @Test
    fun aFilmAt24FramesAsksForTheScreenToShow24() {
        assertEquals(uhd24, TvFrameRateMatch.pick(all, uhd60, 24.0, 3840, 2160))
    }

    @Test
    fun aFilmAt23976PrefersTheScreenRateThatIsClosest() {
        assertEquals(uhd2398, TvFrameRateMatch.pick(all, uhd60, 23.976, 3840, 2160))
        assertEquals(1, TvFrameRateMatch.multipleOf(24f, 23.976))
    }

    @Test
    fun aSmallerPictureAsksForTheSmallestSizeThatHoldsIt() {
        assertEquals(hd24, TvFrameRateMatch.pick(all, uhd60, 24.0, 1920, 1080))
        assertEquals(hd24, TvFrameRateMatch.pick(all, uhd60, 24.0, 1920, 800))
    }

    @Test
    fun aPictureBiggerThanAnyModeAsksForTheBiggest() {
        assertEquals(uhd24, TvFrameRateMatch.pick(all, hd60, 24.0, 4096, 2160))
    }

    @Test
    fun withoutAKnownSizeTheScreensCurrentSizeIsKept() {
        assertEquals(hd24, TvFrameRateMatch.pick(all, hd60, 24.0, null, null))
        assertEquals(uhd24, TvFrameRateMatch.pick(all, uhd60, 24.0, null, null))
    }

    @Test
    fun aWholeMultipleOfTheRateIsUsedWhenTheExactRateIsNotOffered() {
        val modes = listOf(uhd60, hd60, hd48)
        assertEquals(hd48, TvFrameRateMatch.pick(modes, uhd60, 24.0, 1920, 1080))
        assertEquals(2, TvFrameRateMatch.multipleOf(48f, 24.0))
    }

    @Test
    fun aRateThatNoModeFitsLeavesTheRateAloneAndOnlyMatchesTheSize() {
        val modes = listOf(uhd60, hd60)
        assertNull(TvFrameRateMatch.pick(modes, uhd60, 25.0, 3840, 2160))
        assertEquals(hd60, TvFrameRateMatch.pick(modes, uhd60, 25.0, 1920, 1080))
    }

    @Test
    fun aScreenThatIsAlreadyRightIsLeftAlone() {
        assertNull(TvFrameRateMatch.pick(all, uhd24, 24.0, 3840, 2160))
    }

    @Test
    fun aUnknownOrImpossibleFrameRateAsksForNothing() {
        assertNull(TvFrameRateMatch.pick(all, uhd60, null, 3840, 2160))
        assertNull(TvFrameRateMatch.pick(all, uhd60, 0.0, 3840, 2160))
        assertNull(TvFrameRateMatch.pick(all, uhd60, 240.0, 3840, 2160))
        assertNull(TvFrameRateMatch.pick(emptyList(), uhd60, 24.0, 3840, 2160))
    }

    @Test
    fun sixtyHertzNeverStandsInFor24Frames() {
        assertNull(TvFrameRateMatch.multipleOf(60f, 24.0))
        assertEquals(2, TvFrameRateMatch.multipleOf(60f, 29.97))
        assertEquals(1, TvFrameRateMatch.multipleOf(50f, 50.0))
    }

    @Test
    fun matchingIsOffUntilThePersonTurnsItOnAndIsNotTouchedByTheOtherChoices() {
        val untouched = TvDisplaySettings()
        assertFalse(untouched.matchFrameRate)
        assertTrue(untouched.copy(matchFrameRate = true).matchFrameRate)
        assertEquals(TvRowDensity.Normal, untouched.copy(matchFrameRate = true).density)
        assertEquals(0, TvFrameRateMatch.SYSTEM_DEFAULT_MODE_ID)
    }

    @Test
    fun thePlaybackInformationTheEngineAlreadySendsCarriesTheContentsRateAndSize() {
        val manifest = parsePlaybackTechnical(org.json.JSONObject("""{"technical":{"frameRate":23.976,"width":3840,"height":2160}}"""))
        assertEquals(23.976, manifest.frameRate!!, 0.0001)
        assertEquals(3840, manifest.width)
        assertEquals(2160, manifest.height)
        val none = parsePlaybackTechnical(org.json.JSONObject("""{"technical":{}}"""))
        assertNull(none.frameRate)
        assertNull(none.width)
    }
}
