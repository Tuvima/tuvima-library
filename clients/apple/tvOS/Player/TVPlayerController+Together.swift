import AVFoundation
import TuvimaCore

// Watch Together on the Apple TV (spec watch-together-v5, WP6). The room, the polling and the staying in step are `TuvimaCore`
// (`WatchTogetherRoom`, `WatchTogetherDriver`); this file is the glue to the television player: what the driver may see of it and
// do to it, how a television leaves a room, and when the line about a room goes. Inside a room the television follows the room and
// never picks an episode itself (see `inRoom`).

/// What Watch Together sees of the television player, and the few things it may do to it.
@MainActor
final class TVTogetherPlayer: WatchTogetherPlayerPort {
    private weak var controller: TVPlayerController?

    init(controller: TVPlayerController) { self.controller = controller }

    func snapshot() -> WatchTogetherPlayerSnapshot? {
        // Connecting, failed or between two titles: there is no picture to compare yet.
        guard let controller, controller.manifest != nil, controller.problem == nil, controller.kind.isVideo,
              controller.player.currentItem != nil else { return nil }
        return WatchTogetherPlayerSnapshot(
            assetID: controller.assetID,
            workID: controller.workID,
            // Wanting it to play is what counts: a stall while buffering is not a pause.
            isPlaying: controller.wantsPlay && !controller.ended,
            positionSeconds: controller.position,
            rate: controller.speed,
            isBuffering: controller.player.timeControlStatus == .waitingToPlayAtSpecifiedRate
        )
    }

    func play() { controller?.resume() }

    func pause() { controller?.pause() }

    func seek(to seconds: Double) { controller?.seek(to: seconds) }

    func changeRate(_ rate: Double) { controller?.setRoomSpeed(rate) }

    func openTitle(assetID: UUID, workID: UUID?) -> Bool {
        guard let controller else { return false }
        controller.followRoom(assetID: assetID, workID: workID)
        return true
    }
}

extension TVPlayerController {
    /// Starts looking at the player and the room (the television just joined). The look ends by itself when the room is over.
    func startTogether(_ room: WatchTogetherRoom) {
        let driver = WatchTogetherDriver(room: room, player: TVTogetherPlayer(controller: self))
        togetherTask?.cancel()
        // Video never plays in the background: while the app is away the player is paused for it, which is not the person's doing.
        togetherTask = Task { [weak self] in
            await driver.run(isLooking: { self?.visible ?? false })
        }
    }

    /// "Leave Watch together" (or closing the player): out of the room. A tool of the row, so the television needs no Leave button.
    func leaveTogether() {
        togetherTask?.cancel()
        togetherTask = nil
        guard let room else { return }
        Task {
            await room.leave()
            room.clearNotice()
        }
    }

    /// The tool row's "Leave Watch together": the person carries on watching on their own.
    func leaveRoom() {
        guard let room, room.state.inSession else { return }
        Task { [weak self] in
            await room.leave()
            self?.rebuild()
        }
    }

    /// The room's speed, not the person's own choice, so it is not remembered on this television.
    func setRoomSpeed(_ value: Double) {
        guard kind != .music else { return }
        speed = PlaybackSpeed.clamp(value)
        player.defaultRate = Float(speed)
        if wantsPlay { player.rate = Float(speed) }
        updateNowPlaying()
    }

    /// A line about the room (it ended, a join was refused) stays on screen for a few seconds: the television has no Close button.
    func expireTogetherNotice() {
        guard let room, room.state.notice != nil else {
            noticeShownAt = nil
            return
        }
        guard let shown = noticeShownAt else {
            noticeShownAt = Date()
            return
        }
        if Date().timeIntervalSince(shown) * 1000 >= Double(WatchTogetherWording.tvNoticeShownMs) {
            room.clearNotice()
            noticeShownAt = nil
        }
    }
}
