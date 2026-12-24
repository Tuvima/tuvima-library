import SwiftUI
import TuvimaCore

/// The song's lyrics. Synced lyrics follow playback and a selected line jumps to its moment; a hand scroll stops the
/// following and shows "Resume following"; unsynced lyrics are plain words.
struct LyricsPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock

    private enum Phase {
        case loading, none, failed
        case ready(Lyrics, source: String?)
    }

    @State private var phase = Phase.loading
    @State private var following = true
    @State private var attempt = 0
    @State private var canFind = false
    @State private var finding: FindAnotherRequest?
    /// The lyrics are being read again after Use this.
    @State private var updating = false

    var body: some View {
        Group {
            switch phase {
            case .loading: message(updating ? FindAnotherWording.updating : Lyrics.looking)
            case .none:
                VStack(spacing: TuvimaTokens.space3) {
                    Text(Lyrics.none)
                        .foregroundStyle(TuvimaTokens.textSecondaryColor)
                        .multilineTextAlignment(.center)
                    if canFind {
                        Button(FindAnotherWording.findLyricsEntry) { openFind() }
                            .buttonStyle(.bordered)
                            .frame(minHeight: TuvimaTokens.tapTarget)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            case .failed:
                VStack(spacing: TuvimaTokens.space3) {
                    Text(Lyrics.notLoaded)
                    Button("Try again") { attempt += 1 }.buttonStyle(.bordered)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            case .ready(let lyrics, let source): lines(lyrics, source: source)
            }
        }
        .navigationTitle(Lyrics.heading)
        .task(id: "\(playback.current?.assetID.uuidString ?? "")-\(attempt)") { await load() }
        // Asked from settings alone: with no lyrics source switched on, or for a download, the buttons stay hidden.
        .task(id: "\(playback.current?.assetID.uuidString ?? "")-\(playback.isDownload)") {
            canFind = false
            let answer = await playback.canFindAnother(.lyrics)
            if !Task.isCancelled { canFind = answer }
        }
        // A window belongs to the song it was opened for.
        .onChange(of: playback.current?.assetID) { _, _ in
            finding = nil
            updating = false
        }
        .sheet(item: $finding) { request in
            FindAnotherSheetView(itemName: request.itemName, model: request.model)
        }
    }

    private func message(_ words: String) -> some View {
        Text(words)
            .foregroundStyle(TuvimaTokens.textSecondaryColor)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func lines(_ lyrics: Lyrics, source: String?) -> some View {
        let current = lyrics.currentIndex(at: clock.position)
        return ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 0) {
                    Text(lyrics.chip)
                        .font(.caption.bold())
                        .foregroundStyle(TuvimaTokens.accentPrimaryHover)
                        .padding(.vertical, TuvimaTokens.space2)
                    ForEach(Array(lyrics.lines.enumerated()), id: \.offset) { index, line in
                        Button {
                            if let at = line.atSeconds {
                                playback.seek(to: at)
                                following = true
                            }
                        } label: {
                            Text(line.text.isEmpty ? "♪" : line.text)
                                .font(.custom("InterVariable", size: 22, relativeTo: .title3).weight(index == current ? .bold : .regular))
                                .foregroundStyle(!lyrics.synced || index == current
                                    ? TuvimaTokens.textPrimary : TuvimaTokens.textMuted)
                                .multilineTextAlignment(.leading)
                                .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget, alignment: .leading)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .allowsHitTesting(lyrics.synced)
                        .id(index)
                    }
                    if lyrics.synced {
                        Text(Lyrics.selectLine)
                            .font(.footnote)
                            .foregroundStyle(TuvimaTokens.textSecondaryColor)
                            .padding(.vertical, TuvimaTokens.space3)
                    }
                }
                .padding(.horizontal, TuvimaTokens.space4)
            }
            .simultaneousGesture(DragGesture(minimumDistance: 8).onChanged { _ in following = false })
            .onChange(of: current, initial: true) { _, index in
                if following, let index { withAnimation { proxy.scrollTo(index, anchor: .center) } }
            }
            .overlay(alignment: .bottom) {
                if lyrics.synced && !following {
                    Button(Lyrics.resumeFollowing) {
                        following = true
                        if let current { withAnimation { proxy.scrollTo(current, anchor: .center) } }
                    }
                    .buttonStyle(.borderedProminent)
                    .padding(.bottom, TuvimaTokens.space2)
                }
            }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            HStack(spacing: TuvimaTokens.space3) {
                Text(lyrics.footer(source: source))
                    .font(.footnote)
                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
                    .frame(maxWidth: .infinity)
                if canFind {
                    Button(FindAnotherWording.findAnotherEntry) { openFind() }
                        .font(.footnote.weight(.semibold))
                        .frame(minHeight: TuvimaTokens.tapTarget)
                }
            }
            .padding(.horizontal, TuvimaTokens.space4)
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget)
            .background(.bar)
        }
    }

    /// Lyrics play on behind the sheet; after Use this the panel reads them again at the song's own position.
    private func openFind() {
        guard let api = playback.api, let asset = playback.current?.assetID else { return }
        let model = FindAnotherModel(
            service: FindAnotherEngine(api: api, assetID: asset, kind: .lyrics),
            kind: .lyrics,
            onApplied: { _, _ in
                updating = true
                attempt += 1
            }
        )
        finding = FindAnotherRequest(assetID: asset, itemName: nil, model: model)
    }

    private func load() async {
        defer { if !Task.isCancelled { updating = false } }
        phase = .loading
        following = true
        if playback.isDownload, let asset = playback.current?.assetID {
            guard playback.offline?.playableLocalFile(assetID: asset) != nil,
                  let text = playback.offline?.record(for: asset)?.lyricsText else {
                phase = .none
                return
            }
            let lyrics = Lyrics.parse(text)
            phase = lyrics.lines.isEmpty ? .none : .ready(lyrics, source: nil)
            return
        }
        guard let asset = playback.current?.assetID, let api = playback.api else {
            phase = .failed
            return
        }
        do {
            guard let track = PlayerTextTrack.lyrics(in: try await api.textTracks(assetID: asset)) else {
                phase = .none
                return
            }
            let text = try await api.textFile(path: ClientRoutes.textTrackFile(assetID: asset, trackID: track.id))
            let lyrics = Lyrics.parse(text)
            phase = lyrics.lines.isEmpty ? .none : .ready(lyrics, source: track.provider)
        } catch {
            if isCancellation(error) { return }
            phase = .failed
        }
    }
}
