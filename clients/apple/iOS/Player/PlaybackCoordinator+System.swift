import AVFoundation
import MediaPlayer
import TuvimaCore
import UIKit

// The system's side of playback: the audio session, the lock-screen and Control Center card, the remote commands of
// headsets, cars and keyboards, interruptions and leaving the app.

extension PlaybackCoordinator {
    // MARK: Audio session

    func activateAudioSession(for kind: PlaybackKind) throws {
        let session = AVAudioSession.sharedInstance()
        let mode: AVAudioSession.Mode = kind.isVideo ? .moviePlayback : kind == .audiobook ? .spokenAudio : .default
        // Long-form audio lets AirPlay speakers play it the way they play music.
        try session.setCategory(.playback, mode: mode, policy: kind.isVideo ? .default : .longFormAudio)
        try session.setActive(true)
    }

    func deactivateAudioSession() {
        // Fails while the system is still draining audio; the session then ends with the app and nothing depends on it.
        do { try AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation) } catch {
            NSLog("Audio session could not be released: %@", error.localizedDescription)
        }
    }

    func observeSystem() {
        let center = NotificationCenter.default
        _ = center.addObserver(forName: AVAudioSession.interruptionNotification, object: nil, queue: .main) { [weak self] note in
            let type = (note.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt).flatMap(AVAudioSession.InterruptionType.init)
            let options = AVAudioSession.InterruptionOptions(
                rawValue: note.userInfo?[AVAudioSessionInterruptionOptionKey] as? UInt ?? 0
            )
            MainActor.assumeIsolated { self?.interrupted(type, options: options) }
        }
        _ = center.addObserver(forName: UIApplication.didEnterBackgroundNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.enteredBackground() }
        }
    }

    private func interrupted(_ type: AVAudioSession.InterruptionType?, options: AVAudioSession.InterruptionOptions) {
        switch type {
        case .began:
            // The player may have paused itself before this notice arrives.
            interruptedWhilePlaying = isPlaying || Date().timeIntervalSince(pausedBySystemAt) < 1
            if isPlaying { pause() }
        case .ended:
            if interruptedWhilePlaying && options.contains(.shouldResume) && canPlayFromRemote { resume() }
            interruptedWhilePlaying = false
        default:
            break
        }
    }

    /// Video never plays in the background, unless it floats in Picture in Picture or plays on another device.
    private func enteredBackground() {
        guard current?.kind.isVideo == true else { return }
        let wanted = generation
        Task { [weak self] in
            // Picture in Picture that starts by itself takes a moment to say so.
            try? await Task.sleep(for: .milliseconds(600))
            guard let self, wanted == self.generation, UIApplication.shared.applicationState == .background,
                  !self.pictureInPictureActive, !self.player.isExternalPlaybackActive else { return }
            self.pause()
        }
    }

    /// A paused video is never started from the lock screen or a headset while its picture is nowhere to be seen.
    private var canPlayFromRemote: Bool {
        guard current?.kind.isVideo == true else { return true }
        return pictureInPictureActive || player.isExternalPlaybackActive
            || (screen == .video && UIApplication.shared.applicationState == .active)
    }

    // MARK: Remote commands

    func configureRemoteCommands() {
        let center = MPRemoteCommandCenter.shared()
        handle(center.playCommand) { playback, _ in
            guard playback.canPlayFromRemote else { return false }
            playback.resume()
            return true
        }
        handle(center.pauseCommand) { playback, _ in
            playback.pause()
            return true
        }
        handle(center.togglePlayPauseCommand) { playback, _ in
            if !playback.isPlaying && !playback.canPlayFromRemote { return false }
            playback.togglePlay()
            return true
        }
        handle(center.previousTrackCommand) { playback, _ in
            playback.previous()
            return true
        }
        handle(center.nextTrackCommand) { playback, _ in
            playback.next()
            return true
        }
        handle(center.skipBackwardCommand) { playback, _ in
            playback.skipBack()
            return true
        }
        handle(center.skipForwardCommand) { playback, _ in
            playback.skipForward()
            return true
        }
        handle(center.changePlaybackPositionCommand) { playback, event in
            guard let event = event as? MPChangePlaybackPositionCommandEvent else { return false }
            playback.seek(to: event.positionTime)
            return true
        }
        applyCommands(card: .hidden, canPrevious: false, canNext: false)
    }

    private func handle(
        _ command: MPRemoteCommand,
        _ action: @escaping @MainActor (PlaybackCoordinator, MPRemoteCommandEvent) -> Bool
    ) {
        command.addTarget { [weak self] event in
            let run: @MainActor () -> MPRemoteCommandHandlerStatus = {
                guard let self, self.current != nil else { return .noActionableNowPlayingItem }
                return action(self, event) ? .success : .commandFailed
            }
            // The answer is wanted at once, and the player lives on the main thread.
            if Thread.isMainThread { return MainActor.assumeIsolated(run) }
            return DispatchQueue.main.sync { MainActor.assumeIsolated(run) }
        }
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

    // MARK: The card

    /// The card of what is loaded now.
    var lockScreenCard: LockScreenCard {
        guard let current, kindIsKnown else { return .hidden }
        // Until the Engine has said whether this is a Vault item, a streamed title shows nothing. A finished download
        // is shown at once: it must have a card with no connection.
        if manifest == nil && offline?.record(for: current.assetID)?.isComplete != true { return .hidden }
        // A finished video with nothing after it leaves no card behind.
        if ended && current.kind.isVideo && nextVideo == nil { return .hidden }
        return LockScreen.card(
            current,
            chapter: current.kind == .audiobook ? Chapters.name(chapters, at: clock.position) : nil,
            hasNext: current.kind.isVideo && nextVideo != nil,
            hasChapters: !chapters.isEmpty,
            isVault: manifest?.isVault == true
        )
    }

    func updateNowPlaying() {
        let card = lockScreenCard
        applyCommands(card: card, canPrevious: canPrevious, canNext: canNext)
        guard card.visible, let current else {
            MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
            return
        }
        let position = player.currentItem == nil ? 0 : player.currentTime().seconds
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: card.title ?? "",
            MPNowPlayingInfoPropertyElapsedPlaybackTime: position.isFinite ? position : 0,
            MPNowPlayingInfoPropertyPlaybackRate: isPlaying ? speed : 0,
            MPNowPlayingInfoPropertyDefaultPlaybackRate: speed,
            MPNowPlayingInfoPropertyMediaType: current.kind.isVideo
                ? MPNowPlayingInfoMediaType.video.rawValue : MPNowPlayingInfoMediaType.audio.rawValue,
        ]
        if let line = card.line2 { info[MPMediaItemPropertyArtist] = line }
        if let duration = clock.duration, duration > 0 { info[MPMediaItemPropertyPlaybackDuration] = duration }
        if let held = nowPlayingArtwork, held.asset == current.assetID {
            info[MPMediaItemPropertyArtwork] = Self.artwork(held.image)
        }
        MPNowPlayingInfoCenter.default().nowPlayingInfo = info
    }

    func clearNowPlaying() {
        applyCommands(card: .hidden, canPrevious: false, canNext: false)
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
