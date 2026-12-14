package com.tuvima.library.tv

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed as gridItemsIndexed
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEvent
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.tuvima.library.core.ClientRoutes
import com.tuvima.library.core.CollectionEntry
import com.tuvima.library.core.CollectionItem
import com.tuvima.library.core.DisplayCard
import com.tuvima.library.core.DisplayPage
import com.tuvima.library.core.DisplayShelf
import com.tuvima.library.core.PHOTO_ACCESS_DENIED_MESSAGE
import com.tuvima.library.core.PairingPollResult
import com.tuvima.library.core.PairingSession
import com.tuvima.library.core.PhotoAccessDeniedException
import com.tuvima.library.core.PhotoScopes
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TvBackOutcome
import com.tuvima.library.core.TvBackRules
import com.tuvima.library.core.TvDisplaySettings
import com.tuvima.library.core.TvFocusKeys
import com.tuvima.library.core.TvRowDensity
import com.tuvima.library.core.TvRowPaging
import com.tuvima.library.core.TvRowWrap
import com.tuvima.library.core.TvScreenKind
import com.tuvima.library.core.UniverseDetail
import com.tuvima.library.core.ViewItem
import com.tuvima.library.core.adaptationLine
import com.tuvima.library.core.castCharactersLine
import com.tuvima.library.core.playableAssetId
import com.tuvima.library.core.universeShelfRows
import com.tuvima.library.core.universeTotalsLine
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONObject

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val application = application as TuvimaTvApplication
        setContent {
            MaterialTheme(colorScheme = darkColorScheme(primary = Color(0xFF9B7BFF))) {
                TuvimaTvRoot(
                    application,
                    exit = { finish() },
                    play = { assetId, title, entityType, entityId ->
                        startActivity(
                            Intent(this, PlaybackActivity::class.java)
                                .putExtra(PlaybackActivity.ASSET_ID, assetId)
                                .putExtra(PlaybackActivity.TITLE, title)
                                .putExtra(PlaybackActivity.ENTITY_TYPE, entityType)
                                .putExtra(PlaybackActivity.ENTITY_ID, entityId),
                        )
                    },
                    // Joining a Watch Together invitation (spec watch-together-v5 WP5): the player opens on the room's title and follows the room.
                    playTogether = { assetId, title, entityType, entityId, sessionId ->
                        startActivity(
                            Intent(this, PlaybackActivity::class.java)
                                .putExtra(PlaybackActivity.ASSET_ID, assetId)
                                .putExtra(PlaybackActivity.TITLE, title)
                                .putExtra(PlaybackActivity.ENTITY_TYPE, entityType)
                                .putExtra(PlaybackActivity.ENTITY_ID, entityId)
                                .putExtra(PlaybackActivity.TOGETHER_SESSION, sessionId),
                        )
                    },
                )
            }
        }
    }
}

/** The rows of the home page that come from calls other than /display/home. */
private data class TvExtras(
    val continueShelf: DisplayShelf? = null,
    val collections: List<CollectionEntry> = emptyList(),
    val photos: List<ViewItem> = emptyList(),
    val photoNote: String? = null,
    /** The key of the Home row whose next page could not be read (it is tried again while the end of the row is on screen). */
    val moreFailed: String? = null,
)

private sealed interface TvState {
    data object Server : TvState
    /** [shape] is the placeholder drawn while the page loads (spec section 4: the shape of the content, never a blank screen). */
    data class Loading(val message: String, val shape: TvSkeletonShape = TvSkeletonShape.Rows) : TvState
    data class Pairing(val session: PairingSession) : TvState
    data class Library(val page: DisplayPage, val extras: TvExtras = TvExtras()) : TvState
    data class Search(val query: String, val results: List<TvSearchResult>) : TvState
    data class Detail(val detail: TvDetail, val playableAssetId: String?, val entityType: String, val entityId: String) : TvState
    data class CollectionItems(
        val entry: CollectionEntry,
        val items: List<CollectionItem>,
        val nextCursor: String?,
        val playable: Map<String, String>,
        /** More tiles are being read; the page stays where it is (the grid is never rebuilt, so focus does not move). */
        val loadingMore: Boolean = false,
        /** The first tile added by the last "more" read: the screen makes sure it is on screen. */
        val focusIndex: Int? = null,
    ) : TvState
    data class Universe(val detail: UniverseDetail) : TvState
    data class Photo(val items: List<ViewItem>, val index: Int) : TvState
    data object Settings : TvState
    data class Error(val message: String) : TvState
}

private data class TvSearchResult(
    val id: String,
    val entityType: String,
    val title: String,
    val subtitle: String?,
)

private data class TvDetail(
    val title: String,
    val subtitle: String?,
    val description: String?,
    val facts: String,
    /** The Universe the title belongs to when the Engine says its page can open; null draws no Universe button. */
    val universeQid: String? = null,
)

private val FocusBorderColor = Color(0xFFFFFFFF)

/** How long a Home row waits before it asks again after a page that could not be read. */
private const val RETRY_MORE_MS = 5_000L

/** The page being read while a [TvState.Loading] page shows: Back stops the read and puts the page it started from back. */
private class TvLoadTracker {
    var job: Job? = null
    var returnTo: TvState? = null
}

private fun screenKind(state: TvState): TvScreenKind = when (state) {
    TvState.Server -> TvScreenKind.Server
    is TvState.Loading -> TvScreenKind.Loading
    is TvState.Pairing -> TvScreenKind.Pairing
    is TvState.Library -> TvScreenKind.Home
    is TvState.Error -> TvScreenKind.Error
    else -> TvScreenKind.Browse
}

/** One id per screen, so focus and scroll are remembered per screen (and a title page per title). */
private fun screenId(state: TvState): String = when (state) {
    is TvState.Library -> "home"
    is TvState.Search -> "search"
    is TvState.Detail -> "detail:${state.entityType}:${state.entityId}"
    is TvState.CollectionItems -> "collection:${state.entry.id}"
    is TvState.Universe -> "universe:${state.detail.name}"
    is TvState.Photo -> "photo"
    TvState.Settings -> "settings"
    else -> "other"
}

