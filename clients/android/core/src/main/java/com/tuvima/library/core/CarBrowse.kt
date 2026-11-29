package com.tuvima.library.core

// Android Auto (spec native-apps WP11, issue 787): what the car's list holds, in which order, and what the Now playing card's extra buttons
// are. The car draws everything itself from lists and one card, so nothing here draws anything: these are the rules the media service turns
// into its browse tree, its search and its buttons. Every name and order is the contract's "Cars" section
// (clients/contracts/v1/player-controls.md); a test compares it with the file. Nothing is added on the Engine's side: every list is a read the
// phone already makes, and the Engine alone decides what the signed-in profile may see (a Kids profile gets the Kids list), so no rule here
// filters by profile. Driving safety: only songs and audiobooks ever appear (no video, no pictures to browse), and each list is short.

/** One entry of the car list, the same four as CarPlay's tabs. The declaration order IS the contract's order; [title] is the contract table's word for the row. */
enum class CarEntry(val title: String, val nodeId: String) {
    Continue("Continue", "car:continue"),
    Music("Music", "car:music"),
    Audiobooks("Audiobooks", "car:audiobooks"),
    Playlists("Playlists", "car:playlists"),
}

/** What the Music entry holds, in the contract's order. */
enum class CarMusicFolder(val title: String, val nodeId: String) {
    RecentlyPlayed("Recently played", "car:music:recent"),
    Artists("Artists", "car:music:artists"),
    Albums("Albums", "car:music:albums"),
    Songs("Songs", "car:music:songs"),
}

/** A place in the car's browse tree, read back from the id the media service gave it. */
sealed interface CarNode {
    data object Root : CarNode
    data class Entry(val entry: CarEntry) : CarNode

    /** One of the lists inside Music. */
    data class Music(val folder: CarMusicFolder) : CarNode

    /** One artist of the Artists list, by name; that artist's songs are the list. */
    data class Artist(val name: String) : CarNode

    /** An album, opened by the Details page's own (type, id) pair; its songs are the list. */
    data class Album(val entityType: String, val id: String) : CarNode

    /** One of the profile's playlists, opened by its id; its songs are the list. */
    data class Playlist(val id: String) : CarNode

    /** A search result that plays: [audiobook] says which kind, so a voice request never starts the wrong thing. */
    data class Hit(val audiobook: Boolean, val entityType: String, val id: String) : CarNode

    /** A song or audiobook file in a list; [listId] is the list it was shown in (null when the id does not say). */
    data class Play(val assetId: String, val listId: String? = null) : CarNode
}

object CarList {
    const val ROOT_ID = "tuvima-root"

    /** Android Auto shows the root's entries as tabs and has room for four, which is the whole of the contract's list ([rootEntries]). */
    const val ROOT_TAB_LIMIT = 4

    /** A list in the car stays short: the first 50 are read, and the car pages through them by the size it asks for. */
    const val NODE_LIMIT = 50

    /**
     * Playlists are in the contract's list and the phone reads them now (`GET /api/v1/collections/playlists`, WP18 and WP19), so the row is on.
     * The root takes the contract's order, so the flag stays the one switch the root list filters on.
     */
    const val PLAYLISTS_AVAILABLE = true

    /** The Engine's shelf of the Music home that holds what was played last. */
    const val RECENTLY_PLAYED_SHELF = "recently-played"

    private const val SEP = ":"
    private const val PLAY_LIST_MARK = "|"
    private const val PLAY = "car:play"
    private const val ARTIST = "car:artist"
    private const val ALBUM = "car:album"
    private const val PLAYLIST = "car:playlist"
    private const val HIT = "car:hit"

    /** The root's tabs in the contract's order, at most [ROOT_TAB_LIMIT]: Continue, Music, Audiobooks and Playlists. */
    fun rootEntries(playlistsAvailable: Boolean = PLAYLISTS_AVAILABLE): List<CarEntry> =
        CarEntry.entries.filter { playlistsAvailable || it != CarEntry.Playlists }

    fun artistId(name: String): String = "$ARTIST$SEP$name"

    fun albumId(entityType: String, id: String): String = "$ALBUM$SEP$entityType$SEP$id"

    fun playlistId(id: String): String = "$PLAYLIST$SEP$id"

    fun hitId(audiobook: Boolean, entityType: String, id: String): String = "$HIT$SEP${if (audiobook) "a" else "m"}$SEP$entityType$SEP$id"

