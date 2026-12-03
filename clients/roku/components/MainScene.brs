sub init()
    m.serverGroup = m.top.findNode("serverGroup")
    m.pairingGroup = m.top.findNode("pairingGroup")
    m.libraryGroup = m.top.findNode("libraryGroup")
    m.searchGroup = m.top.findNode("searchGroup")
    m.keyboard = m.top.findNode("serverKeyboard")
    m.rows = m.top.findNode("libraryRows")
    m.video = m.top.findNode("video")
    m.nav = m.top.findNode("navButtons")
    m.profileGroup = m.top.findNode("profileGroup")
    m.profileList = m.top.findNode("profileList")
    m.photoGroup = m.top.findNode("photoGroup")
    m.photoViewer = m.top.findNode("photoViewer")
    m.photoIds = []
    m.photoIndex = 0
    m.photoCounter = 0
    m.inCollection = false
    m.inUniverse = false
    m.universePage = invalid
    m.universeName = ""
    m.status = m.top.findNode("status")
    m.api = m.top.findNode("api")
    m.pairingTimer = m.top.findNode("pairingTimer")
    m.heartbeatTimer = m.top.findNode("heartbeatTimer")
    m.registry = CreateObject("roRegistrySection", "tuvima.native.v1")
    m.pendingOperation = ""
    m.api.observeField("result", "onApiResult")
    m.api.observeField("error", "onApiError")
    m.api.observeField("tokenUpdate", "onTokenUpdate")
    m.top.findNode("connectButton").observeField("buttonSelected", "onConnect")
    m.top.findNode("homeButton").observeField("buttonSelected", "loadHome")
    m.top.findNode("watchButton").observeField("buttonSelected", "loadWatch")
    m.top.findNode("readButton").observeField("buttonSelected", "loadRead")
    m.top.findNode("listenButton").observeField("buttonSelected", "loadListen")
    m.top.findNode("searchButton").observeField("buttonSelected", "showSearch")
    m.top.findNode("profilesButton").observeField("buttonSelected", "loadProfiles")
    m.profileList.observeField("itemSelected", "onProfileSelected")
    m.top.findNode("submitSearchButton").observeField("buttonSelected", "submitSearch")
    m.rows.observeField("rowItemFocused", "onItemFocused")
    m.rows.observeField("rowItemSelected", "onItemSelected")
    m.video.observeField("state", "onVideoState")
    m.pairingTimer.observeField("fire", "pollPairing")
    m.heartbeatTimer.observeField("fire", "sendHeartbeat")
    m.panel = m.top.findNode("panel")
    m.findWindow = m.top.findNode("findWindow")
    m.panel.observeField("selection", "onPanelSelection")
    m.panel.observeField("closeRequested", "onPanelClose")
    m.findWindow.observeField("closed", "onFindClosed")
    m.findWindow.observeField("tokenUpdate", "onSideToken")
    ' Music: the Lyrics panel follows the song position (the Options key opens it while a song plays).
    m.lyricsPanel = m.top.findNode("lyricsPanel")
    m.lyricsPanel.observeField("selection", "onLyricsSelection")
    m.lyricsPanel.observeField("closeRequested", "onLyricsClose")
    m.video.observeField("position", "onVideoPosition")
    m.activeIsMusic = false
    m.lyricsParsed = invalid
    m.lyricsStatus = "loading"
    m.lyricsUpdating = false
    m.lyricsAvailable = false
    m.lyricsResume = false
    m.sideTasks = {}
    m.sideCounter = 0
    m.subtitleTracks = []
    m.activeSubtitleId = ""
    m.findAvailable = false
    m.subtitleFileCounter = 0
    m.pendingSubtitleTrack = invalid
    m.pendingTrack = invalid
    m.subtitleLanguage = invalid
    m.sideMode = ""
    m.lastTitle = ""
    ' Remote navigation (spec tv-speed-and-remote-navigation): where each list had focus, the list on screen, the open dialogs.
    m.settingsGroup = m.top.findNode("settingsGroup")
    m.settingsList = m.top.findNode("settingsList")
    m.skeleton = m.top.findNode("skeleton")
    m.skeletonPulse = m.top.findNode("skeletonPulse")
    m.rowHint = m.top.findNode("rowHint")
    m.focusMemory = {}
    m.pendingRestore = invalid
    ' Home rows the Engine cut short read their next page near the end of the row (spec tv-speed-and-remote-navigation D7).
    m.rowShelves = []
    m.moreBusy = false
    m.pendingMore = invalid
    m.viewKey = ""
    m.pendingViewKey = ""
    m.skeletonDrawn = ""
    m.exitDialog = invalid
    m.pinDialog = invalid
    m.top.findNode("settingsButton").observeField("buttonSelected", "showSettings")
    m.settingsList.observeField("itemSelected", "onSettingSelected")
    loadSettings()
    initPlayer()

    server = m.registry.Read("server")
    token = m.registry.Read("access_token")
    refreshToken = m.registry.Read("refresh_token")
    if server = ""
        showServer()
    else
        m.api.serverOrigin = server
        m.api.accessToken = token
        m.api.refreshToken = refreshToken
        if token = "" then beginPairing() else loadHome()
    end if
end sub

sub showServer()
    m.serverGroup.visible = true
    m.pairingGroup.visible = false
    m.libraryGroup.visible = false
    m.keyboard.setFocus(true)
end sub

sub onConnect()
    server = m.keyboard.text
    while Right(server, 1) = "/": server = Left(server, Len(server) - 1): end while
    if Left(server, 7) <> "http://" and Left(server, 8) <> "https://"
        m.status.text = "Enter a complete HTTP or HTTPS Dashboard address."
        return
    end if
    m.registry.Write("server", server)
    m.registry.Flush()
    m.api.serverOrigin = server
    runApi("discover", {})
end sub

sub beginPairing()
    payload = {
        client_id: "tuvima-roku",
        client_name: "Library for Roku",
        client_version: "0.1.0",
        device_name: "Roku",
        device_class: "television",
        scope: "library.read artwork.read progress.read progress.write queue.read queue.write playback.read playback.write view.personal.read",
        capabilities: {
            schema_version: 1,
            containers: ["mp4", "mpegts"],
            video_codecs: ["h264", "hevc", "vp9"],
            audio_codecs: ["aac", "ac3", "eac3"],
            subtitle_formats: ["webvtt", "vtt"],
            protocols: ["https", "http-range", "hls"],
            max_width: 3840,
            max_height: 2160,
            max_audio_channels: 8,
            supports_hdr: true,
            supports_playback_speed: false,
            supports_offline_downloads: false
        }
    }
    runApi("pair", payload)
end sub

sub pollPairing()
    if m.retryAssetId <> invalid
        assetId = m.retryAssetId
        m.retryAssetId = invalid
        m.pairingTimer.control = "stop"
        runApi("manifest", { assetId: assetId })
        return
    end if
    if m.deviceCode = invalid then return
    runApi("token", {
        grant_type: "urn:ietf:params:oauth:grant-type:device_code",
        client_id: "tuvima-roku",
        device_code: m.deviceCode
    })
end sub

