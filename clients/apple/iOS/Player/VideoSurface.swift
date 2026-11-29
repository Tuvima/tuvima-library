import AVKit
import SwiftUI
import UIKit

/// A view whose layer draws the player's picture.
final class PlayerLayerView: UIView {
    override static var layerClass: AnyClass { AVPlayerLayer.self }
    var playerLayer: AVPlayerLayer? { layer as? AVPlayerLayer }
}

/// The one picture surface of the video player and its Picture in Picture window. Kept by the playback coordinator, so
/// the floating window does not depend on a screen being rebuilt.
@MainActor
final class PictureInPictureSupport: NSObject, AVPictureInPictureControllerDelegate {
    let view = PlayerLayerView()
    private var controller: AVPictureInPictureController?
    private weak var playback: PlaybackCoordinator?
    /// True while the window is going away because the app asked, or because the person expanded it back.
    private var staying = false

    init(playback: PlaybackCoordinator) {
        self.playback = playback
        super.init()
        view.backgroundColor = .black
        view.playerLayer?.player = playback.player
        view.playerLayer?.videoGravity = .resizeAspect
        guard Self.isSupported, let layer = view.playerLayer else { return }
        controller = AVPictureInPictureController(playerLayer: layer)
        controller?.delegate = self
        // Going Home while a video plays floats it.
        controller?.canStartPictureInPictureAutomaticallyFromInline = true
    }

    static var isSupported: Bool { AVPictureInPictureController.isPictureInPictureSupported() }

    func start() { controller?.startPictureInPicture() }

    func stop() {
        guard controller?.isPictureInPictureActive == true else { return }
        staying = true
        controller?.stopPictureInPicture()
    }

    nonisolated func pictureInPictureControllerWillStartPictureInPicture(_ controller: AVPictureInPictureController) {
        MainActor.assumeIsolated {
            staying = false
            playback?.pictureInPictureActive = true
        }
    }

    nonisolated func pictureInPictureController(
        _ controller: AVPictureInPictureController, failedToStartPictureInPictureWithError error: Error
    ) {
        NSLog("Picture in picture did not start: %@", error.localizedDescription)
        MainActor.assumeIsolated { playback?.pictureInPictureActive = false }
    }

    nonisolated func pictureInPictureController(
        _ controller: AVPictureInPictureController,
        restoreUserInterfaceForPictureInPictureStopWithCompletionHandler completionHandler: @escaping (Bool) -> Void
    ) {
        MainActor.assumeIsolated { staying = true }
        // The video screen stays presented behind the window, so there is nothing to rebuild.
        completionHandler(true)
    }

    nonisolated func pictureInPictureControllerDidStopPictureInPicture(_ controller: AVPictureInPictureController) {
        MainActor.assumeIsolated {
            playback?.pictureInPictureActive = false
            // Closing the floating window while the app is away stops and clears the video, exactly like Close. In
            // the app, the video screen is still there behind it.
            if !staying && UIApplication.shared.applicationState == .background { playback?.stop() }
            staying = false
        }
    }
}

/// Shows the shared picture surface.
struct VideoSurface: UIViewRepresentable {
    let support: PictureInPictureSupport

    func makeUIView(context: Context) -> UIView {
        let host = UIView()
        host.backgroundColor = .black
        attach(to: host)
        return host
    }

    func updateUIView(_ host: UIView, context: Context) { attach(to: host) }

    private func attach(to host: UIView) {
        let view = support.view
        guard view.superview !== host else { return }
        view.frame = host.bounds
        view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        host.addSubview(view)
    }
}
