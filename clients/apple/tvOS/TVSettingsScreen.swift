import SwiftUI
import TuvimaCore

/// Settings for this Apple TV only (nothing here is sent to the Engine): "Match frame rate and resolution", off until turned on
/// (spec hdr-and-surround, D5). The player reads the choice each time a title starts.
struct TVSettingsScreen: View {
    @AppStorage(TVDisplayMatch.defaultsKey) private var matchFrameRate = false

    var body: some View {
        VStack(alignment: .leading, spacing: 24) {
            Text(TVWords.settings.uppercased()).font(.system(size: 56, weight: .bold))
            Text(TVWords.settingsLine).foregroundStyle(.secondary)
            Toggle(TVWords.matchFrameRate, isOn: $matchFrameRate)
                .frame(maxWidth: 1100)
            Text(TVWords.matchFrameRateLine).font(.caption).foregroundStyle(.secondary)
        }
        .padding(64)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
    }
}