sub clearBrowseState()
    ' Leaving a collection or a Universe's Series list for good; Back from either must never stay armed.
    m.inCollection = false
    m.inUniverse = false
    m.universePage = invalid
    m.universeName = ""
end sub

sub loadHome()
    if not beginLoading("home") then return
    clearBrowseState()
    m.homePage = invalid
    m.continuePage = invalid
    m.collectionsPage = invalid
    m.photosPage = invalid
    runApi("home", { limit: navRowPageSize() })
end sub
sub loadWatch(): loadLane("watch"): end sub
sub loadRead(): loadLane("read"): end sub
sub loadListen(): loadLane("listen"): end sub

sub loadLane(lane as String)
    if not beginLoading("lane:" + lane) then return
    clearBrowseState()
    runApi("browse", { lane: lane })
end sub

sub showSearch()
    m.libraryGroup.visible = false
    m.settingsGroup.visible = false
    m.searchGroup.visible = true
    m.top.findNode("searchKeyboard").setFocus(true)
end sub

sub submitSearch()
    query = m.top.findNode("searchKeyboard").text
    if query <> "" then runApi("search", { query: query })
end sub

' ---- Loading placeholders and focus (spec tv-speed-and-remote-navigation D5, section 4) --------------------------------
' While a list loads, quiet tile shapes stand where the rows will be. The list on screen is hidden, not thrown away, so a
' failed load puts it back; when the new content arrives focus stays where it is and each list returns to the spot it had.

' Starts a load that replaces the list on screen. False when the shared task is busy (nothing is changed then).
function beginLoading(viewKey as String) as Boolean
    if m.api.state = "RUN" then return false
    m.pendingViewKey = viewKey
    m.serverGroup.visible = false
    m.pairingGroup.visible = false
    m.profileGroup.visible = false
    m.searchGroup.visible = false
    m.settingsGroup.visible = false
    m.libraryGroup.visible = true
    ' A screen that is being left must not keep the remote: the scene takes it until the rows (or the person) say otherwise.
    if not m.libraryGroup.isInFocusChain() then m.top.setFocus(true)
    drawSkeleton()
    m.rows.visible = false
    m.skeleton.visible = true
    if not m.reduceAnimation then m.skeletonPulse.control = "start"
    return true
end function

sub endLoading()
    m.skeleton.visible = false
    m.skeletonPulse.control = "stop"
    m.rows.visible = true
end sub

sub drawSkeleton()
    if m.skeletonDrawn = m.density then return
    m.skeletonDrawn = m.density
    shape = navDensity(m.density)
    while m.skeleton.getChildCount() > 0
        m.skeleton.removeChildIndex(0)
    end while
    tiles = navSkeletonTiles(m.density)
    for r = 0 to shape.rows - 1
        label = CreateObject("roSGNode", "Rectangle")
        label.width = 220
        label.height = 22
        label.color = "#1B1824"
        label.translation = [0, r * shape.rowH + 4]
        m.skeleton.appendChild(label)
        for c = 0 to tiles - 1
            tile = CreateObject("roSGNode", "Rectangle")
            tile.width = shape.tile[0]
            tile.height = shape.tile[1]
            tile.color = "#1B1824"
            tile.translation = [c * (shape.tile[0] + shape.spacing), r * shape.rowH + 40]
            m.skeleton.appendChild(tile)
        end for
    end for
end sub

' ---- Per-device settings (D4 and D6): row density and Reduce animation, kept in the registry -------------------------

sub loadSettings()
    m.density = m.registry.Read("row_density")
    if m.density <> "compact" and m.density <> "large" then m.density = "normal"
    info = CreateObject("roDeviceInfo")
    uiName = ""
    resolution = info.GetUIResolution()
    if resolution <> invalid and resolution.name <> invalid then uiName = resolution.name
    lowEnd = navLowEndDevice(info.GetGraphicsPlatform(), uiName)
    m.reduceAnimation = navReduceAnimation(m.registry.Read("reduce_animation"), lowEnd)
    applyDensity()
    applyAnimation()
end sub

sub applyDensity()
    shape = navDensity(m.density)
    m.rows.itemSize = [1760, shape.rowH]
    m.rows.rowItemSize = [shape.tile]
    m.rows.rowItemSpacing = [[shape.spacing, 0]]
    m.rows.numRows = shape.rows
end sub

sub applyAnimation()
    if m.reduceAnimation
        m.rows.focusAnimationStyle = "fixedFocus"
        m.rows.rowFocusAnimationStyle = "fixedFocus"
        m.skeletonPulse.control = "stop"
    else
        m.rows.focusAnimationStyle = "floatingFocus"
        m.rows.rowFocusAnimationStyle = "floatingFocus"
    end if
end sub

sub showSettings()
    m.libraryGroup.visible = false
    m.settingsGroup.visible = true
    drawSettings(0)
    m.settingsList.setFocus(true)
end sub

sub drawSettings(focusIndex as Integer)
    root = CreateObject("roSGNode", "ContentNode")
    for each line in navSettingsRows(m.density, m.reduceAnimation)
        entry = root.CreateChild("ContentNode")
        entry.title = line
    end for
    m.settingsList.content = root
    m.settingsList.jumpToItem = focusIndex
end sub

sub onSettingSelected()
    index = m.settingsList.itemSelected
    if index = 0
        m.density = navNextDensity(m.density)
        m.registry.Write("row_density", m.density)
        applyDensity()
    else if index = 1
        m.reduceAnimation = not m.reduceAnimation
        m.registry.Write("reduce_animation", navStoredFlag(m.reduceAnimation))
        applyAnimation()
    end if
    m.registry.Flush()
    drawSettings(index)
end sub

sub runApi(operation as String, payload as Object)
    if m.api.state = "RUN" then return
    m.pendingOperation = operation
    m.api.operation = operation
    m.api.payload = payload
    m.api.control = "RUN"
end sub

sub onApiResult()
    result = m.api.result
    if result = invalid then return
    operation = result.operation
    value = result.value
    if operation = "discover"
        supported = false
        for each version in value.supported_api_versions: if version = "1" then supported = true
        end for
        if not supported then m.status.text = "This server does not support API v1.": return
        beginPairing()
    else if operation = "pair"
        m.deviceCode = value.device_code
        m.top.findNode("verificationUri").text = value.verification_uri
        m.top.findNode("userCode").text = value.user_code
        m.pairingTimer.duration = value.interval
        m.serverGroup.visible = false
        m.pairingGroup.visible = true
        m.pairingTimer.control = "start"
    else if operation = "token"
        m.pairingTimer.control = "stop"
        m.api.accessToken = value.access_token
        m.api.refreshToken = value.refresh_token
        m.registry.Write("access_token", value.access_token)
        m.registry.Write("refresh_token", value.refresh_token)
        m.registry.Flush()
        loadHome()
    else if operation = "home"
        ' Home is followed by Continue, Collections, and Photos; each one is optional and a failure only drops its row.
        m.homePage = value
        runApi("continue", {})
    else if operation = "homeShelf"
        appendHomeRow(value)
    else if operation = "continue"
        m.continuePage = value
        runApi("collections", {})
    else if operation = "collections"
        m.collectionsPage = value
        runApi("photos", {})
    else if operation = "photos"
        m.photosPage = value
        showHomeRows()
    else if operation = "browse"
        showLibrary(value, m.pendingViewKey)
    else if operation = "collectionItems"
        showCollectionItems(value)
    else if operation = "universe"
        showUniverse(value)
    else if operation = "photoFile"
        showPhoto(value)
    else if operation = "profiles"
        showProfiles(value)
    else if operation = "switchProfile"
        m.profileGroup.visible = false
        loadHome()
    else if operation = "search"
        showSearchResults(value)
    else if operation = "details"
        showDetails(value)
    else if operation = "manifest"
        playManifest(value)
    end if
