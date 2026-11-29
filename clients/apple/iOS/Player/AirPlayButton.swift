import AVKit
import SwiftUI
import TuvimaCore

/// Apple's own AirPlay button, which opens iOS's route picker.
struct AirPlayButton: UIViewRepresentable {
    var video = false
    /// True when the button lies invisibly over a row that draws its own label.
    var hidden = false
    var didClose: (() -> Void)? = nil

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.delegate = context.coordinator
        view.accessibilityLabel = PlayerWords.airPlay
        return view
    }

    func updateUIView(_ view: AVRoutePickerView, context: Context) {
        context.coordinator.didClose = didClose
        view.prioritizesVideoDevices = video
        view.tintColor = hidden ? .clear : UIColor(TuvimaTokens.textPrimary)
        view.activeTintColor = hidden ? .clear : UIColor(TuvimaTokens.accentPrimaryHover)
    }

    final class Coordinator: NSObject, AVRoutePickerViewDelegate {
        var didClose: (() -> Void)?
        func routePickerViewDidEndPresentingRoutes(_ routePickerView: AVRoutePickerView) { didClose?() }
    }
}

/// "Play on another device" on a title's page: opens iOS's AirPlay picker, then starts the title (after, so the player
/// does not cover the picker).
struct PlayElsewhereButton: View {
    let play: () -> Void

    var body: some View {
        Label(PlayerWords.playOnAnotherDevice, systemImage: "airplayvideo")
            .foregroundStyle(TuvimaTokens.accentPrimaryHover)
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
            .background(.quaternary, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
            .accessibilityHidden(true)
            .overlay { AirPlayButton(video: true, hidden: true, didClose: play) }
    }
}
