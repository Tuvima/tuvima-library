package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class TvRowPagingTest {
    private fun card(id: String) = DisplayCard(id, id, null, null, "Movie", id, null, emptyList(), null, null, emptyList(), null, null)

    private fun shelf(count: Int, hasMore: Boolean) =
        DisplayShelf("new", "New", null, List(count) { card("c$it") }, null, hasMore)

    private fun page(ids: List<String>, hasMore: Boolean) =
        DisplayShelfPage(DisplayShelf("new", "New", null, ids.map(::card), null), null, 12, 12, hasMore)

    @Test
    fun homeAsksForTwelveCardsARowAndTheNextPageByHowManyTheRowHolds() {
        assertEquals(12, TvRowPaging.PAGE_SIZE)
        assertEquals("/api/v1/display/home?includeCatalog=false&limit=12", ClientRoutes.home(limit = TvRowPaging.PAGE_SIZE))
        assertEquals("/api/v1/display/home?includeCatalog=false", ClientRoutes.home())
        assertEquals("/api/v1/display/home?includeCatalog=false&limit=100", ClientRoutes.home(limit = 500))
        assertEquals("/api/v1/display/shelves/new?offset=12&limit=12", ClientRoutes.homeShelfPage("new", 12, 12))
    }

    @Test
    fun aRowReadsItsNextPageOnlyWhenATileNearItsEndIsDrawn() {
        assertFalse(TvRowPaging.shouldLoadMore(index = 6, count = 12, hasMore = true, loading = false))
        assertTrue(TvRowPaging.shouldLoadMore(index = 7, count = 12, hasMore = true, loading = false))
        assertTrue(TvRowPaging.shouldLoadMore(index = 11, count = 12, hasMore = true, loading = false))
    }

    @Test
    fun aRowThatIsCompleteOrAlreadyReadingNeverAsksAgain() {
        assertFalse(TvRowPaging.shouldLoadMore(index = 11, count = 12, hasMore = false, loading = false))
        assertFalse(TvRowPaging.shouldLoadMore(index = 11, count = 12, hasMore = true, loading = true))
        assertFalse(TvRowPaging.shouldLoadMore(index = 0, count = 0, hasMore = true, loading = false))
    }

    @Test
    fun aNewPageIsAddedAtTheEndAndTheRowKeepsAskingWhileTheEngineHasMore() {
        val merged = TvRowPaging.merge(shelf(12, hasMore = true), page(listOf("c12", "c13"), hasMore = true))
        assertEquals(14, merged.items.size)
        assertEquals("c12", merged.items[12].id)
        assertTrue(merged.hasMore)
    }

    @Test
    fun theLastPageClosesTheRow() {
        val merged = TvRowPaging.merge(shelf(12, hasMore = true), page(listOf("c12"), hasMore = false))
        assertEquals(13, merged.items.size)
        assertFalse(merged.hasMore)
    }

    @Test
    fun aPageWithNoCardsEndsTheRowSoItNeverAsksForeverAndATitleSeenTwiceStaysTwice() {
        assertFalse(TvRowPaging.merge(shelf(12, hasMore = true), page(emptyList(), hasMore = true)).hasMore)
        val twice = TvRowPaging.merge(shelf(12, hasMore = true), page(listOf("c0"), hasMore = false))
        assertEquals(listOf("c0", "c0"), twice.items.filter { it.id == "c0" }.map { it.id })
    }

    @Test
    fun aHomeRowTheEngineCutReadsAsHavingMore() {
        val cut = parseDisplayShelf(org.json.JSONObject("""{"key":"new","title":"New","items":[],"hasMore":true}"""), { it })
        val whole = parseDisplayShelf(org.json.JSONObject("""{"key":"b","title":"B","items":[]}"""), { it })
        assertTrue(cut.hasMore)
        assertFalse(whole.hasMore)
    }
}