end sub

sub onTokenUpdate()
    tokens = m.api.tokenUpdate
    if tokens = invalid then return
    m.registry.Write("access_token", tokens.accessToken)
    m.registry.Write("refresh_token", tokens.refreshToken)
    m.registry.Flush()
end sub

sub onApiError()
    error = m.api.error
    if error = invalid then return
    if error.operation = "token" and (error.code = "authorization_pending" or error.code = "slow_down")
        if error.interval <> invalid then m.pairingTimer.duration = error.interval
        return
    end if
    ' A page of a Home row that could not be read leaves the row as it is; it is asked for again when the focus next nears its end.
    if error.operation = "homeShelf" then m.moreBusy = false
    if error.status = 401
        m.registry.Delete("access_token")
        m.registry.Delete("refresh_token")
        m.registry.Flush()
    else if error.operation = "homeShelf"
        m.status.text = "Could not load more of this row. Move along it to try again."
        return
    else if error.operation = "continue"
        runApi("collections", {})
        return
    else if error.operation = "collections"
        runApi("photos", {})
        return
    else if error.operation = "photos"
        if error.status = 403 then m.status.text = photoDeniedText()
        showHomeRows()
        return
    else if error.operation = "photoFile"
        if error.status = 403 then m.status.text = photoDeniedText() else m.status.text = error.description
        return
    else if error.operation = "switchProfile"
        if error.status = 428
            showPinDialog()
            return
        else if error.status = 403
            m.status.text = "That person is not available to this device."
            return
        else if error.status = 409
            m.status.text = "That person is already active on this device."
            return
        else if error.status = 429
            m.status.text = "Too many wrong PINs. Try again later."
            return
        end if
    end if
    ' A failed load puts the list that was on screen back.
    endLoading()
    m.status.text = error.description
end sub

function photoDeniedText() as String
    return "Photo access was not allowed for this device. Re-pair and tick photos and videos to enable it"
end function

sub showLibrary(page as Object, viewKey as String)
    ' Focus that is already on this screen (the rows or the top buttons) stays where the person put it; it only goes to the
    ' rows when it was somewhere else (spec tv-speed-and-remote-navigation D5).
    keepFocus = m.libraryGroup.visible and m.libraryGroup.isInFocusChain()
    endLoading()
    ' Every fresh list starts outside a collection / Universe; the callers that are one set their flag after this returns.
    m.inCollection = false
    m.inUniverse = false
    m.serverGroup.visible = false
    m.pairingGroup.visible = false
    m.libraryGroup.visible = true
    m.searchGroup.visible = false
    m.profileGroup.visible = false
    root = CreateObject("roSGNode", "ContentNode")
    for each shelf in page.shelves
        row = root.CreateChild("ContentNode")
        row.title = shelf.title
        for each card in shelf.items
            row.AppendChild(cardNode(card))
        end for
    end for
    ' The rows' shelves, in order: a row the Engine cut short (hasMore) grows in place as the focus nears its end.
    m.rowShelves = page.shelves
    counts = []
    for each shelf in page.shelves
        counts.Push(shelf.items.Count())
    end for
    restore = navSavedPosition(m.focusMemory, viewKey, counts)
    m.viewKey = viewKey
    m.pendingRestore = restore
    m.rows.content = root
    if counts.Count() > 0 then m.rows.jumpToRowItem = restore
    if navFocusAfterLoad(keepFocus) = "rows" then m.rows.setFocus(true)
end sub

' One tile of a row: the card's title, picture and what a press on it opens or plays.
function cardNode(card as Object) as Object
    item = CreateObject("roSGNode", "ContentNode")
    item.title = card.title
    item.description = card.description
    artwork = card.artwork
    if artwork <> invalid
        if artwork.coverLargeUrl <> invalid then item.HDPosterUrl = absoluteMediaUrl(artwork.coverLargeUrl)
        if item.HDPosterUrl = "" and artwork.squareLargeUrl <> invalid then item.HDPosterUrl = absoluteMediaUrl(artwork.squareLargeUrl)
        if item.HDPosterUrl = "" and artwork.backgroundLargeUrl <> invalid then item.HDPosterUrl = absoluteMediaUrl(artwork.backgroundLargeUrl)
    end if
    assetId = ""
    if card.assetId <> invalid then assetId = card.assetId
    for each action in card.actions
        if action.assetId <> invalid then assetId = action.assetId: exit for
    end for
    kind = ""
    if card.kind <> invalid then kind = card.kind
    mediaKind = ""
    if card.mediaKind <> invalid then mediaKind = card.mediaKind
    item.AddFields({ kind: kind, mediaKind: mediaKind, assetId: assetId, entityId: card.id, entityType: detailEntityType(card.mediaType), mediaType: card.mediaType, httpHeaders: { Authorization: "Bearer " + m.api.accessToken } })
    item.AddFields(playFields(card))
    return item
end function

' What the player needs to know about a card (the work, the show, the episode), read again when the card is selected.
function playFields(card as Object) as Object
    fields = { workId: faStr(card.workId), showId: "", subject: faStr(card.subject), seasonNo: 0, episodeNo: 0, epTitle: "", playTitle: faStr(card.title), sortYear: wireCount(card.sortYear) }
    context = card.episodeContext
    if context <> invalid
        if faStr(context.episodeWorkId) <> "" then fields.workId = faStr(context.episodeWorkId)
        fields.showId = faStr(context.showWorkId)
        fields.seasonNo = wireCount(context.seasonNumber)
        fields.episodeNo = wireCount(context.episodeNumber)
        fields.epTitle = faStr(context.episodeTitle)
        if faStr(context.showTitle) <> "" then fields.playTitle = faStr(context.showTitle)
    end if
    return fields
end function

sub onItemFocused()
    location = m.rows.rowItemFocused
    if location = invalid or m.rows.content = invalid then return
    ' New content first reports item 0 of row 0 before the jump back to the remembered spot; that one is not a choice.
    if m.pendingRestore <> invalid
        if location[0] = 0 and location[1] = 0 and (m.pendingRestore[0] <> 0 or m.pendingRestore[1] <> 0) then return
        m.pendingRestore = invalid
    end if
    m.focusMemory[m.viewKey] = [location[0], location[1]]
    row = m.rows.content.getChild(location[0])
    item = row.getChild(location[1])
    m.top.findNode("detailTitle").text = item.title
    m.top.findNode("detailText").text = item.description
    m.rowHint.text = navRowHint(location[1], row.getChildCount())
    maybeLoadMoreRow(location[0], location[1], row.getChildCount())
end sub