    /** A file's id in a list. It names the list too, so a press plays the list the file was pressed in even when it sits in two lists. */
    fun playId(assetId: String, listId: String): String = "$PLAY$SEP$assetId$PLAY_LIST_MARK$listId"

    /** What an id from the car points at; null for an id this app never gave out. */
    fun parse(id: String?): CarNode? {
        if (id.isNullOrBlank()) return null
        if (id == ROOT_ID) return CarNode.Root
        CarEntry.entries.firstOrNull { it.nodeId == id }?.let { return CarNode.Entry(it) }
        CarMusicFolder.entries.firstOrNull { it.nodeId == id }?.let { return CarNode.Music(it) }
        val parts = id.split(SEP, limit = 4)
        return when (parts.firstOrNull()) {
            "car" -> when (parts.getOrNull(1)) {
                "artist" -> id.removePrefix("$ARTIST$SEP").takeIf { it.isNotBlank() && it != id }?.let { CarNode.Artist(it) }
                "play" -> id.removePrefix("$PLAY$SEP").takeIf { it.isNotBlank() && it != id }?.let { rest ->
                    val asset = rest.substringBefore(PLAY_LIST_MARK).takeIf(String::isNotBlank)
                    val list = rest.substringAfter(PLAY_LIST_MARK, "").takeIf(String::isNotBlank)
                    asset?.let { CarNode.Play(it, list) }
                }
                "album" -> {
                    val type = parts.getOrNull(2)?.takeIf(String::isNotBlank)
                    val key = parts.getOrNull(3)?.takeIf(String::isNotBlank)
                    if (type != null && key != null) CarNode.Album(type, key) else null
                }
                "playlist" -> id.removePrefix("$PLAYLIST$SEP").takeIf { it.isNotBlank() && it != id }?.let { CarNode.Playlist(it) }
                "hit" -> {
                    val rest = id.removePrefix("$HIT$SEP").split(SEP, limit = 3)
                    val kind = rest.getOrNull(0)
                    val type = rest.getOrNull(1)?.takeIf(String::isNotBlank)
                    val key = rest.getOrNull(2)?.takeIf(String::isNotBlank)
                    if ((kind == "a" || kind == "m") && type != null && key != null) CarNode.Hit(kind == "a", type, key) else null
                }
                else -> null
            }
            else -> null
        }
    }

    /** The Audiobooks entry's read: the Listen lane's audiobooks, newest first. */
    fun audiobooksQuery(): BrowseQuery = BrowseQuery(
        lane = ListenLogic.LANE,
        mediaType = "Audiobook",
        sort = "newest",
        offset = 0,
        limit = NODE_LIMIT,
    )

    /** The Songs list's read: every song by title, or only one artist's. */
    fun songsQuery(artist: String? = null): BrowseQuery =
        ListenLogic.songsQuery(null, SongSort.Title, artist, 0).copy(limit = NODE_LIMIT)

    /** What was played last, from the Music home's own shelf; empty when the Engine has no such shelf. */
    fun recentlyPlayed(page: DisplayPage): List<CarCard> =
        CarCards.items(page.shelves.firstOrNull { it.key == RECENTLY_PLAYED_SHELF }?.items.orEmpty())

    /** The part of a list the car asked for. A page or size that makes no sense gives the first [NODE_LIMIT]. */
    fun <T> slice(items: List<T>, page: Int, pageSize: Int): List<T> {
        val size = if (pageSize <= 0) NODE_LIMIT else minOf(pageSize, NODE_LIMIT)
        val start = (maxOf(page, 0).toLong() * size).coerceAtMost(items.size.toLong()).toInt()
        return items.subList(start, minOf(start + size, items.size))
    }
}

enum class CarCardKind { Song, Album, Artist, Audiobook, Playlist }

/**
 * One row of a car list. A song or audiobook has [assetId] (the file that plays); an album has [detailType] and [detailId] (the Details page
 * that lists its songs); a playlist has its id in [detailId] (its songs are read from the playlist route); an artist is known by [title].
 */
data class CarCard(
    val kind: CarCardKind,
    val title: String,
    val line: String?,
    val assetId: String? = null,
    val workId: String? = null,
    val artist: String? = null,
    val album: String? = null,
    val artworkUrl: String? = null,
    val detailType: String? = null,
    val detailId: String? = null,
) {
    /** The song as a queue entry; null for anything else. */
    fun toTrack(): QueueTrack? =
        if (kind == CarCardKind.Song && !assetId.isNullOrBlank()) {
            QueueTrack(assetId = assetId, title = title, artist = artist, album = album, artworkUrl = artworkUrl, workId = workId)
        } else {
            null
        }
}