@Composable
private fun TuvimaTvRoot(
    application: TuvimaTvApplication,
    exit: () -> Unit,
    play: (String, String?, String, String) -> Unit,
    playTogether: (String, String?, String, String, String) -> Unit,
) {
    val scope = rememberCoroutineScope()
    var state: TvState by remember { mutableStateOf(TvState.Server) }
    val history = remember { mutableListOf<TvState>() }
    val load = remember { TvLoadTracker() }
    val focusMemory = remember { TvFocusMemory() }
    var activeClient: TuvimaClient? by remember { mutableStateOf(null) }
    // Set (from the client's background thread) when the Engine revokes this device's sign-in.
    var sessionLost by remember { mutableStateOf(false) }
    // Row density and Reduce animation, kept on this television; Reduce animation follows the device's speed until one is chosen.
    var displaySettings by remember { mutableStateOf(application.displayStore.load()) }
    val deviceIsSlow = application.displayStore.deviceIsSlow
    val tvDisplay = TvDisplay(displaySettings.density, displaySettings.effectiveReduceAnimation(deviceIsSlow))
    var confirmExit by remember { mutableStateOf(false) }

    // Shows a loading page, then the result; the page the person came from is kept so Back returns to it.
    fun navigate(
        message: String,
        replaceCurrent: Boolean = false,
        shape: TvSkeletonShape = TvSkeletonShape.Rows,
        block: suspend () -> TvState,
    ) {
        val previous = state
        state = TvState.Loading(message, shape)
        load.returnTo = previous
        load.job = scope.launch {
            val next = try {
                block()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                TvState.Error(userMessage(error))
            }
            if (!replaceCurrent) history.add(previous)
            load.returnTo = null
            load.job = null
            state = next
        }
    }

    fun back() {
        if (history.isNotEmpty()) state = history.removeAt(history.lastIndex)
    }

    // Back during a load: stop reading and show the page the person was on.
    fun cancelLoad() {
        load.job?.cancel()
        load.job = null
        load.returnTo?.let { state = it }
        load.returnTo = null
    }

    fun openDetail(entityType: String, entityId: String, playableAssetId: String?) {
        navigate("Loading details…", shape = TvSkeletonShape.Detail) {
            TvState.Detail(parseDetail(activeClient!!.details(entityType, entityId)), playableAssetId, entityType, entityId)
        }
    }

    fun search(query: String) {
        if (query.isBlank()) return
        navigate("Searching…", replaceCurrent = state is TvState.Search, shape = TvSkeletonShape.List) {
            TvState.Search(query, parseSearch(activeClient!!.search(query)))
        }
    }

    fun openCollection(entry: CollectionEntry) {
        // A Universe entry carries a Wikidata QID and opens the Universe screen; everything else opens its items.
        entry.universeQid()?.let { qid ->
            navigate("Loading ${entry.name}…") { TvState.Universe(activeClient!!.universe(qid)) }
            return
        }
        navigate("Loading ${entry.name}…", shape = TvSkeletonShape.Grid) {
            val api = activeClient!!
            val page = api.collectionItems(entry.id, null, 48)
            TvState.CollectionItems(
                entry,
                page.items,
                if (page.hasMore) page.nextCursor else null,
                api.playableAssetsByWork(entry.id),
            )
        }
    }

    // More tiles are added to the page where it stands: the grid is not replaced by a loading page, so the focused tile keeps
    // focus, and focus moves to the first new tile when they arrive.
    fun moreCollectionItems(current: TvState.CollectionItems) {
        val cursor = current.nextCursor ?: return
        if (current.loadingMore) return
        state = current.copy(loadingMore = true, focusIndex = null)
        scope.launch {
            val next = try {
                val page = activeClient!!.collectionItems(current.entry.id, cursor, 48)
                current.copy(
                    items = current.items + page.items,
                    nextCursor = if (page.hasMore) page.nextCursor else null,
                    loadingMore = false,
                    focusIndex = if (page.items.isEmpty()) null else current.items.size,
                )
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                // The page that was showing stays one Back away from the problem message.
                history.add(current.copy(loadingMore = false))
                state = TvState.Error(userMessage(error))
                return@launch
            }
            val showing = state
            // The person may have gone Back while the tiles were being read; then there is nothing to update.
            if (showing is TvState.CollectionItems && showing.entry.id == current.entry.id) {
                next.focusIndex?.let { index ->
                    focusMemory.focusNext("collection:${current.entry.id}", TvFocusKeys.unique(next.items.map { it.id })[index])
                }
                state = next
            }
        }
    }

    // A Home row the Engine cut short reads its next page where the page stands (spec tv-speed-and-remote-navigation D7): nothing is
    // replaced by a loading page, so the focused tile keeps focus. A page that fails says so on the row and is tried again.
    val loadingShelves = remember { mutableSetOf<String>() }
    fun moreHomeItems(shelfIndex: Int) {
        val client = activeClient ?: return
        val shelf = (state as? TvState.Library)?.page?.shelves?.getOrNull(shelfIndex) ?: return
        if (!shelf.hasMore || !loadingShelves.add(shelf.key)) return
        scope.launch {
            try {
                val page = client.homeShelfPage(shelf.key, shelf.items.size, TvRowPaging.PAGE_SIZE)
                val showing = state
                // The person may have gone elsewhere while the cards were being read; then there is nothing to update.
                if (showing is TvState.Library) {
                    val at = showing.page.shelves.indexOfFirst { it.key == shelf.key }
                    if (at >= 0 && showing.page.shelves[at].items.size == shelf.items.size) {
                        val shelves = showing.page.shelves.toMutableList()
                        shelves[at] = TvRowPaging.merge(shelves[at], page)
                        state = showing.copy(page = showing.page.copy(shelves = shelves), extras = showing.extras.copy(moreFailed = null))
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                (state as? TvState.Library)?.let { showing -> state = showing.copy(extras = showing.extras.copy(moreFailed = shelf.key)) }
            } finally {
                loadingShelves.remove(shelf.key)
            }
        }
    }

    fun showHome(client: TuvimaClient) {
        load.job?.cancel(); load.returnTo = null
        history.clear()
        focusMemory.clear()
        state = TvState.Loading("Loading your library…")
        scope.launch {
            state = try {
                loadHome(client)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                TvState.Error(userMessage(error))
            }
        }
    }

    fun connect(address: String) {
        load.job?.cancel(); load.returnTo = null
        history.clear()
        focusMemory.clear()
        state = TvState.Loading("Connecting to Library…", TvSkeletonShape.None)
        scope.launch {
            runCatching {
                application.connect(address).also { client ->
                    activeClient = client
                    client.onSessionRevoked = { sessionLost = true }
                    client.discover()
                    if (client.isPaired()) {
                        state = loadHome(client)
                    } else {
                        state = TvState.Pairing(
                            client.beginPairing(PhotoScopes.requested(DEFAULT_SCOPES, application.photosOptIn())),
                        )
                    }
                }
            }.onFailure { state = TvState.Error(it.message ?: "The server could not be reached.") }
        }
    }

    LaunchedEffect(Unit) { application.savedServer()?.let(::connect) }
    // The Engine revoked this device: its tokens are already cleared, so connect again, which lands on the pairing screen.
    LaunchedEffect(sessionLost) {
        if (sessionLost) {
            sessionLost = false
            val address = application.savedServer()
            if (address != null) connect(address) else state = TvState.Server
        }
    }
    // Back goes up exactly one level on every screen and leaves the app only from Home, after a question (spec D5).
    BackHandler(enabled = true) {
        when (TvBackRules.outcome(screenKind(state), history.isNotEmpty(), load.returnTo != null, confirmExit)) {
            TvBackOutcome.GoUp -> back()
            TvBackOutcome.CancelLoad -> cancelLoad()
            TvBackOutcome.ToServer -> state = TvState.Server
            TvBackOutcome.ConfirmExit -> confirmExit = true
            TvBackOutcome.DismissConfirm -> confirmExit = false
        }
    }

    val playCard: (DisplayCard) -> Unit = { card ->
        card.playableAssetId()?.let { asset ->
            val target = cardDetailTarget(card)
            play(asset, card.title, target.first, target.second)
        }
    }

    CompositionLocalProvider(LocalTvDisplay provides tvDisplay) {
        Box(Modifier.fillMaxSize().background(Color(0xFF09080D))) {
            val current = state
            ProvideTvFocus(screenId(current), focusMemory) {
                when (current) {
                    TvState.Server -> ServerScreen(application.photosOptIn()) { address, photos ->
                        application.setPhotosOptIn(photos)
                        connect(address)
                    }
                    is TvState.Loading -> LoadingScreen(current.message, current.shape)
                    is TvState.Pairing -> PairingScreen(activeClient, current.session) { result ->
                        when (result) {
                            is PairingPollResult.Authorized -> showHome(activeClient!!)
                            is PairingPollResult.Failed -> state = TvState.Error(result.description ?: result.code)
                            is PairingPollResult.Pending -> Unit
                        }
                    }
                    is TvState.Library -> LibraryScreen(
                        current.page,
                        current.extras,
                        activeClient!!,
                        openLane = { lane ->
                            navigate("Loading $lane…") { TvState.Library(activeClient!!.browse(lane)) }
                        },
                        onSearch = ::search,
                        openDetail = ::openDetail,
                        openCollection = ::openCollection,
                        openPhoto = { items, index -> history.add(current); state = TvState.Photo(items, index) },
                        openSettings = { history.add(current); state = TvState.Settings },
                        playCard = playCard,
                        moreShelf = ::moreHomeItems,
                    )
                    is TvState.Search -> SearchScreen(current, ::search) { result ->
                        openDetail(result.entityType, result.id, null)
                    }
                    is TvState.Detail -> DetailScreen(
                        current,
                        play,
                        openUniverse = { qid -> navigate("Loading Universe…") { TvState.Universe(activeClient!!.universe(qid)) } },
                        back = { back() },
                    )
                    is TvState.CollectionItems -> CollectionItemsScreen(
                        activeClient!!,
                        current,
                        onBack = { back() },
                        onOpen = { item ->
                            val target = item.detailTarget()
                            openDetail(target.first, target.second, item.workId?.let { current.playable[it] })
                        },
                        onPlay = { item ->
                            item.workId?.let { current.playable[it] }?.let { asset ->
                                val target = item.detailTarget()
                                play(asset, item.title, target.first, target.second)
                            }
                        },
                        onMore = { moreCollectionItems(current) },
                    )
                    is TvState.Universe -> UniverseScreen(
                        activeClient!!,
                        current.detail,
                        onBack = { back() },
                        openCard = { card ->
                            val target = cardDetailTarget(card)
                            openDetail(target.first, target.second, card.playableAssetId())
                        },
                        playCard = playCard,
                    )
                    is TvState.Photo -> PhotoScreen(activeClient!!, current.items, current.index) { back() }
                    TvState.Settings -> SettingsScreen(
                        displaySettings,
                        deviceIsSlow,
                        onChange = { changed ->
                            displaySettings = changed
                            application.displayStore.save(changed)
                        },
                        back = { back() },
                    )
                    is TvState.Error -> ErrorScreen(
                        current.message,
                        onBack = if (history.isNotEmpty()) ({ back() }) else null,
                    ) {
                        activeClient?.signOut()
                        history.clear()
                        focusMemory.clear()
                        state = TvState.Server
                    }
                }
            }
            if (confirmExit) LeaveConfirmation(stay = { confirmExit = false }, leave = exit)
            // An invitation to watch together: over everything the person is browsing, so it is never missed.
            activeClient?.let { client ->
                TvTogetherInviteHost(application, client, screenKind(current), playTogether)
            }
        }
    }
}

/** The question Back asks on Home: Stay has focus, so a second Back (which dismisses the question) never leaves by accident. */
@Composable
private fun LeaveConfirmation(stay: () -> Unit, leave: () -> Unit) {
    val stayFocus = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        withFrameNanos { }
        stayFocus.requestFocus()
    }
    AlertDialog(
        onDismissRequest = stay,
        title = { Text("Leave Library?") },
        text = { Text("Choose Leave to close the app, or Stay to keep browsing.") },
        dismissButton = { Button(onClick = stay, modifier = Modifier.focusRequester(stayFocus)) { Text("STAY") } },
        confirmButton = { Button(onClick = leave) { Text("LEAVE") } },
    )
}

/** Home: Continue first (from /display/continue), the Home shelves, then Collections and the photo timeline. */
private suspend fun loadHome(client: TuvimaClient): TvState.Library {
    val home = client.homeShelves(TvRowPaging.PAGE_SIZE)
    val continueShelf = runCatching { client.continueAll() }.getOrNull()
        ?.shelves?.firstOrNull { it.items.isNotEmpty() }
        ?.copy(key = "continue", title = "Continue")
    val collections = runCatching { client.collectionsPage(null, 20).items }.getOrDefault(emptyList())
    var photoNote: String? = null
    val photos: List<ViewItem> = if (!client.hasPhotoAccess()) {
        photoNote = PHOTO_ACCESS_DENIED_MESSAGE
        emptyList()
    } else {
        try {
            client.viewTimeline(null, 30).months.flatMap { it.items }.take(30)
        } catch (denied: PhotoAccessDeniedException) {
            photoNote = PHOTO_ACCESS_DENIED_MESSAGE
            emptyList()
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            emptyList()
        }
    }
    val page = home.copy(shelves = home.shelves.filter { it.key != "continue" && it.items.isNotEmpty() })
    return TvState.Library(page, TvExtras(continueShelf, collections, photos, photoNote))
}

private fun userMessage(error: Throwable): String =
    if (error is PhotoAccessDeniedException) PHOTO_ACCESS_DENIED_MESSAGE else error.message ?: "Something went wrong."

@Composable
private fun ServerScreen(savedPhotos: Boolean, onConnect: (String, Boolean) -> Unit) {
    var address by remember { mutableStateOf("") }
    var photos by remember { mutableStateOf(savedPhotos) }
    Column(
        Modifier.fillMaxSize().padding(horizontal = 96.dp, vertical = 72.dp),
        verticalArrangement = Arrangement.Center,
    ) {
        Text("TUVIMA LIBRARY", style = MaterialTheme.typography.displayMedium)
        Spacer(Modifier.height(16.dp))
        Text("Enter the HTTPS address shown in Settings → Network & Remote Access.")
        Spacer(Modifier.height(28.dp))
        OutlinedTextField(
            value = address,
            onValueChange = { address = it },
            label = { Text("Dashboard address") },
            placeholder = { Text("https://library.example") },
            singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Done),
            keyboardActions = KeyboardActions(onDone = { if (address.isNotBlank()) onConnect(address, photos) }),
            modifier = Modifier.fillMaxWidth(0.65f),
        )
        Spacer(Modifier.height(16.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            Checkbox(checked = photos, onCheckedChange = { photos = it })
            Text("Allow access to my photos and videos (optional)")
        }
        Spacer(Modifier.height(20.dp))
        Button(onClick = { if (address.isNotBlank()) onConnect(address, photos) }) { Text("Connect") }
    }
}

@Composable
private fun PairingScreen(
    client: TuvimaClient?,
    session: PairingSession,
    onResult: (PairingPollResult) -> Unit,
) {
    LaunchedEffect(client, session.deviceCode) {
        if (client == null) return@LaunchedEffect
        var waitSeconds = session.pollingIntervalSeconds
        val deadline = System.currentTimeMillis() + session.expiresInSeconds * 1000L
        while (System.currentTimeMillis() < deadline) {
            delay(waitSeconds * 1000L)
            when (val result = client.pollPairing(session)) {
                is PairingPollResult.Pending -> waitSeconds = result.retryAfterSeconds
                else -> { onResult(result); return@LaunchedEffect }
            }
        }
        onResult(PairingPollResult.Failed("expired_token", "The pairing code expired."))
    }
    Column(Modifier.fillMaxSize().padding(96.dp), verticalArrangement = Arrangement.Center) {
        Text("PAIR THIS TELEVISION", style = MaterialTheme.typography.displaySmall)
        Spacer(Modifier.height(20.dp))
        Text("On a signed-in browser, open:")
        Text(session.verificationUri, style = MaterialTheme.typography.headlineSmall, color = MaterialTheme.colorScheme.primary)
        Spacer(Modifier.height(28.dp))
        Text(session.userCode, style = MaterialTheme.typography.displayLarge)
        Spacer(Modifier.height(20.dp))
        Text("Waiting for approval…")
    }
}

/** Where a tile sits in its row, so a long row can wrap and a wrapped-to tile can take focus. A row with more to read does not wrap ([wraps]): its far end is not loaded yet. */
private class TvRowSlot(val index: Int, val count: Int, val focusKey: String, val wrap: TvRowWrapState, val wraps: Boolean = true)

/** Wrapping a long row: scroll the row to the far end, then the tile there takes focus. */
private class TvRowWrapState(private val list: LazyListState, private val scope: CoroutineScope) {
    var target by mutableStateOf<Int?>(null)

    fun jump(to: Int) {
        scope.launch {
            list.scrollToItem(to)
            target = to
        }
    }
}

/**
 * A tile the remote can land on: it takes focus, shows a white border while focused, and opens on select. With a [focusKey] it
 * remembers that it had focus and takes it back when the screen is shown again; in a long row ([slot]) Left on the first and Right
 * on the last tile wrap round; [onPlay] is what the Play key does while the tile is focused (null when the tile cannot play).
 */
@Composable
private fun FocusCard(
    modifier: Modifier,
    onClick: () -> Unit,
    focusKey: String? = null,
    slot: TvRowSlot? = null,
    onPlay: (() -> Unit)? = null,
    content: @Composable () -> Unit,
) {
    var focused by remember { mutableStateOf(false) }
    val focus = LocalTvFocus.current
    val requester = remember { FocusRequester() }
    if (focusKey != null) {
        // The tile that had focus when the screen was last left takes it back, once, as the screen comes up.
        LaunchedEffect(focusKey) {
            if (focus.memory.claim(focus.screen, focusKey)) {
                withFrameNanos { }
                requester.requestFocus()
            }
        }
    }
    if (slot != null) {
        val wrapTarget = slot.wrap.target
        LaunchedEffect(wrapTarget) {
            if (wrapTarget == slot.index) {
                withFrameNanos { }
                requester.requestFocus()
                slot.wrap.target = null
            }
        }
    }
    val shape = RoundedCornerShape(12.dp)
    Card(
        modifier = modifier
            .onFocusChanged {
                focused = it.isFocused
                if (it.isFocused && focusKey != null) focus.memory.remember(focus.screen, focusKey)
            }
            .focusRequester(requester)
            .onPreviewKeyEvent { event -> onRemoteKey(event, slot, onPlay) }
            .border(
                width = if (focused) 4.dp else 0.dp,
                color = if (focused) FocusBorderColor else Color.Transparent,
                shape = shape,
            )
            .clickable(onClick = onClick),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF241D32)),
        shape = shape,
    ) {
        content()
    }
}