' Reads the next page of a Home row the Engine cut short when the focus gets near its last loaded tile.
sub maybeLoadMoreRow(rowIndex as Integer, col as Integer, count as Integer)
    if m.viewKey <> "home" or rowIndex >= m.rowShelves.Count() then return
    shelf = m.rowShelves[rowIndex]
    hasMore = false
    if shelf.hasMore <> invalid then hasMore = (shelf.hasMore = true)
    if shelf.key = invalid then return
    if not navShouldLoadMore(col, count, hasMore, m.moreBusy) then return
    if m.api.state = "RUN" then return
    m.moreBusy = true
    m.pendingMore = { row: rowIndex, key: shelf.key }
    runApi("homeShelf", { key: shelf.key, offset: count, limit: navRowPageSize() })
end sub

' Adds a page the Engine sent to the end of its row, and to the page kept for when Home is drawn again.
sub appendHomeRow(page as Object)
    m.moreBusy = false
    pending = m.pendingMore
    m.pendingMore = invalid
    if pending = invalid or m.viewKey <> "home" or pending.row >= m.rowShelves.Count() then return
    shelf = m.rowShelves[pending.row]
    if shelf.key <> pending.key or page.shelf = invalid or page.shelf.items = invalid then return
    node = m.rows.content.getChild(pending.row)
    if node = invalid then return
    for each card in page.shelf.items
        shelf.items.Push(card)
        node.AppendChild(cardNode(card))
    end for
    more = false
    if page.hasMore <> invalid then more = (page.hasMore = true)
    shelf.hasMore = more and page.shelf.items.Count() > 0
end sub

sub onItemSelected()
    location = m.rows.rowItemSelected
    item = m.rows.content.getChild(location[0]).getChild(location[1])
    m.lastTitle = item.title
    if item.kind = "collection"
        ' A plain collection opened from Home: Back returns Home, not to a Universe.
        m.collectionName = item.title
        if not beginLoading("collection:" + item.title) then return
        m.universePage = invalid
        runApi("collectionItems", { id: item.entityId })
    else if item.kind = "universe"
        m.universeName = item.title
        if not beginLoading("universe:" + item.title) then return
        runApi("universe", { qid: item.entityId })
    else if item.kind = "universeSeries"
        ' m.universePage stays set so Back from the items returns to the Series list.
        m.collectionName = item.title
        if not beginLoading("collection:" + item.title) then return
        runApi("collectionItems", { id: item.entityId })
    else if item.kind = "photo"
        openPhoto(item)
    else
        startItem(item)
    end if
end sub

' Starts a title: straight to its stream when the card carries one, otherwise through its details.
sub startItem(item as Object)
    if item.assetId <> ""
        m.pendingMeta = metaFromItem(item)
        runApi("manifest", { assetId: item.assetId })
    else if item.entityId <> ""
        m.pendingMeta = metaFromItem(item)
        if m.pendingMeta.workId = "" then m.pendingMeta.workId = item.entityId
        runApi("details", { entityType: item.entityType, id: item.entityId })
    end if
end sub

' The remote's Play key on a focused tile plays it; collections, Universes and photos only open with Select.
sub playFocusedTile()
    location = m.rows.rowItemFocused
    if location = invalid or m.rows.content = invalid then return
    item = m.rows.content.getChild(location[0]).getChild(location[1])
    if item = invalid then return
    if not navPlayable(item.kind) then return
    m.lastTitle = item.title
    startItem(item)
end sub

' Rewind and Fast-forward move a page along a long row and wrap at its ends.
sub jumpAlongRow(key as String)
    location = m.rows.rowItemFocused
    if location = invalid or m.rows.content = invalid then return
    count = m.rows.content.getChild(location[0]).getChildCount()
    target = navJumpColumn(key, location[1], count)
    if target <> location[1] then m.rows.jumpToRowItem = [location[0], target]
end sub

sub showHomeRows()
    page = { shelves: [] }
    if m.continuePage <> invalid and m.continuePage.shelves <> invalid
        for each shelf in m.continuePage.shelves
            if shelf.items <> invalid and shelf.items.Count() > 0 then page.shelves.Push(shelf)
        end for
    end if
    if m.homePage <> invalid and m.homePage.shelves <> invalid
        for each shelf in m.homePage.shelves
            ' Home carries its own cross-media continue shelf; the dedicated Continue row above replaces it.
            if shelf.key <> "continue" then page.shelves.Push(shelf)
        end for
    end if
    if m.collectionsPage <> invalid and m.collectionsPage.items <> invalid and m.collectionsPage.items.Count() > 0
        shelf = { title: "Collections", items: [] }
        for each entry in m.collectionsPage.items
            cover = invalid
            if entry.cover_artwork_url <> invalid then cover = entry.cover_artwork_url
            ' A Universe entry opens its Series list; the QID rides in the tile id so the selection handler can read it.
            tileKind = "collection"
            tileId = entry.id
            qid = universeQidFor(entry)
            if qid <> ""
                tileKind = "universe"
                tileId = qid
            end if
            shelf.items.Push({
                id: tileId,
                assetId: invalid,
                kind: tileKind,
                mediaType: "collection",
                title: entry.name,
                description: entry.item_count.ToStr() + " items",
                artwork: { coverLargeUrl: cover },
                actions: []
            })
        end for
        page.shelves.Push(shelf)
    end if
    if m.photosPage <> invalid and m.photosPage.months <> invalid
        shelf = { title: "Photos", items: [] }
        for each month in m.photosPage.months
            for each photo in month.items
                title = "Photo"
                if photo.title <> invalid then title = photo.title
                shelf.items.Push({
                    id: photo.id,
                    assetId: invalid,
                    kind: "photo",
                    mediaKind: photo.media_kind,
                    mediaType: "photo",
                    title: title,
                    description: "",
                    artwork: { coverLargeUrl: photo.thumbnail_url },
                    actions: []
                })
            end for
        end for
        if shelf.items.Count() > 0 then page.shelves.Push(shelf)
    end if
    showLibrary(page, "home")
end sub

sub showCollectionItems(response as Object)
    shelf = { title: m.collectionName, items: [] }
    for each entry in response.items
        creator = ""
        if entry.creator <> invalid then creator = entry.creator
        shelf.items.Push({
            id: entry.work_id,
            assetId: invalid,
            mediaType: entry.media_type,
            title: entry.title,
            description: creator,
            artwork: { coverLargeUrl: entry.cover_url },
            actions: []
        })
    end for
    showLibrary({ shelves: [shelf] }, "collection:" + m.collectionName)
    m.inCollection = true
end sub

function isQid(value as Dynamic) as Boolean
    if value = invalid then return false
    if Type(value) <> "roString" and Type(value) <> "String" then return false
    matcher = CreateObject("roRegex", "^Q[0-9]+$", "")
    return matcher.IsMatch(value)
end function

' The Universe QID of a Collections entry: universe_qid, else a QID-shaped system_key; empty when the entry is not a Universe.
function universeQidFor(entry as Object) as String
    if entry.group_type = invalid then return ""
    if LCase(entry.group_type) <> "universe" then return ""
    if isQid(entry.universe_qid) then return entry.universe_qid
    if isQid(entry.system_key) then return entry.system_key
    return ""