object CarCards {
    /**
     * What a card is in the car, or null when it has no place there. Only audio is drawn: video, books, comics, pictures and anything with no
     * file to play (and no album page to open) are left out, so nothing in the car can start a video.
     */
    fun of(card: DisplayCard): CarCard? {
        val title = card.title.trim().ifEmpty { return null }
        val type = card.mediaType.lowercase()
        val art = card.squareArtUrl ?: card.posterUrl ?: card.artworkUrl
        return when {
            "audiobook" in type -> {
                val asset = card.playableAssetId()?.takeIf(String::isNotBlank) ?: return null
                CarCard(CarCardKind.Audiobook, title, card.subtitle?.trim()?.takeIf(String::isNotEmpty), assetId = asset, workId = card.workId, artworkUrl = art)
            }
            type == ListenLogic.MEDIA_TYPE.lowercase() -> when (card.groupingType) {
                "album" -> {
                    val target = card.actions.firstNotNullOfOrNull { detailTargetFromRoute(it.webUrl) } ?: return null
                    CarCard(
                        CarCardKind.Album, title, card.subtitle?.trim()?.takeIf(String::isNotEmpty),
                        artist = card.subtitle, artworkUrl = art, detailType = target.first, detailId = target.second,
                    )
                }
                "artist" -> null
                else -> {
                    val track = PlayQueue.trackOf(card) ?: return null
                    CarCard(
                        CarCardKind.Song, title, PlayQueue.secondLine(track),
                        assetId = track.assetId, workId = track.workId, artist = track.artist, album = track.album, artworkUrl = track.artworkUrl,
                    )
                }
            }
            else -> null
        }
    }

    /** The rows of a list: audio only, each file or album once, at most [CarList.NODE_LIMIT]. */
    fun items(cards: List<DisplayCard>): List<CarCard> {
        val seen = HashSet<String>()
        return cards.mapNotNull(::of)
            .filter { seen.add(keyOf(it)) }
            .take(CarList.NODE_LIMIT)
    }

    /** The artists of the Artists shelf as folders, each name once, at most [CarList.NODE_LIMIT]. */
    fun artists(cards: List<DisplayCard>): List<CarCard> {
        val seen = HashSet<String>()
        return cards
            .filter { it.groupingType == "artist" && it.title.isNotBlank() && seen.add(it.title.trim().lowercase()) }
            .take(CarList.NODE_LIMIT)
            .map { CarCard(CarCardKind.Artist, it.title.trim(), it.subtitle?.trim()?.takeIf(String::isNotEmpty)) }
    }

    /** One artist's songs: the Engine's creator filter also matches part of a shared name, so each card is checked again. */
    fun artistSongs(cards: List<DisplayCard>, artist: String): List<CarCard> =
        items(cards.filter { ListenLogic.isByArtist(it, artist) }).filter { it.kind == CarCardKind.Song }

    /**
     * The profile's playlists as folders, in the order the Engine gave (pinned first, then the profile's own order), at most [CarList.NODE_LIMIT].
     * An empty playlist is left out: a folder with nothing to play is no use on the road.
     */
    fun playlists(playlists: List<Playlist>): List<CarCard> {
        val seen = HashSet<String>()
        return playlists
            .filter { it.itemCount > 0 && it.name.isNotBlank() && seen.add(it.id) }
            .take(CarList.NODE_LIMIT)
            .map { CarCard(CarCardKind.Playlist, it.name.trim(), PlaylistsLogic.tileLine(it), detailType = PlaylistsLogic.SEARCH_TYPE, detailId = it.id) }
    }

    /** The songs of one playlist as rows, in the playlist's order; a song with no file (an album row of a smart playlist) is left out, and the list stops at [CarList.NODE_LIMIT]. */
    fun playlistSongs(songs: List<PlaylistSong>): List<CarCard> {
        // A file listed twice would give two rows the same id in the car, so each file appears once.
        val seen = HashSet<String>()
        return songs.mapNotNull(PlaylistsLogic::trackOf).filter { seen.add(it.assetId) }.take(CarList.NODE_LIMIT).map { track ->
            CarCard(
                CarCardKind.Song, track.title, PlayQueue.secondLine(track),
                assetId = track.assetId, workId = track.workId, artist = track.artist, album = track.album, artworkUrl = track.artworkUrl,
            )
        }
    }

