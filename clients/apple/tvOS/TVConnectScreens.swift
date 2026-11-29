import SwiftUI
import TuvimaCore
import UIKit

/// The address of the person's server, the photo choice and "Find my server on this network".
struct TVServerScreen: View {
    @EnvironmentObject private var model: TVAppModel
    @StateObject private var finder = ServerFinder()
    @State private var address = ""
    @State private var photos = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 32) {
                Text(TVWords.connectTitle).font(.system(size: 76, weight: .bold))
                Text(TVWords.connectHint)
                if model.localNetworkRefused {
                    Text(ConnectWords.refused).foregroundStyle(TuvimaTokens.accentCollection)
                    Button(ConnectWords.openSettings) {
                        if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) }
                    }
                }
                TextField(TVWords.addressPlaceholder, text: $address)
                    .textContentType(.URL)
                    .keyboardType(.URL)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
                    .accessibilityLabel(TVWords.addressField)
                    .frame(maxWidth: 1100)
                Toggle(TVWords.allowPhotos, isOn: $photos).frame(maxWidth: 1100)
                HStack(spacing: 24) {
                    Button(ConnectWords.connect) { connect(address) }
                    Button(ConnectWords.find) { finder.start() }
                }
                found
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 96)
            .padding(.vertical, 72)
        }
        .onAppear {
            photos = model.photosOptIn
            if address.isEmpty { address = model.savedServer ?? "" }
        }
        .onDisappear { finder.stop() }
    }

    @ViewBuilder
    private var found: some View {
        switch finder.state {
        case .idle: EmptyView()
        case .searching: Text(ConnectWords.searching)
        case .nothingFound: Text(ConnectWords.nothingFound)
        case .failed: Text(ConnectWords.searchFailed)
        case .refused: Text(ConnectWords.refused)
        case .found(let servers):
            Text(ConnectWords.chooseServer).font(.headline)
            ForEach(servers) { server in
                Button("\(server.name) · \(server.address)") { connect(server.address) }
            }
        }
    }

    private func connect(_ value: String) {
        let clean = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty else { return }
        finder.stop()
        model.connect(clean, photos: photos)
    }
}

struct TVLoadingScreen: View {
    let message: String
    /// Set while connecting: a way out from an address that never answers.
    var chooseAddress: (() -> Void)? = nil

    var body: some View {
        VStack(spacing: 32) {
            ProgressView()
            Text(message)
            if let chooseAddress { Button(TVWords.anotherAddress, action: chooseAddress) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

struct TVPairingScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let session: PairingSession

    var body: some View {
        VStack(alignment: .leading, spacing: 32) {
            Text(TVWords.pairTitle).font(.system(size: 66, weight: .bold))
            Text(TVWords.pairOpen)
            Text(session.verificationURI).font(.title2).foregroundStyle(TuvimaTokens.accentPrimaryHover)
            Text(session.userCode).font(.system(size: 112, weight: .bold, design: .monospaced))
            Text(TVWords.pairWaiting)
            Button(TVWords.anotherAddress) { model.chooseAddress() }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .padding(96)
    }
}

/// "Library needs attention". Back is the remote's Back button.
struct TVErrorScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let message: String
    /// Set for a page that did not load: Try again instead of connecting again.
    var retry: (() -> Void)? = nil

    var body: some View {
        VStack(alignment: .leading, spacing: 32) {
            Text(TVWords.errorTitle).font(.system(size: 56, weight: .bold))
            Text(message)
            if let retry {
                Button(TVWords.tryAgain, action: retry)
            } else {
                Button(TVWords.connectAgain) { model.connectAgain() }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .padding(96)
    }
}