/** The keys a tile handles itself: the Play key plays it, and Left or Right at the end of a long row wraps round. */
private fun onRemoteKey(event: KeyEvent, slot: TvRowSlot?, onPlay: (() -> Unit)?): Boolean {
    if (event.type != KeyEventType.KeyDown) return false
    val key = event.key
    if (key == Key.MediaPlayPause || key == Key.MediaPlay) {
        val play = onPlay ?: return false
        play()
        return true
    }
    if (slot != null && slot.wraps && (key == Key.DirectionRight || key == Key.DirectionLeft)) {
        val target = TvRowWrap.target(slot.count, slot.index, right = key == Key.DirectionRight) ?: return false
        slot.wrap.jump(target)
        return true
    }
    return false
}

/** A titled row of focusable tiles. Its scroll position is kept per screen and each tile has a stable key (spec D5). */
@Composable
private fun <T> TvRow(
    rowId: String,
    title: String,
    subtitle: String? = null,
    items: List<T>,
    idOf: (T) -> String,
    hasMore: Boolean = false,
    retryKey: String? = null,
    onNearEnd: (() -> Unit)? = null,
    tile: @Composable (T, TvRowSlot) -> Unit,
) {
    val focus = LocalTvFocus.current
    val rowState = focus.memory.list("${focus.screen}/$rowId")
    val scope = rememberCoroutineScope()
    val wrap = remember(rowState) { TvRowWrapState(rowState, scope) }
    val keys = remember(items) { TvFocusKeys.unique(items.map(idOf)) }
    Column(Modifier.padding(bottom = 28.dp)) {
        Text(title, style = MaterialTheme.typography.headlineMedium, modifier = Modifier.padding(horizontal = 64.dp))
        subtitle?.let { Text(it, modifier = Modifier.padding(horizontal = 64.dp)) }
        Spacer(Modifier.height(12.dp))
        LazyRow(
            state = rowState,
            contentPadding = PaddingValues(horizontal = 64.dp),
            horizontalArrangement = Arrangement.spacedBy(18.dp),
        ) {
            itemsIndexed(items, key = { index, _ -> keys[index] }) { index, item ->
                if (onNearEnd != null && TvRowPaging.shouldLoadMore(index, items.size, hasMore, loading = false)) {
                    // Drawing a tile near the end of a row that has more reads its next page; it runs again for the new count. After a
                    // failed page ([retryKey] set) it waits a few seconds, so an Engine that is down is not asked in a tight loop.
                    LaunchedEffect(items.size, retryKey) {
                        if (retryKey != null) delay(RETRY_MORE_MS)
                        onNearEnd()
                    }
                }
                tile(item, TvRowSlot(index, items.size, "$rowId/${keys[index]}", wrap, wraps = !hasMore))
            }
        }
    }
}