    /** The songs of an album's Details page as rows, in the page's order. */
    fun songsOf(tracks: List<QueueTrack>): List<CarCard> =
        tracks.filter { it.assetId.isNotBlank() }.take(CarList.NODE_LIMIT).map { track ->
            CarCard(
                CarCardKind.Song, track.title, PlayQueue.secondLine(track),
                assetId = track.assetId, workId = track.workId, artist = track.artist, album = track.album, artworkUrl = track.artworkUrl,
            )
        }

    private fun keyOf(card: CarCard): String = when (card.kind) {
        CarCardKind.Album -> "album:${card.detailType}:${card.detailId}"
        CarCardKind.Playlist -> "playlist:${card.detailId}"
        CarCardKind.Artist -> "artist:${card.title}"
        else -> "file:${card.assetId}"
    }
}

/** What a press or a voice request starts. */
sealed interface CarPlan {
    /** These songs, from the one pointed at. */
    data class Songs(val request: PlayQueueRequest) : CarPlan

    /** One audiobook file. */
    data class Book(val assetId: String, val title: String, val author: String?, val workId: String?, val artworkUrl: String?) : CarPlan
}

object CarPlayPlan {
    /**
     * A press on a file in a list. A song plays the songs of that list from it (so the car goes on to the next song by itself); an audiobook
     * plays alone. Null when the list does not hold the file.
     */
    fun forPress(list: List<CarCard>, assetId: String, source: String?): CarPlan? {
        val pressed = list.firstOrNull { it.assetId == assetId } ?: return null
        return when (pressed.kind) {
            CarCardKind.Audiobook -> CarPlan.Book(assetId, pressed.title, pressed.line, pressed.workId, pressed.artworkUrl)
            CarCardKind.Song -> {
                val tracks = list.mapNotNull { it.toTrack() }
                val start = tracks.indexOfFirst { it.assetId == assetId }.takeIf { it >= 0 } ?: return null
                CarPlan.Songs(PlayQueue.normalise(PlayQueueRequest(tracks, start, shuffle = false, sourceName = clean(source))))
            }
            CarCardKind.Album, CarCardKind.Artist, CarCardKind.Playlist -> null
        }
    }

    /** A press (or request) on an album's page: all its songs from the first. */
    fun forAlbum(detail: DetailModel): CarPlan? {
        val tracks = PlayQueue.tracksOf(detail.children, detail.title, detail.subtitle, detail.artworkUrl).filter { it.assetId.isNotBlank() }
        if (tracks.isEmpty()) return null
        return CarPlan.Songs(PlayQueue.normalise(PlayQueueRequest(tracks, 0, shuffle = false, sourceName = clean(detail.title))))
    }

    /** What a search result's own Details page starts: an album's songs, a song's file, or an audiobook's file. */
    fun forHit(hit: CarNode.Hit, detail: DetailModel): CarPlan? {
        return when (val target = DetailPlay.resolve(null, detail.children, detail.title, detail.subtitle, detail.artworkUrl)) {
            DetailPlayTarget.Nothing -> null
            is DetailPlayTarget.Songs ->
                CarPlan.Songs(PlayQueue.normalise(PlayQueueRequest(target.tracks, 0, shuffle = false, sourceName = target.sourceName)))
            is DetailPlayTarget.OneFile ->
                if (hit.audiobook) {
                    CarPlan.Book(target.assetId, detail.title, detail.subtitle, hit.id, detail.artworkUrl)
                } else {
                    val track = QueueTrack(target.assetId, detail.title, detail.subtitle, null, detail.artworkUrl, workId = hit.id)
                    CarPlan.Songs(PlayQueueRequest(listOf(track), 0, shuffle = false, sourceName = null))
                }
        }
    }

    /** A song named in a voice request when its page lists no file: the song list narrowed by the spoken title, the exact title first. */
    fun forSongTitle(title: String, cards: List<DisplayCard>): CarPlan? {
        val songs = CarCards.items(cards).filter { it.kind == CarCardKind.Song }
        val pick = songs.firstOrNull { it.title.equals(title.trim(), ignoreCase = true) } ?: songs.firstOrNull() ?: return null
        return forPress(songs, pick.assetId.orEmpty(), null)
    }

    private fun clean(source: String?): String? = source?.trim()?.takeIf(String::isNotEmpty)
}

/** What a voice request or a typed search asks for. */
sealed interface CarQuery {
    /** "Play music": carry on with what was playing. */
    data object Resume : CarQuery
    data class Text(val text: String) : CarQuery
    data object TooShort : CarQuery
}

object CarSearch {
    /** The most results one search shows in the car. */
    const val MAX_RESULTS = 10

