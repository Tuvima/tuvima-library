import AVFoundation
import TuvimaCore
import UIKit

// Watch Together on the iPhone and iPad (spec watch-together-v5, WP6). The room, the polling and the staying in step are
// `TuvimaCore` (`WatchTogetherRoom`, `WatchTogetherDriver`); this file is the glue to the one player: what the driver may see of it
// and do to it, joining a room, and following the room to another title. Nothing here relays video: every member streams from the
// Engine with this same player.

/// The name of the title a room is on, as its page gives it.
struct TogetherTitle: Equatable {
    let title: String
    let subtitle: String?
    let posterPath: String?
    let showID: UUID?
}

/// The link between the room and the player: it runs the driver while the person is in a room and lets go when the video closes.
@MainActor
final class TogetherLink {
    let room: WatchTogetherRoom
    /// The room's chat (spec watch-together-v5, WP9); it follows the room by itself and holds nothing while the room is not joined.
    let chat: WatchTogetherChat?
    private let driver: WatchTogetherDriver
    private let isLooking: @MainActor () -> Bool
    private var task: Task<Void, Never>?

    init(room: WatchTogetherRoom, chat: WatchTogetherChat? = nil, player: any WatchTogetherPlayerPort, isLooking: @escaping @MainActor () -> Bool) {
        self.room = room
        self.chat = chat
        self.driver = WatchTogetherDriver(room: room, player: player)
        self.isLooking = isLooking
    }

    /// Starts keeping the player in step (the person just joined). The look ends by itself when the room is over for them.
    func start() {
        task?.cancel()
        task = Task { [driver, isLooking] in
            await driver.run(isLooking: isLooking)
        }
    }

    /// The Leave button: out of the room, and the person carries on watching on their own.
    func leave() async {
        await room.leave()
    }

    /// The video closed (or the person signed out or switched profile): stop looking and leave the room. Without `tellServer` the
    /// Engine is not asked (it drops a silent member by itself).
    func closed(tellServer: Bool) {
        task?.cancel()
        task = nil
        driver.settle()
        guard tellServer else { return room.reset() }
        let room = room
        Task {
            await room.leave()
            room.clearNotice()
        }
    }
}

/// What Watch Together sees of the video player, and the few things it may do to it.
@MainActor
final class TogetherPlayer: WatchTogetherPlayerPort {
    private weak var playback: PlaybackCoordinator?

    init(playback: PlaybackCoordinator) { self.playback = playback }

    func snapshot() -> WatchTogetherPlayerSnapshot? {
        // Connecting, failed or between two titles: there is no picture to compare yet.
        guard let playback, playback.loadState == .ready, playback.player.currentItem != nil,
              let item = playback.current, item.kind.isVideo else { return nil }
        let seconds = playback.player.currentTime().seconds
        return WatchTogetherPlayerSnapshot(
            assetID: item.assetID,
            workID: item.workID,
            // Wanting it to play is what counts: a stall while buffering is not a pause.
            isPlaying: playback.isPlaying && !playback.ended,
            positionSeconds: seconds.isFinite ? max(0, seconds) : 0,
            rate: playback.speed,
            isBuffering: playback.player.timeControlStatus == .waitingToPlayAtSpecifiedRate
        )
    }

    func play() { playback?.resume() }

    func pause() { playback?.pause() }

    func seek(to seconds: Double) { playback?.seek(to: seconds) }

    // The room's speed, not the person's own choice, so it is not remembered on this device.
    func changeRate(_ rate: Double) { playback?.setSpeed(rate, remember: false) }

    func openTitle(assetID: UUID, workID: UUID?) -> Bool {
        playback?.followRoom(assetID: assetID, workID: workID) ?? false
    }
}

extension PlaybackCoordinator {
    /// Whether to look at the player now. Not while the app is away with the video paused for it (what the player does then is not
    /// the person's doing, and a report would start it playing again); Picture in Picture and another screen keep playing, so they count.
    var togetherMayLook: Bool {
        UIApplication.shared.applicationState != .background || pictureInPictureActive || player.isExternalPlaybackActive
    }

    /// The name of a room's title from its page, or nil when the server cannot give it quickly (the generic line stands).
    func togetherTitle(workID: UUID?) async -> TogetherTitle? {
        guard let id = WatchTogetherIDs.real(workID), let api else { return nil }
        let answer = await briefly(seconds: 1.5) { () async throws -> DetailAnswer? in
            try await api.detailAnswer(entityType: "work", id: id)
        }
        guard let answer else { return nil }
        return TogetherTitle(
            title: answer.page.title, subtitle: answer.page.subtitle, posterPath: answer.page.posterPath, showID: answer.listing.showID
        )
    }

    /// Joins the room an invitation names and opens its title; the driver then puts the player in step with the others.
    func joinTogether(_ invite: WatchTogetherInvite) async {
        guard let link = together else { return }
        let call = await link.room.join(invite)
        guard case .ok(let session) = call else { return }
        let workID = session.workID ?? invite.workID
        let named = await togetherTitle(workID: workID)
        playRoom(
            PlaybackQueueEntry(
                assetID: session.assetID,
                title: named?.title ?? "Library",
                subtitle: named?.subtitle,
                artworkPath: named?.posterPath,
                kind: .film,
                workID: workID,
                showID: named?.showID
            )
        )
        link.start()
    }

    /// The room moved to another file: this screen follows it the way it follows an episode picked from the Episodes panel.
    /// False when it cannot start right now (the driver asks again).
    func followRoom(assetID: UUID, workID: UUID?) -> Bool {
        guard let item = current, item.kind.isVideo, loadState != .preparing else { return false }
        if let episode = show.find(assetID) {
            replaceCurrent(with: entry(for: episode, after: item))
            return true
        }
        replaceCurrent(
            with: PlaybackQueueEntry(
                assetID: assetID, title: title ?? "Library", artworkPath: ClientRoutes.assetCover(assetID), kind: item.kind,
                workID: workID, showID: item.showID, showTitle: item.showTitle
            )
        )
        // The name of the new title, when the server can give it; the old name stays until then.
        Task { [weak self] in
            guard let self, let named = await self.togetherTitle(workID: workID), let now = self.current, now.assetID == assetID else { return }
            self.showEpisode(
                now.with(
                    title: named.title, subtitle: named.subtitle, artworkPath: named.posterPath ?? now.artworkPath, kind: now.kind,
                    showID: named.showID ?? now.showID
                )
            )
        }
        return true
    }
}
