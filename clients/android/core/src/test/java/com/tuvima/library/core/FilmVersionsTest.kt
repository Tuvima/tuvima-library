package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Checks the film Download sheet's words and the wire fixture the Engine's own contract test also pins (`film-versions.json`). */
class FilmVersionsTest {
    private fun version(
        label: String = "mobile",
        state: String = "ready",
        sizeBytes: Long = 734_003_200L,
        progressPct: Int = 100,
        picture: String? = null,
        audio: String? = null,
        subtitles: String? = null,
        queueState: String? = null,
        estimateMinutes: Int? = null,
    ) = FilmVersion(
        id = "v-$label",
        label = label,
        state = state,
        sizeBytes = sizeBytes,
        progressPct = progressPct,
        picture = picture,
        audio = audio,
        subtitles = subtitles,
        audioLanguage = null,
        lastUsedAtMs = null,
        keepForGood = false,
        removedOnPurpose = false,
        lastError = null,
        queueState = queueState,
        estimateMinutes = estimateMinutes,
    )

    private fun film(vararg versions: FilmVersion, readOnlyReason: String? = null) =
        FilmVersions(workId = "w", assetId = "a", versions = versions.toList(), readOnlyReason = readOnlyReason)

    @Test
    fun theFixtureTheEngineAlsoPinsReadsAsAReadyMobileVersionAndAPreparingHighOne() {
        val parsed = parseFilmVersions(WireFixtures.json("film-versions.json"))

        assertEquals("11111111-1111-1111-1111-111111111111", parsed.workId)
        assertEquals("44444444-4444-4444-4444-444444444444", parsed.assetId)
        assertNull(parsed.readOnlyReason)
        assertEquals(listOf("mobile", "high"), parsed.versions.map { it.label })
        val mobile = parsed.versions[0]
        assertEquals("ready", mobile.state)
        assertEquals(734_003_200L, mobile.sizeBytes)
        assertEquals("One English stereo track", mobile.audio)
        assertEquals("en", mobile.audioLanguage)
        assertTrue(mobile.lastUsedAtMs != null)
        assertEquals("preparing", parsed.versions[1].state)
        assertEquals(35, parsed.versions[1].progressPct)
        assertNull(parsed.versions[1].picture)
    }

    @Test
    fun theFixtureCarriesTheQueueStatesTheEstimatesAndTheHighNumbers() {
        val parsed = parseFilmVersions(WireFixtures.json("film-versions.json"))

        assertEquals("ready", parsed.versions[0].queueState)
        assertNull(parsed.versions[0].estimateMinutes)
        assertEquals("preparing", parsed.versions[1].queueState)
        assertEquals(40, parsed.versions[1].estimateMinutes)
        assertFalse(parsed.highAddsNothing)
        assertNull(parsed.highAddsNothingReason)
        assertEquals(5_368_709_120L, parsed.highSizeEstimateBytes)
        assertEquals(30, parsed.highTimeEstimateMinutes)
    }

    @Test
    fun aReadyMobileVersionReadsAsReadyToDownloadWithItsSize() {
        assertEquals("Ready to download · 0.7 GB", FilmVersionWords.stateText(film(version(queueState = "ready"))))
    }

    @Test
    fun aVersionBeingMadeShowsTheEstimateWhenKnownAndOtherwiseItsPercent() {
        fun preparing(estimate: Int?) =
            film(version(state = "preparing", sizeBytes = 0, progressPct = 35, queueState = "preparing", estimateMinutes = estimate))

        assertEquals("Preparing · about 40 minutes", FilmVersionWords.stateText(preparing(40)))
        assertEquals("Preparing · 35%", FilmVersionWords.stateText(preparing(null)))
        assertEquals("Preparing · about 3 hours", FilmVersionWords.stateText(preparing(170)))
    }