end function

function wireCount(value as Dynamic) as Integer
    if value = invalid then return 0
    kind = Type(value)
    if kind = "roInt" or kind = "roInteger" or kind = "Integer" or kind = "roFloat" or kind = "Float" or kind = "roDouble" or kind = "Double" or kind = "roLongInteger" or kind = "LongInteger"
        return Int(value)
    end if
    return 0
end function

function itemCountText(count as Integer) as String
    if count = 1 then return "1 item"
    return count.ToStr() + " items"
end function

' The short line under a Series tile: its run count, or the Also count when the run is empty (never "0 items"); empty text means skip the Series.
function seriesCountLine(itemCount as Integer, alsoCount as Integer) as String
    if itemCount > 0 then return itemCountText(itemCount)
    if alsoCount > 0 then return "Also in this world · " + itemCountText(alsoCount)
    return ""
end function

function firstCardCover(source as Dynamic) as Dynamic
    if source = invalid then return invalid
    if source.items = invalid or source.items.Count() = 0 then return invalid
    artwork = source.items[0].artwork
    if artwork = invalid then return invalid
    if artwork.coverLargeUrl <> invalid then return artwork.coverLargeUrl
    if artwork.coverUrl <> invalid then return artwork.coverUrl
    return invalid
end function

sub showUniverse(response as Object)
    m.universePage = response
    showUniverseSeries(response)
end sub

' The Universe's Series list (Series only on Roku): one tile per shelf in the Engine's order.
sub showUniverseSeries(page as Object)
    title = m.universeName
    if page.name <> invalid and page.name <> "" then title = page.name
    row = { title: title, items: [] }
    if page.shelves <> invalid
        for each entry in page.shelves
            itemCount = wireCount(entry.item_count)
            alsoCount = wireCount(entry.also_in_this_world_count)
            also = entry.also_in_this_world
            if alsoCount = 0 and also <> invalid and also.items <> invalid then alsoCount = also.items.Count()
            line = seriesCountLine(itemCount, alsoCount)
            if line <> "" and entry.collection_id <> invalid
                name = "Series"
                if entry.shelf <> invalid and entry.shelf.title <> invalid and entry.shelf.title <> "" then name = entry.shelf.title
                cover = invalid
                if itemCount > 0 then cover = firstCardCover(entry.shelf)
                if cover = invalid then cover = firstCardCover(also)
                row.items.Push({
                    id: entry.collection_id,
                    assetId: invalid,
                    kind: "universeSeries",
                    mediaType: "collection",
                    title: name,
                    description: line,
                    artwork: { coverLargeUrl: cover },
                    actions: []
                })
            end if
        end for
    end if
    if row.items.Count() = 0
        m.universePage = invalid
        endLoading()
        m.status.text = "This Universe has no Series to show yet."
        return
    end if
    showLibrary({ shelves: [row] }, "universe:" + m.universeName)
    m.inUniverse = true
end sub

sub openPhoto(item as Object)
    if item.mediaKind = "video"
        m.status.text = "Videos from your photo library are not played on Roku."
        return
    end if
    ' Collect the photo ids in row order so left and right can step through them.
    m.photoIds = []
    m.photoIndex = 0
    row = m.rows.content.getChild(m.rows.rowItemSelected[0])
    for i = 0 to row.getChildCount() - 1
        entry = row.getChild(i)
        if entry.mediaKind <> "video"
            if entry.entityId = item.entityId then m.photoIndex = m.photoIds.Count()
            m.photoIds.Push(entry.entityId)
        end if
    end for
    loadPhoto()
end sub

sub loadPhoto()
    m.photoCounter = (m.photoCounter + 1) mod 4
    runApi("photoFile", { id: m.photoIds[m.photoIndex], target: "tmp:/photo" + m.photoCounter.ToStr() + ".jpg" })
end sub

sub showPhoto(value as Object)
    m.photoViewer.uri = value.path
    m.photoGroup.visible = true
    m.top.setFocus(true)
end sub

sub closePhoto()
    m.photoGroup.visible = false
    m.rows.setFocus(true)
end sub

sub loadProfiles()
    runApi("profiles", {})
end sub

sub showProfiles(value as Object)
    root = CreateObject("roSGNode", "ContentNode")
    for each person in value.profiles
        entry = root.CreateChild("ContentNode")
        label = person.display_name
        if person.requires_pin then label = label + "  (PIN)"
        if person.is_active then label = label + "  - current"
        entry.title = label
        entry.AddFields({ profileId: person.profile_id })
    end for
    m.profileList.content = root
    m.libraryGroup.visible = false
    m.profileGroup.visible = true
    m.profileList.setFocus(true)
end sub

sub onProfileSelected()
    entry = m.profileList.content.getChild(m.profileList.itemSelected)
    m.pendingProfileId = entry.profileId
    runApi("switchProfile", { profile_id: entry.profileId })
end sub

sub showPinDialog()
    dialog = CreateObject("roSGNode", "PinDialog")
    dialog.title = "Enter PIN"
    dialog.buttons = ["OK", "Cancel"]
    dialog.observeField("buttonSelected", "onPinButton")
    m.pinDialog = dialog
    m.top.dialog = dialog
end sub

sub onPinButton()
    pin = m.pinDialog.pin
    index = m.pinDialog.buttonSelected
    m.pinDialog.close = true
    m.pinDialog = invalid
    if index = 0 and pin <> "" then runApi("switchProfile", { profile_id: m.pendingProfileId, pin: pin })
end sub

' True while the PIN dialog is the dialog on screen (it is also cleared when the person backs out of it).
function pinDialogOpen() as Boolean
    if m.pinDialog = invalid or m.top.dialog = invalid then return false
    return m.top.dialog.isSameNode(m.pinDialog)
end function

' ---- Leaving the app (spec tv-speed-and-remote-navigation D5): Back asks first, and only from Home -----------------------

sub showExitDialog()
    dialog = CreateObject("roSGNode", "Dialog")
    dialog.title = navExitTitle()
    dialog.message = [navExitMessage()]
    dialog.buttons = navExitButtons()
    dialog.observeField("buttonSelected", "onExitButton")
    m.exitDialog = dialog
    m.top.dialog = dialog
end sub

sub onExitButton()
    index = m.exitDialog.buttonSelected
    m.exitDialog.close = true
    m.exitDialog = invalid
    if index = 1 then m.top.exitRequested = true
end sub

function currentScreen() as String
    if m.serverGroup.visible then return "server"
    if m.pairingGroup.visible then return "pairing"
    if m.settingsGroup.visible then return "settings"
    if m.profileGroup.visible then return "profiles"
    if m.searchGroup.visible then return "search"
    if m.libraryGroup.visible then return "library"
    return ""
end function

