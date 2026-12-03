import AVFoundation
import AVKit
import TuvimaCore
import UIKit

// "Match frame rate and resolution" (spec hdr-and-surround, D5). Off until the person turns it on in Settings. When it is on, a
// film or show asks the Apple TV to match its frame rate (the Engine's playback facts) and its picture format; tvOS chooses the
// mode and the size, the system's own Match Content settings still apply, and a television that cannot switch ignores the request.
// What is asked for is decided by `TVDisplayMatch` (unit-tested); whether a particular television switches cleanly is checked on a
// real Apple TV.

extension TVPlayerController {
    /// Asks the screen for this title's frame rate, or lets it go back to the system's choice when the setting is off or the title
    /// is not a picture.
    func matchDisplay(item: AVPlayerItem, answer: PlayerManifest) async {
        let enabled = UserDefaults.standard.bool(forKey: TVDisplayMatch.defaultsKey)
        guard let rate = TVDisplayMatch.requestedRate(enabled: enabled, isVideo: kind.isVideo, frameRate: answer.technical?.frameRate) else {
            clearDisplayMatch()
            return
        }
        guard let manager = Self.displayManager else { return }
        do {
            // The picture's own format (its colour range as well as its size) comes from the stream's video track.
            let tracks = try await item.asset.loadTracks(withMediaType: .video)
            guard let track = tracks.first, let format = try await track.load(.formatDescriptions).first else {
                clearDisplayMatch()
                return
            }
            manager.preferredDisplayCriteria = AVDisplayCriteria(refreshRate: rate, formatDescription: format)
        } catch {
            NSLog("The screen could not be matched to the title: %@", error.localizedDescription)
            clearDisplayMatch()
        }
    }

    /// Puts the screen back to the system's own choice, so a film's 24 Hz does not stay on after the player closes.
    func clearDisplayMatch() {
        Self.displayManager?.preferredDisplayCriteria = nil
    }

    private static var displayManager: AVDisplayManager? {
        UIApplication.shared.connectedScenes
            .compactMap { $0 as? UIWindowScene }
            .flatMap(\.windows)
            .first { $0.isKeyWindow }?
            .avDisplayManager
    }
}
