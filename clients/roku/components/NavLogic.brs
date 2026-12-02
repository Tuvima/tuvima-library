' Remote navigation and per-device settings, the pure logic (spec tv-speed-and-remote-navigation, WP2 and WP4).
'
' Everything here is plain data in, plain data out: no nodes, no scene state, no network. The scene includes this file and
' draws what it decides. A structure check (tests/build/roku-navigation.test.mjs) keeps it free of UI calls.

' ---- Back (D5): always up one level, and out of the app only from Home after a confirmation ---------------------------

' What kind of list a view key stands for: home, lane (Watch, Read or Listen), search, collection, universe or empty.
function navViewKind(viewKey as String) as String
    if viewKey = "home" then return "home"
    if Left(viewKey, 5) = "lane:" then return "lane"
    if viewKey = "search" then return "search"
    if Left(viewKey, 11) = "collection:" then return "collection"
    if Left(viewKey, 9) = "universe:" then return "universe"
    return ""
end function

' ctx: { screen, view, inCollection, inUniverse, fromUniverse, searchResultsShown }
'   screen: server, pairing, settings, profiles, search, library
'   view: what navViewKind says for the list on screen
'   fromUniverse: the collection on screen was opened from a Universe's Series list
' Returns the one thing Back does: exit-confirm, pairing-to-server, show-library, show-search, home, universe-series.
function navBackAction(ctx as Object) as String
    if ctx.screen = "pairing" then return "pairing-to-server"
    if ctx.screen = "settings" or ctx.screen = "profiles" then return "show-library"
    if ctx.screen = "search"
        ' The keyboard comes back to what was on screen before searching; once results replaced it, that is Home.
        if ctx.searchResultsShown = true then return "home"
        return "show-library"
    end if
    if ctx.screen = "library"
        if ctx.inCollection = true
            if ctx.fromUniverse = true then return "universe-series"
            return "home"
        end if
        if ctx.inUniverse = true then return "home"
        if ctx.view = "search" then return "show-search"
        if ctx.view = "lane" or ctx.view = "collection" or ctx.view = "universe" then return "home"
    end if
    ' Home, the address screen, or nothing known: the only way out of the app, and it asks first.
    return "exit-confirm"
end function

function navExitTitle() as String
    return "Leave Library?"
end function

function navExitMessage() as String
    return "Press Exit to close Library, or Stay to keep browsing."
end function

function navExitButtons() as Object
    return ["Stay", "Exit"]
end function

' ---- Focus (D5): where a list's focus goes when its content is replaced -------------------------------------------

' The [row, item] to focus after content loads: the one remembered for this view, kept inside the new content.
' memory: { viewKey: [row, item] }; counts: how many items each row has now.
function navSavedPosition(memory as Object, viewKey as String, counts as Object) as Object
    saved = memory[viewKey]
    if saved = invalid or counts.Count() = 0 then return [0, 0]
    row = saved[0]
    if row > counts.Count() - 1 then row = counts.Count() - 1
    if row < 0 then row = 0
    col = saved[1]
    if col > counts[row] - 1 then col = counts[row] - 1
    if col < 0 then col = 0
    return [row, col]
end function

' Where focus lands when content finishes loading: it stays if it is already on this screen (the rows or the top buttons),
' and goes to the rows only when it was somewhere else (a keyboard, a list that was just left, nowhere).
function navFocusAfterLoad(focusOnScreen as Boolean) as String
    if focusOnScreen then return "stay"
    return "rows"
end function

' ---- Long rows (D5): Rewind and Fast-forward jump a page and wrap at the ends --------------------------------------

function navJumpSize() as Integer
    return 10
end function

' The item to focus after Rewind (rev) or Fast-forward (fwd) on a row of count items; short rows stay where they are.
function navJumpColumn(key as String, col as Integer, count as Integer) as Integer
    page = navJumpSize()
    if count <= page then return col
    if key = "fwd"
        if col >= count - 1 then return 0
        target = col + page
        if target > count - 1 then target = count - 1
        return target
    else if key = "rev"
        if col <= 0 then return count - 1
        target = col - page
        if target < 0 then target = 0
        return target
    end if
    return col
end function

