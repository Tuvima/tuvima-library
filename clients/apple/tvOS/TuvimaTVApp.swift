import SwiftUI
import TuvimaCore

/// The Apple TV app. It has the Android TV app's screens (connect, pair, Home and its lanes, search, details,
/// Collections, Universe, photos, the player) over the Dashboard's `/api/v1` only.
@main
struct TuvimaTVApp: App {
    @StateObject private var model = TVAppModel()

    var body: some Scene {
        WindowGroup {
            TVRootView()
                .environmentObject(model)
                .preferredColorScheme(.dark)
                .tint(TuvimaTokens.accentPrimary)
        }
    }
}

struct TVRootView: View {
    @EnvironmentObject private var model: TVAppModel
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        ZStack {
            TuvimaTokens.bgRoot.ignoresSafeArea()
            switch model.phase {
            case .server: TVServerScreen()
            case .loading(let message): TVLoadingScreen(message: message) { model.chooseAddress() }
            case .pairing(let session): TVPairingScreen(session: session)
            case .ready:
                // The pages stay (so the person comes back where they were) but can take nothing from the remote while
                // the player covers them.
                TVBrowseRoot()
                    .disabled(model.player != nil)
                    .opacity(model.player == nil ? 1 : 0)
            case .error(let message): TVErrorScreen(message: message)
            }
            // An invitation is looked for only where the person is browsing, not over the player or the connect pages.
            if case .ready = model.phase, model.player == nil, let room = model.together {
                TVTogetherHost(room: room)
            }
            if let player = model.player {
                TVPlayerScreen(player: player)
                    .id(ObjectIdentifier(player))
            }
        }
        .task { model.start() }
        .onChange(of: scenePhase) { _, next in
            if next == .active {
                model.retryIfRefused()
                model.player?.foregrounded()
            } else if next == .background {
                model.player?.backgrounded()
            }
        }
    }
}
