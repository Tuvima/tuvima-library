import MediaPlayer
import TuvimaCore
import UIKit

// The system's side of playback: the Now playing card and the remote commands of the Siri Remote, other television
// remotes, headphones and phones (player controls contract, "Lock screen and system controls").

extension TVPlayerController {
    func configureRemoteCommands() {
        let center = MPRemoteCommandCenter.shared()
        handle(center.playCommand) { player, _ in player.press(.play) }
        handle(center.pauseCommand) { player, _ in player.press(.pause) }
        handle(center.togglePlayPauseCommand) { player, _ in
            // The Siri Remote's button also arrives as a press; it acts once.
            guard player.debounce.accept(source: "command", at: ProcessInfo.processInfo.systemUptime) else { return }
            player.togglePlay()
            player.showOverlay()
        }
        handle(center.previousTrackCommand) { player, _ in player.previous() }
        handle(center.nextTrackCommand) { player, _ in player.next() }
        // Rewind and Fast-forward are the Skip back and Skip forward actions.
        handle(center.skipBackwardCommand) { player, _ in player.press(.rewind) }
        handle(center.skipForwardCommand) { player, _ in player.press(.fastForward) }
        handle(center.changePlaybackPositionCommand) { player, event in
            if let event = event as? MPChangePlaybackPositionCommandEvent { player.seek(to: event.positionTime) }
        }
        applyCommands(card: .hidden, canPrevious: false, canNext: false)
    }

    private func handle(
        _ command: MPRemoteCommand,
        _ action: @escaping @MainActor (TVPlayerController, MPRemoteCommandEvent) -> Void
    ) {
        let token = command.addTarget { [weak self] event in
            let run: @MainActor () -> MPRemoteCommandHandlerStatus = {
                // Nothing acts behind the Find another window.
                guard let self, self.manifest != nil, self.find == nil else { return .noActionableNowPlayingItem }
                action(self, event)
                return .success
            }
            // The answer is wanted at once, and the player lives on the main thread.
            if Thread.isMainThread { return MainActor.assumeIsolated(run) }
            return DispatchQueue.main.sync { MainActor.assumeIsolated(run) }
        }
        commandTokens.append((command, token))
    }

    private func applyCommands(card: LockScreenCard, canPrevious: Bool, canNext: Bool) {
        let center = MPRemoteCommandCenter.shared()
        func on(_ action: LockAction) -> Bool {
            LockScreen.enabled(action, card: card, canPrevious: canPrevious, canNext: canNext)
        }
        center.playCommand.isEnabled = on(.play)
        center.pauseCommand.isEnabled = on(.pause)
        center.togglePlayPauseCommand.isEnabled = on(.play)
        center.previousTrackCommand.isEnabled = on(.previoustrack)
        center.nextTrackCommand.isEnabled = on(.nexttrack)
        center.skipBackwardCommand.preferredIntervals = [NSNumber(value: skip.back)]
        center.skipForwardCommand.preferredIntervals = [NSNumber(value: skip.forward)]
        center.skipBackwardCommand.isEnabled = on(.seekbackward)
        center.skipForwardCommand.isEnabled = on(.seekforward)
        center.changePlaybackPositionCommand.isEnabled = on(.seekto)
    }

    /// The card of what is loaded now. A Vault item shows nothing.
    private var card: LockScreenCard {
        guard let manifest, problem == nil else { return .hidden }
        return LockScreen.card(
            entry,
            chapter: kind == .audiobook ? Chapters.name(chapters, at: position) : nil,
            hasNext: nextEpisode != nil,
            hasChapters: !chapters.isEmpty,
            isVault: manifest.isVault == true
        )
    }

    private var cardCanPrevious: Bool {
        kind.isVideo ? previousEpisode != nil
            : TransportRules.canPrevious(kind: kind, position: position, hasPreviousItem: false, chapters: chapters)
    }

    private var cardCanNext: Bool {
        kind.isVideo ? nextEpisode != nil
            : TransportRules.canNext(kind: kind, position: position, hasNextItem: false, chapters: chapters)
    }

    /// The system moves the time along by itself; the card is written again when something on it changed, and each
    /// second so position and speed stay right.
    func updateNowPlayingIfCardChanged() {
        let now = card
        let facts = [
            now.title ?? "", now.line2 ?? "", now.actions.map(\.rawValue).joined(), "\(Int(position))",
            "\(wantsPlay)", "\(speed)", "\(Int(duration ?? 0))", "\(cardCanPrevious)", "\(cardCanNext)",
            "\(skip.back)-\(skip.forward)",
        ]
        guard facts != lastCard else { return }
        lastCard = facts
        updateNowPlaying()
    }

    func updateNowPlaying() {
        let now = card
        applyCommands(card: now, canPrevious: cardCanPrevious, canNext: cardCanNext)
        guard now.visible else {
            MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
            return
        }
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: now.title ?? "",
            MPNowPlayingInfoPropertyElapsedPlaybackTime: position,
            MPNowPlayingInfoPropertyPlaybackRate: wantsPlay ? speed : 0,
            MPNowPlayingInfoPropertyDefaultPlaybackRate: speed,
            MPNowPlayingInfoPropertyMediaType: kind.isVideo
                ? MPNowPlayingInfoMediaType.video.rawValue : MPNowPlayingInfoMediaType.audio.rawValue,
        ]
        if let line = now.line2 { info[MPMediaItemPropertyArtist] = line }
        if let duration, duration > 0 { info[MPMediaItemPropertyPlaybackDuration] = duration }
        if let held = cardArtwork, held.asset == assetID { info[MPMediaItemPropertyArtwork] = Self.artwork(held.image) }
        MPNowPlayingInfoCenter.default().nowPlayingInfo = info
    }

    func clearRemoteCommands() {
        applyCommands(card: .hidden, canPrevious: false, canNext: false)
        for (command, token) in commandTokens { command.removeTarget(token) }
        commandTokens = []
        MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
    }

    /// The cover or still at the size the system asks for, at most 1024 pixels on its longer side. Built outside the
    /// main actor because the system draws it on its own queue.
    nonisolated private static func artwork(_ image: UIImage) -> MPMediaItemArtwork {
        let largest = CGFloat(LockScreenCard.artworkSizes.max() ?? 1024)
        let side = max(image.size.width, image.size.height)
        let fit = side > largest ? largest / side : 1
        let bounds = CGSize(width: image.size.width * fit, height: image.size.height * fit)
        return MPMediaItemArtwork(boundsSize: bounds) { wanted in
            guard wanted.width > 0, wanted.width < image.size.width else { return image }
            let height = wanted.width * image.size.height / max(image.size.width, 1)
            return UIGraphicsImageRenderer(size: CGSize(width: wanted.width, height: height)).image { _ in
                image.draw(in: CGRect(x: 0, y: 0, width: wanted.width, height: height))
            }
        }
    }
}