' Back goes up one level. The only way out of the app is Back on Home (or the address screen), and it asks first.
sub goBack()
    context = {
        screen: currentScreen(),
        view: navViewKind(m.viewKey),
        inCollection: m.inCollection,
        inUniverse: m.inUniverse,
        fromUniverse: m.universePage <> invalid,
        searchResultsShown: m.viewKey = "search"
    }
    action = navBackAction(context)
    if action = "pairing-to-server"
        m.pairingTimer.control = "stop"
        m.deviceCode = invalid
        showServer()
    else if action = "show-library"
        m.profileGroup.visible = false
        m.settingsGroup.visible = false
        m.searchGroup.visible = false
        m.libraryGroup.visible = true
        if m.rows.content <> invalid then m.rows.setFocus(true) else m.top.findNode("homeButton").setFocus(true)
    else if action = "show-search"
        showSearch()
    else if action = "home"
        loadHome()
    else if action = "universe-series"
        showUniverseSeries(m.universePage)
    else
        showExitDialog()
    end if
end sub

sub showSearchResults(response as Object)
    page = { shelves: [] }
    for each section in response.sections
        shelf = { title: section.title, items: [] }
        for each result in section.results
            shelf.items.Push({
                id: result.id,
                assetId: invalid,
                mediaType: result.mediaType,
                title: result.title,
                description: result.description,
                artwork: { coverLargeUrl: result.artworkUrl },
                actions: []
            })
        end for
        page.shelves.Push(shelf)
    end for
    showLibrary(page, "search")
end sub

sub showDetails(detail as Object)
    m.top.findNode("detailTitle").text = detail.title
    m.top.findNode("detailText").text = detail.description
    m.lastTitle = detail.title
    if detail.primaryActions <> invalid
        for each action in detail.primaryActions
            if action.assetId <> invalid
                runApi("manifest", { assetId: action.assetId })
                return
            end if
        end for
    end if
end sub

sub playManifest(manifest as Object)
    path = invalid
    format = "mp4"
    if manifest.recommendedDelivery = "hls" and manifest.hlsStatus = "ready"
        path = manifest.hlsUrl
        format = "hls"
    else if manifest.recommendedDelivery = "direct-stream"
        path = manifest.directStreamUrl
    else if manifest.hlsStatus = "preparing"
        m.status.text = "Preparing adaptive playback…"
        m.retryAssetId = manifest.assetId
        m.pairingTimer.duration = 2
        m.pairingTimer.control = "start"
        return
    end if
    if path = invalid then m.status.text = "No compatible playback delivery is available.": return
    content = CreateObject("roSGNode", "ContentNode")
    content.url = absoluteMediaUrl(path)
    content.streamFormat = format
    content.HttpHeaders = { Authorization: "Bearer " + m.api.accessToken }
    m.video.content = content
    m.video.visible = true
    if manifest.resume <> invalid then m.video.seek = manifest.resume.positionSeconds
    m.activeAssetId = manifest.assetId
    ' What the Audio & subtitles panel needs to start this video again with a different subtitle file.
    m.contentUrl = content.url
    m.contentFormat = format
    m.activeSubtitleId = ""
    m.subtitleLanguage = invalid
    m.pendingSubtitleTrack = invalid
    ' A song gets the Lyrics panel on Options instead of the Audio & subtitles panel.
    m.activeIsMusic = faIsMusic(faStr(manifest.mediaType))
    m.lyricsPanel.visible = false
    m.lyricsParsed = invalid
    m.lyricsStatus = "loading"
    m.lyricsAvailable = false
    ' Video gets the player's own controls (spec native-apps WP6); music and audiobooks keep Roku's playback screen.
    meta = m.pendingMeta
    if meta = invalid then meta = emptyMeta()
    m.pendingMeta = invalid
    kind = plKindOf(faStr(manifest.mediaType), meta.showId, meta.subject)
    if plHasOverlay(kind)
        m.video.enableUI = false
        beginPlayer(manifest, kind, meta)
    else
        m.video.enableUI = true
        endPlayerUi()
        m.video.setFocus(true)
    end if
    m.video.control = "play"
    m.heartbeatTimer.control = "start"
end sub

sub onVideoState()
    if m.video.state = "playing" and m.pendingSubtitleTrack <> invalid
        ' The new subtitle file is attached; turn it on and clear the Updating state.
        m.video.subtitleTrack = m.pendingSubtitleTrack
        m.pendingSubtitleTrack = invalid
        m.status.text = ""
    end if
    if m.p <> invalid
        if m.video.state = "finished"
            ' The next episode starts (or the End card waits); otherwise the player closes as below.
            if playerFinished() then return
        else if m.video.state <> "error"
            playerState()
        end if
    end if
    if m.video.state = "finished" or m.video.state = "error"
        endPlayerUi()
        m.panel.visible = false
        m.lyricsPanel.visible = false
        m.findWindow.visible = false
        m.heartbeatTimer.control = "stop"
        m.video.visible = false
        m.libraryGroup.visible = true
        m.rows.setFocus(true)
    end if
end sub

sub sendHeartbeat()
    if m.activeAssetId = invalid then return
    runApi("heartbeat", {
        assetId: m.activeAssetId,
        isPlaying: m.video.state = "playing",
        positionSeconds: m.video.position,
        durationSeconds: m.video.duration
    })
end sub

sub onLaunchContent()
    if m.top.launchContentId <> "" and m.api.accessToken <> ""
        runApi("manifest", { assetId: m.top.launchContentId })
    end if
end sub

function absoluteMediaUrl(path as String) as String
    if Left(path, 7) = "http://" or Left(path, 8) = "https://" then return path
    if Left(path, 1) <> "/" then path = "/" + path
    return m.api.serverOrigin + path
end function

function detailEntityType(mediaType as Dynamic) as String
    if mediaType = invalid then return "work"
    value = LCase(mediaType)
    if Instr(1, value, "movie") > 0 then return "movie"
    if Instr(1, value, "episode") > 0 then return "tvEpisode"
    if Instr(1, value, "tv") > 0 then return "tvShow"
    if Instr(1, value, "audiobook") > 0 then return "audiobook"
    if Instr(1, value, "book") > 0 then return "book"
    if Instr(1, value, "comic") > 0 then return "comicIssue"
    if Instr(1, value, "music") > 0 then return "musicAlbum"
    return "work"
end function

' ---- Audio & subtitles panel and Find another (spec find-another-on-tv) ---------------------------------------------
' The panel opens from the remote's Options (*) key while a video plays. Its calls run in their own ApiTask each, so they
' never compete with the heartbeat for the shared task.

sub runSide(operation as String, payload as Object)
    m.sideCounter = m.sideCounter + 1
    id = "side" + m.sideCounter.ToStr()
    task = CreateObject("roSGNode", "ApiTask")
    task.id = id
    task.serverOrigin = m.api.serverOrigin
    task.accessToken = m.api.accessToken
    task.refreshToken = m.api.refreshToken
    task.observeField("result", "onSideResult")
    task.observeField("error", "onSideError")
    task.observeField("tokenUpdate", "onSideToken")
    ' Keeping the node here keeps the task alive until it answers.
    m.sideTasks[id] = { node: task, operation: operation }
    task.operation = operation
    task.payload = payload
    task.control = "RUN"
end sub

sub onSideToken(event as Object)
    tokens = event.getData()
    if tokens = invalid then return
    m.api.accessToken = tokens.accessToken
    m.api.refreshToken = tokens.refreshToken
    m.registry.Write("access_token", tokens.accessToken)
    m.registry.Write("refresh_token", tokens.refreshToken)
    m.registry.Flush()