    fun classify(spoken: String?): CarQuery {
        val text = spoken?.trim().orEmpty()
        if (text.isEmpty()) return CarQuery.Resume
        return SearchLogic.queryToSend(text)?.let { CarQuery.Text(it) } ?: CarQuery.TooShort
    }

    /** True for a result the car can play: a song, an album or an audiobook. Anything else (a film, a show, a book, a photo, a playlist) is left out. */
    fun isAudio(hit: SearchHit): Boolean =
        hit.entityType != PlaylistsLogic.SEARCH_TYPE && (isAudiobook(hit) || hit.mediaType.equals(ListenLogic.MEDIA_TYPE, ignoreCase = true))

    fun isAudiobook(hit: SearchHit): Boolean = "audiobook" in hit.mediaType.lowercase()

    /** The playable results in the Engine's own order: the top result, then each kind's list; a result is listed once. */
    fun audioHits(results: SearchResults, limit: Int = MAX_RESULTS): List<SearchHit> {
        val seen = HashSet<String>()
        val all = listOfNotNull(results.topResult) + results.sections.flatMap { it.hits }
        return all.filter { isAudio(it) && seen.add("${it.entityType.lowercase()}:${it.id.lowercase()}") }.take(limit.coerceAtLeast(0))
    }

    fun nodeOf(hit: SearchHit): CarNode.Hit = CarNode.Hit(isAudiobook(hit), hit.entityType, hit.id)
}

/** The listings the service has read, kept for the profile that read them: another profile never sees them (a Kids profile reads its own). */
class CarListings<T> {
    private var profileId: String? = null
    private val lists = LinkedHashMap<String, T>()

    /** Tells the cache who is signed in; a different profile starts it empty. True when that happened. */
    fun useProfile(id: String?): Boolean {
        if (id == profileId) return false
        lists.clear()
        profileId = id
        return true
    }

    operator fun get(key: String): T? = lists[key]

    operator fun set(key: String, value: T) {
        lists[key] = value
    }

    fun remove(key: String) {
        lists.remove(key)
    }

    fun clear() = lists.clear()
}

/**
 * The Now playing card's extra buttons for the car. The card's lines and its own buttons (Previous, Play, Next; or back, forward and the chapter
 * buttons) come from [LockScreen], the lock screen's own fields and actions.
 */
object CarNowPlaying {
    /** The extras the card can carry; [command] is the session command each one sends. */
    enum class Extra(val command: String) {
        Shuffle("com.tuvima.library.CAR_SHUFFLE"),
        Repeat("com.tuvima.library.CAR_REPEAT"),
        Speed("com.tuvima.library.CAR_SPEED"),
    }

    data class ExtraButton(val extra: Extra, val label: String, val selected: Boolean)

    /**
     * The buttons beside the transport: music has Shuffle and Repeat; an audiobook has Speed. The car's card holds only a few extra buttons, so
     * Speed is one button that shows the speed and steps through the contract's presets ([nextSpeed]).
     */
    fun extraButtons(kind: TvMediaKind, shuffle: Boolean, repeat: TvRepeatMode, speed: Double): List<ExtraButton> = when (kind) {
        TvMediaKind.Music -> listOf(
            ExtraButton(Extra.Shuffle, "Shuffle", shuffle),
            ExtraButton(Extra.Repeat, RepeatCycle.label(repeat), repeat != TvRepeatMode.Off),
        )
        TvMediaKind.Audiobook -> listOf(ExtraButton(Extra.Speed, TvPlayerLogic.speedLabel(speed), selected = false))
        else -> emptyList()
    }

    /** The preset after the speed now set (the next one up, then round to the first). */
    fun nextSpeed(current: Double): Double {
        val now = TvPlayerLogic.clampSpeed(current)
        return TvPlayerLogic.SPEED_PRESETS.firstOrNull { it > now + 0.0001 } ?: TvPlayerLogic.SPEED_PRESETS.first()
    }
}

/** When the rest of a car queue may be added (see the media service's startCarQueue). */
object CarQueueFill {
    /**
     * The first song is handed to the session, which then replaces the player's items with it; anything added before that is thrown away with the
     * old items. So the rest waits for the session to have set items again since the queue was started ([setCountNow] above [setCountAtStart]) and
     * for the first song to be the one in play. A song that happened to be loaded already does not count as the session having set it.
     */
    fun canAddRest(setCountAtStart: Int, setCountNow: Int, currentId: String?, firstId: String): Boolean =
        setCountNow > setCountAtStart && currentId == firstId
}
