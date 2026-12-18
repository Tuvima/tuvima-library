import SwiftUI
import TuvimaCore
import UIKit

/// The first screen: connect to a server and pair, then hand over to the app shell.
struct ContentView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.scenePhase) private var scenePhase
    @StateObject private var model = ConnectionModel()

    var body: some View {
        Group {
            switch model.phase {
            case .server:
                ServerSetupView(model: model)
            case .loading(let message):
                ConnectScreen {
                    ProgressView(message)
                    ConnectSecondaryButton(title: "Cancel") { model.cancelPairing() }
                }
            case .pairing(let pairing):
                PairingView(pairing: pairing) { model.cancelPairing() }
            case .ready:
                ShellView()
            case .error(let message):
                ConnectScreen {
                    Image(systemName: "exclamationmark.triangle")
                        .font(.largeTitle)
                        .foregroundStyle(TuvimaTokens.textMuted)
                        .accessibilityHidden(true)
                    Text(message).multilineTextAlignment(.center)
                    ConnectMainButton(title: ConnectWords.tryAnotherServer) { model.cancelPairing() }
                }
            }
        }
        .task { model.start(environment: environment) }
        .onChange(of: environment.api == nil) { _, isSignedOut in
            if isSignedOut { model.cancelPairing() }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { model.retryIfRefused(environment: environment) }
        }
    }
}

/// The server address, "Find my server on this network", and the one opt-in for photos and videos (mock screen 3).
struct ServerSetupView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.openURL) private var openURL
    @ObservedObject var model: ConnectionModel
    @StateObject private var finder = ServerFinder()
    @State private var server = ""
    @AppStorage(PairingSettings.photosKey) private var allowPhotos = false
    @AppStorage(PairingSettings.backupKey) private var allowUploads = false

    private var isRefused: Bool { model.localNetworkRefused || finder.state == .refused }

    var body: some View {
        ConnectScreen {
            Text(ConnectWords.title).font(.title2.bold()).accessibilityAddTraits(.isHeader)
            Text(ConnectWords.subtitle).foregroundStyle(TuvimaTokens.textSecondaryColor)
            TextField(ConnectWords.addressField, text: $server)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .keyboardType(.URL)
                .textContentType(.URL)
                .submitLabel(.go)
                .onSubmit(connect)
                .font(.system(size: TuvimaTokens.textField))
                .padding(.horizontal, TuvimaTokens.space3)
                .frame(minHeight: TuvimaTokens.controlHeight)
                .background(TuvimaTokens.bgSurface, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
            ConnectMainButton(title: ConnectWords.connect, action: connect)
                .disabled(trimmed.isEmpty)
            ConnectSecondaryButton(title: ConnectWords.find) { finder.start() }
            if isRefused {
                refusal
            } else {
                search
            }
            VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
                Toggle("Allow access to my photos and videos", isOn: $allowPhotos)
                    .frame(minHeight: TuvimaTokens.tapTarget)
                Text("Browse your own photos and videos, view and download originals, and your galleries, including galleries shared with you. You still approve this on the server's pairing screen, and it is off unless you turn it on here.")
                    .font(.footnote)
                    .foregroundStyle(TuvimaTokens.textMuted)
                if allowPhotos {
                    Toggle("Allow photo uploads", isOn: $allowUploads)
                        .frame(minHeight: TuvimaTokens.tapTarget)
                    Text("Backup stays off until you choose a destination and enable it on this phone.")
                        .font(.footnote)
                        .foregroundStyle(TuvimaTokens.textMuted)
                }
            }
            .padding(.top, TuvimaTokens.space4)
        }
        .onAppear { if server.isEmpty { server = environment.serverAddress } }
        .onDisappear { finder.stop() }
        .onChange(of: scenePhase) { _, phase in
            // Perhaps back from Settings, or from iOS's question: look again.
            if phase == .active && finder.state == .refused { finder.start() }
        }
    }

    private var trimmed: String { server.trimmingCharacters(in: .whitespaces) }

    private func connect() {
        guard !trimmed.isEmpty else { return }
        finder.stop()
        model.connect(trimmed, environment: environment)
    }

    private var refusal: some View {
        VStack(spacing: TuvimaTokens.space3) {
            Text(ConnectWords.refused).multilineTextAlignment(.center)
            ConnectSecondaryButton(title: ConnectWords.openSettings) {
                if let url = URL(string: UIApplication.openSettingsURLString) { openURL(url) }
            }
        }
        .padding(.top, TuvimaTokens.space2)
    }

    @ViewBuilder
    private var search: some View {
        switch finder.state {
        case .idle, .refused:
            EmptyView()
        case .searching:
            ProgressView(ConnectWords.searching)
        case .nothingFound:
            note(ConnectWords.nothingFound)
        case .failed:
            note(ConnectWords.searchFailed)
        case .found(let servers):
            VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
                Text(ConnectWords.chooseServer).font(.headline).accessibilityAddTraits(.isHeader)
                ForEach(servers) { found in
                    Button {
                        server = found.address
                        connect()
                    } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(found.host).foregroundStyle(TuvimaTokens.textPrimary)
                            Text(found.address).font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor)
                        }
                        .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget, alignment: .leading)
                        .padding(TuvimaTokens.space3)
                        .background(TuvimaTokens.bgSurface, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
                    }
                    .buttonStyle(.plain)
                }
            }
        }
    }

    private func note(_ words: String) -> some View {
        Text(words)
            .multilineTextAlignment(.center)
            .foregroundStyle(TuvimaTokens.textSecondaryColor)
    }
}

struct PairingView: View {
    let pairing: PairingSession
    let cancel: () -> Void

    var body: some View {
        ConnectScreen {
            Text("Pair this device").font(.largeTitle.bold()).accessibilityAddTraits(.isHeader)
            Text(pairing.verificationURI)
                .foregroundStyle(TuvimaTokens.textSecondaryColor)
                .multilineTextAlignment(.center)
                .textSelection(.enabled)
            Text(pairing.userCode)
                .font(.system(size: 44, weight: .bold, design: .monospaced))
                .minimumScaleFactor(0.5)
                .lineLimit(1)
            ProgressView("Waiting for approval…")
            ConnectSecondaryButton(title: "Cancel", action: cancel)
        }
    }
}

/// The dark, centred column the connect, pairing and error screens share. It scrolls when the keyboard or large text
/// leaves too little room.
private struct ConnectScreen<Content: View>: View {
    @ViewBuilder let content: () -> Content

    var body: some View {
        GeometryReader { proxy in
            ScrollView {
                VStack(spacing: TuvimaTokens.space4, content: content)
                    .frame(maxWidth: 420)
                    .padding(TuvimaTokens.space5)
                    .frame(maxWidth: .infinity, minHeight: proxy.size.height)
            }
            .scrollDismissesKeyboard(.interactively)
        }
        .foregroundStyle(TuvimaTokens.textPrimary)
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
    }
}

private struct ConnectMainButton: View {
    let title: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title).fontWeight(.semibold).frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
        }
        .buttonStyle(.borderedProminent)
        .tint(TuvimaTokens.accentPrimary)
    }
}

private struct ConnectSecondaryButton: View {
    let title: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(TuvimaTokens.textPrimary)
                .frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
                .background(TuvimaTokens.bgSurfaceHover, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
        }
        .buttonStyle(.plain)
    }
}