' The small line over the detail text of a long row ("3 of 48 · Rewind or Fast-forward jumps 10"); empty for a short row.
function navRowHint(col as Integer, count as Integer) as String
    page = navJumpSize()
    if count <= page then return ""
    place = col + 1
    return place.ToStr() + " of " + count.ToStr() + " · Rewind or Fast-forward jumps " + page.ToStr()
end function

' ---- Smaller Home rows (D7) ----------------------------------------------------------------------------------------

' Cards per Home row on first paint, and per page after that.
function navRowPageSize() as Integer
    return 12
end function

' True when the focused tile (col, counted from 0) of a row holding count cards is near enough to the end to read the next page:
' the Engine said the row has more (hasMore) and no page is already coming (busy).
function navShouldLoadMore(col as Integer, count as Integer, hasMore as Boolean, busy as Boolean) as Boolean
    if not hasMore then return false
    if busy then return false
    if count <= 0 or col < 0 then return false
    return count - 1 - col <= 4
end function

' ---- Play on a focused tile (D5) -----------------------------------------------------------------------------------

' Play starts a title; a collection, a Universe, a Series of a Universe or a photo is only opened with Select.
function navPlayable(kind as String) as Boolean
    if kind = "collection" or kind = "universe" or kind = "universeSeries" or kind = "photo" then return false
    return true
end function

' ---- PIN entry with number keys (D5) -------------------------------------------------------------------------------

' A keyboard or the mobile app sends a digit as lit_5; the remote itself has no number keys.
function navDigitFromKey(key as String) as String
    if Len(key) = 5 and Left(key, 4) = "lit_"
        digit = Right(key, 1)
        if digit >= "0" and digit <= "9" then return digit
    end if
    return ""
end function

' The dialog's PIN is four digits wide.
function navPinLength() as Integer
    return 4
end function

' The PIN after a key: a digit is added (up to maxLength), backspace removes the last one, anything else changes nothing.
function navPinApply(pin as String, key as String, maxLength as Integer) as String
    digit = navDigitFromKey(key)
    if digit <> ""
        if Len(pin) >= maxLength then return pin
        return pin + digit
    end if
    if key = "backspace" and Len(pin) > 0 then return Left(pin, Len(pin) - 1)
    return pin
end function

' ---- Row density (D6) ----------------------------------------------------------------------------------------------

' The row list's shape for a density: tile size, row height, rows on screen and the gap between tiles.
function navDensity(name as String) as Object
    if name = "compact" then return { name: "compact", tile: [160, 180], rowH: 220, rows: 3, spacing: 16 }
    if name = "large" then return { name: "large", tile: [340, 380], rowH: 430, rows: 1, spacing: 28 }
    return { name: "normal", tile: [260, 300], rowH: 330, rows: 2, spacing: 24 }
end function

function navNextDensity(name as String) as String
    if name = "normal" then return "compact"
    if name = "compact" then return "large"
    return "normal"
end function

function navDensityLabel(name as String) as String
    if name = "compact" then return "Compact"
    if name = "large" then return "Large"
    return "Normal"
end function

' How many placeholder tiles fit across a row of the 1760 pixel list.
function navSkeletonTiles(name as String) as Integer
    d = navDensity(name)
    return Int((1760 + d.spacing) / (d.tile[0] + d.spacing))
end function

' ---- Reduce animation (D4) -----------------------------------------------------------------------------------------

' A device is low-end when it draws with the older graphics platform or runs its screen at the 720p UI size.
function navLowEndDevice(graphicsPlatform as String, uiResolutionName as String) as Boolean
    if LCase(graphicsPlatform) = "directfb" then return true
    if LCase(uiResolutionName) = "hd" then return true
    return false
end function

' The person's saved choice ("on" or "off") wins; with none saved, low-end devices start with animation reduced.
function navReduceAnimation(stored as String, lowEnd as Boolean) as Boolean
    if stored = "on" then return true
    if stored = "off" then return false
    return lowEnd
end function

function navStoredFlag(value as Boolean) as String
    if value then return "on"
    return "off"
end function

' ---- Settings screen -----------------------------------------------------------------------------------------------

function navSettingsRows(density as String, reduceAnimation as Boolean) as Object
    state = "Off"
    if reduceAnimation then state = "On"
    return ["Row density: " + navDensityLabel(density), "Reduce animation: " + state]
end function
