import Combine
import SwiftUI
import UIKit

/// Shows the full-screen player over whatever is on screen (a page, Search, another sheet) and takes it away again,
/// following `PlaybackCoordinator.screen`. The screens underneath need no part in it.
@MainActor
final class PlayerPresenter {
    private weak var playback: PlaybackCoordinator?
    private weak var shown: UIViewController?
    private var observer: AnyCancellable?
    private var busy = false

    init(playback: PlaybackCoordinator) {
        self.playback = playback
        observer = playback.$screen
            .removeDuplicates()
            // The value is published before it is stored; look again once it is.
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.update() } }
    }

    private func update() {
        guard let playback, !busy else { return }
        if playback.screen == nil {
            guard let shown, let presenting = shown.presentingViewController else { return }
            busy = true
            presenting.dismiss(animated: true) { [weak self] in self?.settled() }
        } else {
            // Already up: its content follows the coordinator by itself.
            guard shown?.presentingViewController == nil else { return }
            guard let top = topController() else { return }
            if top.isBeingDismissed || top.isBeingPresented || top is UIAlertController {
                return retry()
            }
            let environment = AppEnvironment.shared
            let root = PlayerRoot()
                .environmentObject(environment)
                .environmentObject(playback)
                .environmentObject(playback.clock)
                .preferredColorScheme(.dark)
                .tint(TuvimaTokens.accentPrimaryHover)
            let host = UIHostingController(rootView: root)
            // Now playing shows the app behind it as it is swiped down; the video covers it, so it can turn on its own.
            host.modalPresentationStyle = playback.screen == .video ? .fullScreen : .overFullScreen
            host.modalPresentationCapturesStatusBarAppearance = true
            host.view.backgroundColor = .clear
            shown = host
            busy = true
            top.present(host, animated: true) { [weak self] in self?.settled() }
        }
    }

    private func settled() {
        busy = false
        update()
    }

    private func retry() {
        Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            self?.update()
        }
    }

    private func topController() -> UIViewController? {
        let scene = UIApplication.shared.connectedScenes
            .compactMap { $0 as? UIWindowScene }
            .first { $0.activationState != .unattached }
        var top = (scene?.windows.first { $0.isKeyWindow } ?? scene?.windows.first)?.rootViewController
        while let next = top?.presentedViewController, !next.isBeingDismissed { top = next }
        return top
    }
}

/// Whichever player the coordinator asks for.
private struct PlayerRoot: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var last: PlayerScreen = .nowPlaying

    var body: some View {
        Group {
            switch playback.screen ?? last {
            case .nowPlaying: NowPlayingView()
            case .video: VideoPlayerView()
            }
        }
        .onChange(of: playback.screen, initial: true) { _, screen in
            if let screen { last = screen }
        }
    }
}