@Composable
private fun LibraryScreen(
    page: DisplayPage,
    extras: TvExtras,
    client: TuvimaClient,
    openLane: (String) -> Unit,
    onSearch: (String) -> Unit,
    openDetail: (String, String, String?) -> Unit,
    openCollection: (CollectionEntry) -> Unit,
    openPhoto: (List<ViewItem>, Int) -> Unit,
    openSettings: () -> Unit,
    playCard: (DisplayCard) -> Unit,
    moreShelf: (Int) -> Unit,
) {
    val focus = LocalTvFocus.current
    var query by remember { mutableStateOf("") }
    val openCard: (DisplayCard) -> Unit = { card ->
        val target = cardDetailTarget(card)
        openDetail(target.first, target.second, card.playableAssetId())
    }
    LazyColumn(state = focus.memory.list("${focus.screen}/page"), contentPadding = PaddingValues(bottom = 64.dp)) {
        item(key = "header") {
            Column(Modifier.padding(horizontal = 64.dp, vertical = 32.dp)) {
                Text(page.title.uppercase(), style = MaterialTheme.typography.displaySmall)
                page.subtitle?.let { Text(it) }
                Spacer(Modifier.height(20.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    listOf("watch", "read", "listen").forEach { lane ->
                        Button(onClick = { openLane(lane) }) { Text(lane.uppercase()) }
                    }
                    Button(onClick = openSettings) { Text("SETTINGS") }
                }
                Spacer(Modifier.height(16.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = query,
                        onValueChange = { query = it },
                        label = { Text("Search") },
                        singleLine = true,
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                        keyboardActions = KeyboardActions(onSearch = { onSearch(query) }),
                        modifier = Modifier.fillMaxWidth(0.55f),
                    )
                    Button(onClick = { onSearch(query) }) { Text("SEARCH") }
                }
            }
        }
        extras.continueShelf?.let { shelf ->
            item(key = "shelf:continue") {
                TvRow("continue", shelf.title, shelf.subtitle, shelf.items, { it.id }) { card, slot ->
                    MediaCard(card, client, slot, playCard) { openCard(card) }
                }
            }
        }
        itemsIndexed(page.shelves, key = { index, shelf -> "shelf:$index:${shelf.key}" }) { index, shelf ->
            val failed = extras.moreFailed == shelf.key
            TvRow(
                "shelf$index:${shelf.key}",
                shelf.title,
                if (failed) "Could not load more. Trying again…" else shelf.subtitle,
                shelf.items,
                { it.id },
                hasMore = shelf.hasMore,
                retryKey = if (failed) shelf.key else null,
                onNearEnd = { moreShelf(index) },
            ) { card, slot ->
                MediaCard(card, client, slot, playCard) { openCard(card) }
            }
        }
        if (extras.collections.isNotEmpty()) {
            item(key = "collections") {
                TvRow("collections", "Collections", "Shows, series, collections and lists from your library", extras.collections, { it.id }) { entry, slot ->
                    CollectionCard(entry, client, slot) { openCollection(entry) }
                }
            }
        }
        if (extras.photos.isNotEmpty()) {
            item(key = "photos") {
                TvRow("photos", "View", "Your photos and videos, newest first", extras.photos, { it.id }) { photo, slot ->
                    PhotoCard(photo, client, slot) { openPhoto(extras.photos, slot.index) }
                }
            }
        } else {
            extras.photoNote?.let { note ->
                item(key = "photo-note") {
                    Column(Modifier.padding(horizontal = 64.dp, vertical = 8.dp)) {
                        Text("View", style = MaterialTheme.typography.headlineMedium)
                        Text(note, style = MaterialTheme.typography.bodyMedium)
                    }
                }
            }
        }
    }
}

@Composable
private fun MediaCard(card: DisplayCard, client: TuvimaClient, slot: TvRowSlot, playCard: (DisplayCard) -> Unit, open: () -> Unit) {
    val density = LocalTvDisplay.current.density
    // The Play key plays a tile that has something to play; a tile that has not ignores it.
    val onPlay: (() -> Unit)? = if (card.playableAssetId() != null) ({ playCard(card) }) else null
    FocusCard(
        Modifier.size(width = density.scaled(260).dp, height = density.scaled(178).dp),
        open,
        focusKey = slot.focusKey,
        slot = slot,
        onPlay = onPlay,
    ) {
        Box(Modifier.fillMaxSize()) {
            card.artworkUrl?.let { AuthenticatedArtwork(client, it) }
            Column(
                Modifier.fillMaxWidth().align(Alignment.BottomStart)
                    .background(Color(0xCC09080D)).padding(12.dp),
            ) {
                Text(card.title, maxLines = 1)
                card.facts.take(2).joinToString(" · ").takeIf(String::isNotBlank)?.let {
                    Text(it, style = MaterialTheme.typography.bodySmall)
                }
            }
        }
    }
}

@Composable
private fun CollectionCard(entry: CollectionEntry, client: TuvimaClient, slot: TvRowSlot, open: () -> Unit) {
    val density = LocalTvDisplay.current.density
    FocusCard(
        Modifier.size(width = density.scaled(260).dp, height = density.scaled(178).dp),
        open,
        focusKey = slot.focusKey,
        slot = slot,
    ) {
        Box(Modifier.fillMaxSize()) {
            entry.coverUrls.firstOrNull()?.let { AuthenticatedArtwork(client, it) }
            Column(
                Modifier.fillMaxWidth().align(Alignment.BottomStart)
                    .background(Color(0xCC09080D)).padding(12.dp),
            ) {
                Text(entry.name, maxLines = 1)
                Text(
                    "${entry.kindLabel()} · ${entry.itemCount} items",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }
    }
}

@Composable
private fun PhotoCard(photo: ViewItem, client: TuvimaClient, slot: TvRowSlot, open: () -> Unit) {
    val density = LocalTvDisplay.current.density
    FocusCard(Modifier.size(density.scaled(178).dp), open, focusKey = slot.focusKey, slot = slot) {
        Box(Modifier.fillMaxSize()) {
            AuthenticatedArtwork(client, ClientRoutes.viewThumbnail(photo.id, 320))
            if (photo.isVideo) {
                Text(
                    "VIDEO",
                    style = MaterialTheme.typography.labelSmall,
                    modifier = Modifier.align(Alignment.BottomStart).background(Color(0xCC09080D)).padding(6.dp),
                )
            }
        }
    }
}

@Composable
private fun CollectionItemsScreen(
    client: TuvimaClient,
    state: TvState.CollectionItems,
    onBack: () -> Unit,
    onOpen: (CollectionItem) -> Unit,
    onPlay: (CollectionItem) -> Unit,
    onMore: () -> Unit,
) {
    val focus = LocalTvFocus.current
    val density = LocalTvDisplay.current.density
    val gridState = focus.memory.grid("${focus.screen}/grid")
    val keys = remember(state.items) { TvFocusKeys.unique(state.items.map { it.id }) }
    // Tiles just added by "more" must be on screen for the first of them to take focus.
    LaunchedEffect(state.focusIndex) {
        val index = state.focusIndex ?: return@LaunchedEffect
        if (gridState.layoutInfo.visibleItemsInfo.none { it.index == index }) gridState.scrollToItem(index)
    }
    Column(Modifier.fillMaxSize().padding(horizontal = 64.dp, vertical = 32.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(24.dp), verticalAlignment = Alignment.CenterVertically) {
            Button(onClick = onBack) { Text("BACK") }
            Column {
                Text(state.entry.name.uppercase(), style = MaterialTheme.typography.displaySmall)
                Text(state.entry.kindLabel())
            }
        }
        Spacer(Modifier.height(20.dp))
        LazyVerticalGrid(
            state = gridState,
            columns = GridCells.Adaptive(minSize = density.scaled(200).dp),
            horizontalArrangement = Arrangement.spacedBy(18.dp),
            verticalArrangement = Arrangement.spacedBy(18.dp),
            modifier = Modifier.fillMaxSize(),
        ) {
            gridItemsIndexed(state.items, key = { index, _ -> keys[index] }) { index, item ->
                val asset = item.workId?.let { state.playable[it] }
                FocusCard(
                    Modifier.size(width = density.scaled(200).dp, height = density.scaled(300).dp),
                    { onOpen(item) },
                    focusKey = keys[index],
                    onPlay = if (asset != null) ({ onPlay(item) }) else null,
                ) {
                    Box(Modifier.fillMaxSize()) {
                        item.coverUrl?.let { AuthenticatedArtwork(client, it) }
                        Column(
                            Modifier.fillMaxWidth().align(Alignment.BottomStart)
                                .background(Color(0xCC09080D)).padding(10.dp),
                        ) {
                            Text(item.title, maxLines = 1)
                            item.creator?.let { Text(it, maxLines = 1, style = MaterialTheme.typography.bodySmall) }
                        }
                    }
                }
            }
            if (state.nextCursor != null) {
                item(key = "more-button") {
                    Button(onClick = onMore) { Text(if (state.loadingMore) "LOADING…" else "MORE") }
                }
            }
        }
    }
}

/** A Universe: hero, each Series as a row of cards (with its "Also in this world" row), then read-only Cast and Adaptations. */
@Composable
private fun UniverseScreen(
    client: TuvimaClient,
    universe: UniverseDetail,
    onBack: () -> Unit,
    openCard: (DisplayCard) -> Unit,
    playCard: (DisplayCard) -> Unit,
) {
    val focus = LocalTvFocus.current
    LazyColumn(state = focus.memory.list("${focus.screen}/page"), contentPadding = PaddingValues(bottom = 64.dp)) {
        item(key = "header") {
            Column(Modifier.padding(horizontal = 64.dp, vertical = 32.dp)) {
                Row(horizontalArrangement = Arrangement.spacedBy(24.dp), verticalAlignment = Alignment.CenterVertically) {
                    Button(onClick = onBack) { Text("BACK") }
                    Column {
                        Text(universe.name.uppercase(), style = MaterialTheme.typography.displaySmall)
                        universeTotalsLine(universe).takeIf(String::isNotEmpty)?.let { Text(it) }
                    }
                }
                universe.description?.let {
                    Spacer(Modifier.height(12.dp))
                    Text(it, style = MaterialTheme.typography.bodyMedium)
                }
            }
        }
        universe.shelves.mapNotNull(::universeShelfRows).forEachIndexed { shelfIndex, rows ->
            val run = rows.run
            val also = rows.also
            if (run != null) {
                item(key = "run:$shelfIndex") {
                    TvRow("run$shelfIndex", rows.title, rows.kindLine, run.items, { it.id }) { card, slot ->
                        MediaCard(card, client, slot, playCard) { openCard(card) }
                    }
                }
            }
            if (also != null) {
                item(key = "also:$shelfIndex") {
                    // With no numbered run, the Series heading already says "Also in this world" and carries the count.
                    val title = if (run != null) rows.alsoHeading() else rows.title
                    TvRow("also$shelfIndex", title, if (run != null) null else rows.kindLine, also.items, { it.id }) { card, slot ->
                        MediaCard(card, client, slot, playCard) { openCard(card) }
                    }
                }
            }
        }
        if (universe.cast.isNotEmpty()) {
            item(key = "cast") {
                Column(Modifier.padding(horizontal = 64.dp, vertical = 8.dp)) {
                    Text("Cast", style = MaterialTheme.typography.headlineMedium)
                    Spacer(Modifier.height(8.dp))
                    // Focusable without an action, so the remote can move down here and the list scrolls into view.
                    universe.cast.forEach { member ->
                        Column(Modifier.focusable()) {
                            Text(member.name, style = MaterialTheme.typography.titleMedium)
                            castCharactersLine(member)?.let { Text(it, style = MaterialTheme.typography.bodyMedium) }
                        }
                        Spacer(Modifier.height(8.dp))
                    }
                }
            }
        }
        if (universe.adaptations.isNotEmpty()) {
            item(key = "adaptations") {
                Column(Modifier.padding(horizontal = 64.dp, vertical = 8.dp)) {
                    Text("Adaptations", style = MaterialTheme.typography.headlineMedium)
                    Spacer(Modifier.height(8.dp))
                    universe.adaptations.forEach { link ->
                        Text(adaptationLine(link), style = MaterialTheme.typography.bodyLarge, modifier = Modifier.focusable())
                        Spacer(Modifier.height(6.dp))
                    }
                }
            }
        }
    }
}

@Composable
private fun PhotoScreen(client: TuvimaClient, items: List<ViewItem>, startIndex: Int, back: () -> Unit) {
    var index by remember { mutableIntStateOf(startIndex.coerceIn(0, items.lastIndex)) }
    val item = items[index]
    val bitmap by produceState<Bitmap?>(initialValue = null, key1 = item.id) {
        value = runCatching {
            val bytes = client.viewPreview(item.id, 1280)
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
        }.getOrNull()
    }
    val image = bitmap
    Column(Modifier.fillMaxSize().padding(horizontal = 64.dp, vertical = 32.dp)) {
        Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            if (image != null) {
                Image(image.asImageBitmap(), item.displayTitle(), Modifier.fillMaxSize(), contentScale = ContentScale.Fit)
            } else {
                if (LocalTvDisplay.current.reduceAnimation) Text("Loading…") else CircularProgressIndicator()
            }
        }
        Spacer(Modifier.height(16.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Button(onClick = { if (index > 0) index -= 1 }, enabled = index > 0) { Text("PREVIOUS") }
            Button(onClick = { if (index < items.lastIndex) index += 1 }, enabled = index < items.lastIndex) { Text("NEXT") }
            Button(onClick = back) { Text("BACK") }
            Text(
                listOfNotNull(item.displayTitle(), item.capturedAt?.take(10), item.locationName).joinToString(" · "),
                maxLines = 1,
            )
        }
    }
}

@Composable
private fun SearchScreen(state: TvState.Search, search: (String) -> Unit, open: (TvSearchResult) -> Unit) {
    var query by remember(state.query) { mutableStateOf(state.query) }
    val focus = LocalTvFocus.current
    val keys = remember(state.results) { TvFocusKeys.unique(state.results.map { "${it.entityType}:${it.id}" }) }
    LazyColumn(
        Modifier.fillMaxSize().padding(64.dp),
        state = focus.memory.list("${focus.screen}/page"),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        item(key = "header") {
            Text("SEARCH", style = MaterialTheme.typography.displaySmall)
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                OutlinedTextField(
                    query,
                    { query = it },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { search(query) }),
                    modifier = Modifier.fillMaxWidth(0.6f),
                )
                Button(onClick = { search(query) }) { Text("SEARCH") }
            }
        }
        if (state.results.isEmpty()) item(key = "empty") { Text("No results for “${state.query}”.") }
        itemsIndexed(state.results, key = { index, _ -> "result:${keys[index]}" }) { index, result ->
            FocusCard(Modifier.fillMaxWidth(), { open(result) }, focusKey = keys[index]) {
                Column(Modifier.padding(18.dp)) {
                    Text(result.title, style = MaterialTheme.typography.titleLarge)
                    result.subtitle?.let { Text(it) }
                }
            }
        }
    }
}

@Composable
private fun DetailScreen(state: TvState.Detail, play: (String, String?, String, String) -> Unit, openUniverse: (String) -> Unit, back: () -> Unit) {
    Column(Modifier.fillMaxSize().padding(72.dp), verticalArrangement = Arrangement.Center) {
        Text(state.detail.title, style = MaterialTheme.typography.displayMedium)
        state.detail.subtitle?.let { Text(it, style = MaterialTheme.typography.headlineSmall) }
        if (state.detail.facts.isNotBlank()) Text(state.detail.facts, modifier = Modifier.padding(top = 12.dp))
        state.detail.description?.let { Text(it, modifier = Modifier.fillMaxWidth(0.7f).padding(top = 20.dp)) }
        Row(Modifier.padding(top = 28.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            state.playableAssetId?.let { asset -> Button(onClick = { play(asset, state.detail.title, state.entityType, state.entityId) }) { Text("PLAY") } }
            state.detail.universeQid?.let { qid -> Button(onClick = { openUniverse(qid) }) { Text("UNIVERSE") } }
            Button(onClick = back) { Text("BACK") }
        }
    }
}

private fun parseSearch(json: JSONObject): List<TvSearchResult> = buildList {
    val seen = mutableSetOf<String>()
    val sections = json.optJSONArray("sections") ?: return@buildList
    for (sectionIndex in 0 until sections.length()) {
        val results = sections.optJSONObject(sectionIndex)?.optJSONArray("results") ?: continue
        for (resultIndex in 0 until results.length()) {
            val value = results.optJSONObject(resultIndex) ?: continue
            val route = value.optString("detailRoute").split('/').filter(String::isNotBlank)
            val id = route.lastOrNull() ?: value.optString("id")
            val entityType = route.dropLast(1).lastOrNull() ?: value.optString("entityType", "work")
            if (id.isBlank() || !seen.add("$entityType:$id")) continue
            add(TvSearchResult(id, entityType, value.optString("title"), value.optString("subtitle").takeIf(String::isNotBlank)))
        }
    }
}

private fun parseDetail(json: JSONObject): TvDetail {
    val facts = json.optJSONObject("facts")
    val factText = listOf("year", "rating", "contentRating", "runtime", "duration")
        .mapNotNull { key -> facts?.optString(key)?.takeIf(String::isNotBlank) }
        .distinct()
        .joinToString(" · ")
    return TvDetail(
        title = json.optString("title", "Library"),
        subtitle = json.optString("subtitle").takeIf(String::isNotBlank),
        description = json.optString("description").takeIf(String::isNotBlank),
        facts = factText,
        universeQid = json.optJSONObject("universeLink")?.optString("qid")?.trim()?.takeIf(String::isNotEmpty),
    )
}

private fun detailEntityType(mediaType: String): String {
    val value = mediaType.lowercase()
    return when {
        "movie" in value -> "movie"
        "episode" in value -> "tvEpisode"
        "tv" in value -> "tvShow"
        "audiobook" in value -> "audiobook"
        "book" in value -> "book"
        "comic" in value -> "comicIssue"
        "music" in value -> "musicAlbum"
        else -> "work"
    }
}

private fun cardDetailTarget(card: DisplayCard): Pair<String, String> {
    card.actions.firstNotNullOfOrNull { action ->
        action.webUrl?.takeIf { "/details/" in it }?.split('/')?.filter(String::isNotBlank)?.takeIf { it.size >= 2 }
            ?.let { it[it.size - 2] to it.last() }
    }?.let { return it }
    card.collectionId?.let { return "collection" to it }
    return detailEntityType(card.mediaType) to (card.workId ?: card.id)
}

@Composable
private fun AuthenticatedArtwork(client: TuvimaClient, url: String) {
    val bitmap by produceState<android.graphics.Bitmap?>(null, url) {
        value = runCatching {
            val bytes = client.authenticatedBytes(url)
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
        }.getOrNull()
    }
    bitmap?.let { Image(it.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) }
}

@Composable
private fun LoadingScreen(message: String, shape: TvSkeletonShape) {
    val reduceAnimation = LocalTvDisplay.current.reduceAnimation
    if (shape == TvSkeletonShape.None) {
        Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            // The spinner is the one thing that always moves; with Reduce animation on, the words alone say it is working.
            if (!reduceAnimation) {
                CircularProgressIndicator()
                Spacer(Modifier.height(20.dp))
            }
            TvLoadingMessage(message)
        }
    } else {
        // A quiet placeholder in the shape of the page that is coming, never a blank screen.
        Column(Modifier.fillMaxSize().padding(top = 40.dp)) {
            Row(Modifier.padding(horizontal = 64.dp), verticalAlignment = Alignment.CenterVertically) {
                if (!reduceAnimation) {
                    CircularProgressIndicator(Modifier.size(28.dp))
                    Spacer(Modifier.width(16.dp))
                }
                TvLoadingMessage(message)
            }
            Spacer(Modifier.height(28.dp))
            TvSkeleton(shape)
        }
    }
}

/** Settings for this television only: Row density, Reduce animation and Match frame rate and resolution (specs tv-speed-and-remote-navigation D4 and D6, hdr-and-surround D5); nothing here is sent to the Engine. */
@Composable
private fun SettingsScreen(
    settings: TvDisplaySettings,
    deviceIsSlow: Boolean,
    onChange: (TvDisplaySettings) -> Unit,
    back: () -> Unit,
) {
    val reduce = settings.effectiveReduceAnimation(deviceIsSlow)
    Column(Modifier.fillMaxSize().padding(horizontal = 72.dp, vertical = 48.dp), verticalArrangement = Arrangement.Center) {
        Text("SETTINGS", style = MaterialTheme.typography.displaySmall)
        Text("These choices are kept on this television only.")
        Spacer(Modifier.height(28.dp))
        Text("Row density", style = MaterialTheme.typography.headlineSmall)
        Spacer(Modifier.height(8.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            TvRowDensity.entries.forEach { density ->
                val selected = settings.density == density
                Button(onClick = { onChange(settings.copy(density = density)) }) {
                    Text(if (selected) "✓ ${density.label}" else density.label)
                }
            }
        }
        Spacer(Modifier.height(28.dp))
        Text("Reduce animation", style = MaterialTheme.typography.headlineSmall)
        Text(
            if (settings.reduceAnimation == null && deviceIsSlow) "On by default: this television is on the slower side."
            else "Fewer moving parts, for a quicker feel on slower televisions.",
        )
        Spacer(Modifier.height(8.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Button(onClick = { onChange(settings.copy(reduceAnimation = !reduce)) }) { Text(if (reduce) "ON" else "OFF") }
        }
        Spacer(Modifier.height(28.dp))
        Text("Match frame rate and resolution", style = MaterialTheme.typography.headlineSmall)
        Text("Asks the television to show films at their own speed and size. The screen may go dark for a moment when a film starts.")
        Spacer(Modifier.height(8.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Button(onClick = { onChange(settings.copy(matchFrameRate = !settings.matchFrameRate)) }) {
                Text(if (settings.matchFrameRate) "ON" else "OFF")
            }
        }
        Spacer(Modifier.height(36.dp))
        Button(onClick = back) { Text("BACK") }
    }
}

@Composable
private fun ErrorScreen(message: String, onBack: (() -> Unit)?, reset: () -> Unit) = Column(
    Modifier.fillMaxSize().padding(96.dp),
    verticalArrangement = Arrangement.Center,
) {
    Text("Library needs attention", style = MaterialTheme.typography.headlineLarge)
    Spacer(Modifier.height(12.dp))
    Text(message)
    Spacer(Modifier.height(24.dp))
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        if (onBack != null) Button(onClick = onBack) { Text("BACK") }
        Button(onClick = reset) { Text("Connect again") }
    }
}

private const val DEFAULT_SCOPES =
    "library.read artwork.read progress.read progress.write queue.read queue.write playback.read playback.write"
