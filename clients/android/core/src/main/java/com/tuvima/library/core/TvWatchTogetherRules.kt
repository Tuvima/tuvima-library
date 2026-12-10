package com.tuvima.library.core

// Watch Together on Android TV (spec watch-together-v5, WP5): the few decisions the television makes that the shared room and driver
// (WatchTogetherRoom, WatchTogetherDriver) do not. The room, the polling and the staying in step are the phone's own `core` code; what is
// new here is only that a television inside a room follows the room and never picks another episode itself, where the invitation is
// looked for, and when the player has something worth comparing with the room. No screen types, so it is unit-tested.

object TvTogetherRules {
    /** The key of the tool-row entry that leaves the room (the television has no Leave button to point at, so it is one of the tools). */
    const val LEAVE_TOOL_KEY = "together-leave"

    const val LEAVE_TOOL_LABEL = "Leave Watch together"

    /** A line about the room (it ended, a join was refused) stays on screen this long; the television has no Close button to press. */
    const val NOTICE_SHOWN_MS = 8_000L

    private const val EPISODES_TOOL_KEY = "episodes"

    /**
     * Invitations are looked for only where the person is browsing: not on the server address, pairing or error pages (nothing is signed in
     * there), and the card is not drawn over them. A page that is loading is skipped; the next look, two seconds later, finds the card.
     */
    fun lookForInvites(screen: TvScreenKind): Boolean = screen == TvScreenKind.Home || screen == TvScreenKind.Browse

    /**
     * Inside a room the television follows the room and never changes episode itself (Previous, Next, the Episodes list and the end card's
     * auto-play are all off), so one remote cannot pull the others away. Outside a room nothing changes.
     */
    fun mayChangeTitle(inRoom: Boolean): Boolean = !inRoom

    /** The tool row for the player: inside a room the Episodes tool goes (it only changes episode) and "Leave Watch together" is added at the end. */
    fun tools(tools: List<TvTool>, inRoom: Boolean): List<TvTool> =
        if (!inRoom) tools else tools.filterNot { it.key == EPISODES_TOOL_KEY } + TvTool(LEAVE_TOOL_KEY, LEAVE_TOOL_LABEL)

    /**
     * True when the player has a picture of the room's title to compare: not before the player exists or the first title has opened, not while
     * a sentence replaces the player (a title that would not start), and not while another title is being opened (the player still shows the
     * old picture under the new file's name).
     */
    fun playerReady(hasPlayer: Boolean, hasManifest: Boolean, showingProblem: Boolean, opening: Boolean): Boolean =
        hasPlayer && hasManifest && !showingProblem && !opening
}