end sub

sub openAudioSubtitles()
    if m.activeAssetId = invalid then return
    m.sidePosition = m.video.position
    m.video.control = "pause"
    m.sideMode = "open"
    runSide("textTracks", { assetId: m.activeAssetId })
end sub

sub onSideResult(event as Object)
    info = m.sideTasks[event.getNode()]
    if info = invalid then return
    m.sideTasks.Delete(event.getNode())
    result = event.getData()
    if result = invalid then return
    value = result.value
    ' The player's own calls (preferences, episodes, bookmarks, the next episode's manifest).
    if handlePlayerResult(info.operation, value, info.node.payload) then return
    if m.activeIsMusic
        onLyricsSideResult(info.operation, value)
        return
    end if
    if info.operation = "textTracks"
        m.subtitleTracks = faSubtitleTracks(value)
        if m.sideMode = "afterChoose"
            applyChosenTrack()
        else
            runSide("textTrackSources", { assetId: m.activeAssetId })
        end if
    else if info.operation = "textTrackSources"
        m.findAvailable = faSourcesReady(faStr(value.status))
        askPreferences()
    else if info.operation = "playbackPreferences"
        m.subtitleLanguage = faStr(value.subtitleLanguage)
        showPanel()
    else if info.operation = "alternativeChoose"
        if faStr(value.status) = "Updated"
            m.chosenTrackId = faStr(value.track_id)
            m.sideMode = "afterChoose"
            runSide("textTracks", { assetId: m.activeAssetId })
        else
            abandonApply(faStr(value.message))
        end if
    else if info.operation = "textTrackFile"
        attachSubtitleFile(value.path)
    end if
end sub

sub onSideError(event as Object)
    info = m.sideTasks[event.getNode()]
    if info = invalid then return
    m.sideTasks.Delete(event.getNode())
    if handlePlayerError(info.operation, event.getData()) then return
    if m.activeIsMusic
        onLyricsSideError(info.operation)
        return
    end if
    if info.operation = "textTracks" and m.sideMode <> "afterChoose"
        m.subtitleTracks = []
        runSide("textTrackSources", { assetId: m.activeAssetId })
    else if info.operation = "textTrackSources"
        ' Nothing known about sources means nothing to search: the footer row stays hidden.
        m.findAvailable = false
        askPreferences()
    else if info.operation = "playbackPreferences"
        m.subtitleLanguage = "English"
        showPanel()
    else
        abandonApply("")
    end if
end sub

' The profile's subtitle language is asked once per video.
sub askPreferences()
    if m.subtitleLanguage <> invalid
        showPanel()
    else
        runSide("playbackPreferences", {})
    end if
end sub

sub showPanel()
    audio = []
    active = -1
    tracks = m.video.availableAudioTracks
    if tracks <> invalid
        for i = 0 to tracks.Count() - 1
            track = tracks[i]
            name = faStr(track.Name)
            if faStr(track.Language) <> "" then name = faLanguageName(faStr(track.Language))
            audio.Push({ name: name, index: i })
            if faStr(track.Track) = faStr(m.video.audioTrack) then active = i
        end for
    end if
    m.audioTracks = tracks
    m.panel.openWith = { rows: faPanelRows(audio, active, m.subtitleTracks, m.activeSubtitleId, m.findAvailable) }
end sub

sub closePanel(resume as Boolean)
    m.panel.visible = false
    if resume then m.video.control = "resume"
    focusPlayer()
end sub

sub onPanelClose()
    closePanel(true)
end sub

sub onPanelSelection()
    selection = m.panel.selection
    if selection = invalid then return
    if selection.kind = "audio"
        index = selection.value.ToInt()
        if m.audioTracks <> invalid and index >= 0 and index < m.audioTracks.Count()
            m.video.audioTrack = m.audioTracks[index].Track
        end if
        closePanel(true)
    else if selection.kind = "off"
        m.video.globalCaptionMode = "Off"
        m.activeSubtitleId = ""
        closePanel(true)
    else if selection.kind = "subtitle"
        track = faTrackById(m.subtitleTracks, selection.value)
        if track = invalid then return
        m.panel.visible = false
        m.status.text = faTextUpdating()
        m.pendingTrack = track
        m.sideMode = "pick"
        downloadTrack(track.id)
    else if selection.kind = "find"
        m.panel.visible = false
        m.findWindow.serverOrigin = m.api.serverOrigin
        m.findWindow.accessToken = m.api.accessToken
        m.findWindow.refreshToken = m.api.refreshToken
        language = m.subtitleLanguage
        if language = invalid or language = "" then language = "English"
        m.findWindow.visible = true
        m.findWindow.openWith = { assetId: m.activeAssetId, title: m.lastTitle, language: language }
        m.findWindow.setFocus(true)
    end if
end sub

' Cancel or Back returns to the panel; Use this closes everything, asks the Engine to use the result and shows Updating.
sub onFindClosed()
    result = m.findWindow.closed
    if result = invalid then return
    m.findWindow.visible = false
    if m.activeIsMusic
        onLyricsFindClosed(result)
        return
    end if
    if faIsTrue(result.applied)
        m.status.text = faTextUpdating()
        m.sideMode = "choose"
        focusPlayer()
        runSide("alternativeChoose", { assetId: m.activeAssetId, provider: result.provider, sourceId: result.sourceId, language: result.language })
    else
        showPanel()
    end if
end sub

sub applyChosenTrack()
    trackId = faTrackToEnable(m.subtitleTracks, m.chosenTrackId)
    if trackId = "" then abandonApply(""): return
    m.pendingTrack = faTrackById(m.subtitleTracks, trackId)
    downloadTrack(trackId)
end sub

sub downloadTrack(trackId as String)
    m.subtitleFileCounter = (m.subtitleFileCounter + 1) mod 2
    runSide("textTrackFile", { assetId: m.activeAssetId, trackId: trackId, target: "tmp:/subtitles" + m.subtitleFileCounter.ToStr() + ".vtt" })
end sub

' The new WebVTT is on the device: start the same stream again at the same position with it attached and switched on.
sub attachSubtitleFile(path as String)
    track = m.pendingTrack
    if track = invalid then abandonApply(""): return
    content = CreateObject("roSGNode", "ContentNode")
    content.url = m.contentUrl
    content.streamFormat = m.contentFormat
    content.HttpHeaders = { Authorization: "Bearer " + m.api.accessToken }
    content.SubtitleTracks = [{ Language: track.language, TrackName: path, Description: faLanguageName(track.language) }]
    m.video.content = content
    m.video.seek = m.sidePosition
    m.video.globalCaptionMode = "On"
    m.pendingSubtitleTrack = path
    m.activeSubtitleId = track.id
    m.video.control = "play"
    focusPlayer()
end sub

' ---- Lyrics panel (music) and Find lyrics (spec find-another-on-tv D6, WP5) ----------------------------------------------
' Roku has no Now playing screen: a song plays in the same player, and Options opens the Lyrics panel over it. The song
' keeps playing under the panel; the highlighted line follows its position.

sub openLyricsPanel()
    if m.activeAssetId = invalid then return
    m.lyricsStatus = "loading"
    m.lyricsParsed = invalid
    m.lyricsUpdating = false
    m.lyricsAvailable = false
    drawLyrics()
    runSide("textTracks", { assetId: m.activeAssetId })
    ' The footer row Find lyrics… shows only when the Engine says a lyrics source is ready (and this profile may use it).
    runSide("textTrackSources", { assetId: m.activeAssetId, kind: "lyrics" })
end sub

sub drawLyrics()
    ' While the Find window is open it owns the screen and the focus.
    if m.findWindow.visible then return
    model = faLyricsPanelModel(m.lyricsParsed, m.lyricsStatus, m.lyricsUpdating)
    model.showFind = m.lyricsAvailable
    m.lyricsPanel.model = model
    updateLyricsActive()
end sub

sub updateLyricsActive()
    if m.lyricsStatus <> "ready" or m.lyricsParsed = invalid then return
    m.lyricsPanel.activeIndex = faActiveLyricIndex(m.lyricsParsed.lines, m.video.position)
end sub

sub onVideoPosition()
    if m.lyricsPanel.visible then updateLyricsActive()
    if m.p <> invalid then playerTick()
end sub

sub onLyricsClose()
    m.lyricsPanel.visible = false
    m.video.setFocus(true)
end sub

sub onLyricsSelection()
    if m.lyricsPanel.selection <> "find" then return
    m.lyricsResume = m.video.state = "playing"
    if m.lyricsResume then m.video.control = "pause"
    m.lyricsPanel.visible = false
    m.findWindow.serverOrigin = m.api.serverOrigin
    m.findWindow.accessToken = m.api.accessToken
    m.findWindow.refreshToken = m.api.refreshToken
    m.findWindow.visible = true
    m.findWindow.openWith = { assetId: m.activeAssetId, title: m.lastTitle, kind: "lyrics", language: "" }
    m.findWindow.setFocus(true)
end sub

sub onLyricsSideResult(operation as String, value as Object)
    if operation = "textTracks"
        trackId = faPickLyricsTrackId(value)
        if trackId = ""
            m.lyricsStatus = "none"
            m.lyricsParsed = invalid
            m.lyricsUpdating = false
            drawLyrics()
        else
            runSide("lyricsText", { assetId: m.activeAssetId, trackId: trackId })
        end if
    else if operation = "lyricsText"
        parsed = faParseLyrics(faStr(value.text))
        m.lyricsUpdating = false
        if parsed.lines.Count() > 0
            m.lyricsParsed = parsed
            m.lyricsStatus = "ready"
        else
            m.lyricsParsed = invalid
            m.lyricsStatus = "none"
        end if
        drawLyrics()
    else if operation = "textTrackSources"
        m.lyricsAvailable = faSourcesReady(faStr(value.status))
        drawLyrics()
    else if operation = "alternativeChoose"
        if faStr(value.status) = "Updated"
            ' Read the new lyrics; the panel says Updating until they arrive.
            runSide("textTracks", { assetId: m.activeAssetId })
        else
            lyricsChoiceFailed(faStr(value.message))
        end if
    end if
end sub

sub onLyricsSideError(operation as String)
    if operation = "textTracks" or operation = "lyricsText"
        m.lyricsStatus = "failed"
        m.lyricsParsed = invalid
        m.lyricsUpdating = false
        drawLyrics()
    else if operation = "textTrackSources"
        ' Nothing known about sources means nothing to search: the footer row stays hidden.
        m.lyricsAvailable = false
        drawLyrics()
    else if operation = "alternativeChoose"
        lyricsChoiceFailed("")
    end if
end sub

' Something went wrong after Use this: say so plainly and show the lyrics the song had before.
sub lyricsChoiceFailed(message as String)
    if message = "" then message = faTextApplyLyricsFailed()
    m.status.text = message
    m.lyricsUpdating = false
    m.lyricsStatus = "loading"
    drawLyrics()
    runSide("textTracks", { assetId: m.activeAssetId })
end sub

' Cancel or Back returns to the Lyrics panel; Use this returns to it too, saying Updating while the new lyrics are read.
sub onLyricsFindClosed(result as Object)
    if m.lyricsResume then m.video.control = "resume"
    m.lyricsResume = false
    if faIsTrue(result.applied)
        m.lyricsStatus = "loading"
        m.lyricsParsed = invalid
        m.lyricsUpdating = true
        drawLyrics()
        runSide("alternativeChoose", { assetId: m.activeAssetId, kind: "lyrics", provider: result.provider, sourceId: result.sourceId, language: "" })
    else
        drawLyrics()
    end if
end sub

' Something went wrong after Use this or a pick: say so plainly and let the video carry on as it was.
sub abandonApply(message as String)
    if message = "" then message = faTextApplyFailed()
    m.status.text = message
    m.pendingTrack = invalid
    m.pendingSubtitleTrack = invalid
    closePanel(true)
end sub

function onKeyEvent(key as String, press as Boolean) as Boolean
    if not press then return false
    ' PIN entry: number keys from a keyboard or the Roku mobile app fill the PIN dialog (the remote has none).
    if pinDialogOpen()
        entered = m.pinDialog.pin
        updated = navPinApply(entered, key, navPinLength())
        if updated <> entered
            m.pinDialog.pin = updated
            return true
        end if
        if navDigitFromKey(key) <> "" then return true
    end if
    ' While a video plays under the player's own controls, the remote belongs to them first (the contract's tv-keys table).
    if m.p <> invalid and m.video.visible and not m.findWindow.visible and not m.photoGroup.visible
        return playerKey(key)
    end if
    if m.photoGroup.visible
        if key = "left" and m.photoIndex > 0
            m.photoIndex = m.photoIndex - 1
            loadPhoto()
        else if key = "right" and m.photoIndex < m.photoIds.Count() - 1
            m.photoIndex = m.photoIndex + 1
            loadPhoto()
        else if key = "back"
            closePhoto()
        end if
        return true
    end if
    if key = "back" and not m.video.visible
        goBack()
        return true
    end if
    if m.libraryGroup.visible and not m.video.visible
        if m.rows.isInFocusChain() and m.rows.rowItemFocused <> invalid
            ' Play on a focused tile plays it; Rewind and Fast-forward jump along a long row.
            if key = "play"
                playFocusedTile()
                return true
            else if key = "rev" or key = "fwd"
                jumpAlongRow(key)
                return true
            end if
        end if
        ' Rows and the top navigation are separate focus owners: up from the first row reaches the buttons, down returns to the rows.
        if key = "up" and m.rows.isInFocusChain() and m.rows.rowItemFocused <> invalid and m.rows.rowItemFocused[0] = 0
            m.top.findNode("homeButton").setFocus(true)
            return true
        else if key = "down" and m.nav.isInFocusChain()
            m.rows.setFocus(true)
            return true
        end if
    end if
    if key = "options" and m.video.visible and not m.panel.visible and not m.lyricsPanel.visible and not m.findWindow.visible
        if m.activeIsMusic then openLyricsPanel() else openAudioSubtitles()
        return true
    end if
    if key = "back" and m.video.visible
        m.video.control = "stop"
        m.video.visible = false
        m.rows.setFocus(true)
        return true
    end if
    return false
end function
