import Foundation
import TuvimaCore

/// Reconcile new members on foreground, on opening a playlist and after saving an edit.
/// Removing a member never removes another playlist's or a manually downloaded copy.
@MainActor
enum PlaylistSync {
    static let favorites = UUID(uuid: (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))

    static func namespace(_ api: TuvimaAPIClient, _ token: ClientToken) -> String {
        "tuvima.keptPlaylists.\(api.origin.absoluteString).\(token.deviceID).\(token.profileID)"
    }

    static func ids(_ key: String) -> Set<UUID> {
        Set((UserDefaults.standard.stringArray(forKey: key) ?? []).compactMap(UUID.init(uuidString:)))
    }

    static func set(_ keep: Bool, id: UUID, namespace: String) {
        var values = ids(namespace)
        if keep { values.insert(id) } else { values.remove(id) }
        UserDefaults.standard.set(values.map(\.uuidString), forKey: namespace)
    }

    static func refreshAll(_ environment: AppEnvironment) async {
        guard let api = environment.api, let token = await api.currentToken else { return }
        for id in ids(namespace(api, token)) {
            _ = await refresh(id, environment: environment)
        }
    }

    static func refresh(_ id: UUID, environment: AppEnvironment) async -> String {
        guard let api = environment.api, let token = await api.currentToken, let binding = await api.profileBinding,
              token.profileID == binding.profileID else { return "" }
        let key = namespace(api, token)
        guard ids(key).contains(id) else { return "" }
        do {
            if id == favorites {
                let cards = try await ProfileScope.$bound.withValue(binding) { try await api.favoriteSongs() }
                guard environment.api === api, await api.profileBinding == binding, ids(key).contains(id),
                      environment.downloads.hasActiveProfile(binding.profileID) else { return "" }
                let files = cards.compactMap(ListPlay.entry).map {
                    DetailChild(assetID: $0.assetID, title: $0.title, subtitle: $0.artist, artworkPath: $0.artworkPath,
                                entityType: "musicTrack", groupKey: "favorites", groupTitle: "Favorites")
                }
                return environment.downloads.downloadBatch(files, parentTitle: nil, showID: nil)
            }
            var cursor: String?
            var seen = Set<String>()
            var songs: [PlaylistSong] = []
            repeat {
                try Task.checkCancellation()
                let page = try await ProfileScope.$bound.withValue(binding) {
                    try await api.playlistSongsPage(id, cursor: cursor)
                }
                songs.append(contentsOf: page.items)
                if page.hasMore != true { break }
                guard let next = page.nextCursor, seen.insert(next).inserted,
                      seen.count < PlaylistsLogic.maxSongPages else {
                    return "Playlist incomplete. Try again later."
                }
                cursor = next
            } while cursor != nil

            guard await api.profileBinding == binding, environment.api === api, ids(key).contains(id),
                  environment.downloads.hasActiveProfile(binding.profileID) else { return "" }
            return environment.downloads.downloadBatch(PlaylistsLogic.downloadChildren(songs), parentTitle: nil, showID: nil)
        } catch {
            return "Could not sync. Will retry when you reopen Library."
        }
    }
}
