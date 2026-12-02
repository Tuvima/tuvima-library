package com.tuvima.library.core

/*
 * Smaller Home rows for the television app (spec tv-speed-and-remote-navigation, D7). Home asks the Engine for [PAGE_SIZE] cards
 * a row; a row the Engine cut says `hasMore`, and the rest is read a page at a time as the person nears the end of it. Pure
 * Kotlin so the rules are unit-tested on the JVM; the Compose screen in `tv` only connects them to the row.
 */
object TvRowPaging {
    /** Cards per Home row on first paint, and per page after that. */
    const val PAGE_SIZE = 12

    /** The next page is read once a tile this close to the last loaded card is drawn. */
    const val PREFETCH = 4

    /**
     * True when the tile at [index] of a row holding [count] loaded cards is near enough to the end to read the next page: the Engine
     * said the row has more, and no page is already coming.
     */
    fun shouldLoadMore(index: Int, count: Int, hasMore: Boolean, loading: Boolean): Boolean =
        hasMore && !loading && count > 0 && index >= 0 && count - 1 - index <= PREFETCH

    /**
     * The row with [page] added at its end. Cards are appended as they come (a title that is in the row twice stays twice) so the
     * next page is always asked for by the number of cards the row holds, which is what the Engine's shelf route counts. A page with
     * no cards ends the row, so a row that ends early never asks again.
     */
    fun merge(shelf: DisplayShelf, page: DisplayShelfPage): DisplayShelf =
        shelf.copy(
            items = shelf.items + page.shelf.items,
            hasMore = page.hasMore && page.shelf.items.isNotEmpty(),
        )
}