    @Test
    fun anUnfinishedVersionIsWordedFromItsOwnQueueStateWithNoQueueWideNotes() {
        fun waiting(queueState: String?) = film(version(state = "waiting", sizeBytes = 0, progressPct = 0, queueState = queueState))

        assertEquals("Waiting for tonight", FilmVersionWords.stateText(waiting("queued_for_tonight")))
        assertEquals("Paused", FilmVersionWords.stateText(waiting("paused")))
        assertEquals("Not enough space", FilmVersionWords.stateText(waiting("not_enough_space")))
        assertEquals("Checking this computer", FilmVersionWords.stateText(waiting("checking_computer")))
        assertEquals("Trying again", FilmVersionWords.stateText(waiting("trying_again")))
        assertEquals("Not available · folder is read-only", FilmVersionWords.stateText(waiting("read_only_folder")))
    }

    @Test
    fun aFailedVersionTriesAgainAndARemovedOneSaysSo() {
        assertEquals("Trying again", FilmVersionWords.stateText(film(version(state = "failed", sizeBytes = 0))))
        assertEquals("Removed", FilmVersionWords.stateText(film(version(state = "removed", sizeBytes = 0))))
    }

    @Test
    fun aFilmInAReadOnlyFolderIsNotAvailableAndSaysWhy() {
        val readOnly = film(readOnlyReason = "folder is read-only")

        assertEquals("Not available · folder is read-only", FilmVersionWords.stateText(readOnly))
        assertEquals("Not available · file write-back is off", FilmVersionWords.stateText(film(readOnlyReason = "file write-back is off")))
    }

    @Test
    fun aFilmWithNoMobileVersionYetIsNotMadeYetAndAnUnknownFilmHasNoWords() {
        assertEquals("Not made yet", FilmVersionWords.stateText(film()))
        assertEquals("", FilmVersionWords.stateText(null))
    }

    @Test
    fun theSheetNamesWhatTheCopyHolds() {
        val sheet = FilmVersionWords.sheet(film(version(audio = "One English stereo track", subtitles = "subtitles")))

        assertEquals("One English stereo track · subtitles", sheet.holdsText)
        assertNull(FilmVersionWords.sheet(film(version())).holdsText)
        assertNull(FilmVersionWords.sheet(null).holdsText)
    }

    @Test
    fun theSheetListsVersionsWithSizesOnlyWhenMoreThanOneExists() {
        val one = FilmVersionWords.sheet(film(version()))
        assertTrue(one.versions.isEmpty())

        val removedHigh = FilmVersionWords.sheet(film(version(), version(label = "high", state = "removed", sizeBytes = 0)))
        assertTrue(removedHigh.versions.isEmpty())

        // High is listed as information only: where it lives and where it plays, never as something to download.
        val both = FilmVersionWords.sheet(film(version(), version(label = "high", sizeBytes = 2_684_354_560L)))
        assertEquals(
            listOf(
                FilmVersionRow("mobile", "Mobile", "0.7 GB"),
                FilmVersionRow("high", "High", "2.5 GB · also on your computer, only plays on your home network"),
            ),
            both.versions,
        )

        // A High version still being made does not exist yet, so the sheet does not list it.
        val highPreparing = FilmVersionWords.sheet(film(version(), version(label = "high", state = "preparing", sizeBytes = 0, progressPct = 35)))
        assertTrue(highPreparing.versions.isEmpty())
    }

    @Test
    fun aDeviceDownloadOfAFilmAlwaysAsksForTheMobileKeyEvenWhenHighExists() {
        assertEquals("mobile", FilmVersionWords.DOWNLOAD_PROFILE_KEY)
        assertFalse(FilmVersionWords.DOWNLOAD_PROFILE_KEY.startsWith("mobile-"))
    }

    @Test
    fun sizesReadInGigabytesFromAboutOneHundredMegabytesAndInMegabytesBelow() {
        assertNull(FilmVersionWords.sizeText(0))
        assertEquals("0.7 GB", FilmVersionWords.sizeText(734_003_200L))
        assertEquals("50 MB", FilmVersionWords.sizeText(52_428_800L))
    }

    @Test
    fun theFilmVersionsRouteIsTheDashboardsOwnAndEncodesTheFilm() {
        assertEquals("/films/abc/versions", ClientRoutes.filmVersions("abc"))
    }
}
