import Foundation
import TuvimaCore

// Find another from the players: whether the entry rows show, opening a window, and putting the new subtitles on at the
// same position after Use this.

extension PlaybackCoordinator {
    /// Whether the entry row shows for the item in play: the sources check says Ready and it is not a download. Any
    /// failed answer keeps it hidden.
    func canFindAnother(_ kind: TextTrackKind) async -> Bool {
        guard let api, let asset = current?.assetID, !isDownload else { return false }
        let sources = try? await api.textTrackSources(assetID: asset, kind: kind)
        return FindAnotherSheetRules.entryVisible(sources, playingDownloadedCopy: isDownload)
    }

    func findSubtitlesRequest() -> FindAnotherRequest? {
        guard let api, let item = current else { return nil }
        let preferred = preferences?.subtitleLanguage
        let model = FindAnotherModel(
            service: FindAnotherEngine(api: api, assetID: item.assetID, kind: .subtitles),
            kind: .subtitles,
            language: FindAnotherLanguages.initial(preferred: preferred),
            languageChoices: FindAnotherLanguages.choices(
                preferred: preferred,
                others: [preferences?.audioLanguage] + subtitleTracks.map(\.language)
            ),
            isEpisode: item.showID != nil,
            onApplied: { [weak self] result, language in
                guard let self else { return }
                Task { await self.reloadSubtitles(assetID: item.assetID, trackID: result.trackId, language: language) }
            }
        )
        return FindAnotherRequest(assetID: item.assetID, itemName: item.showTitle ?? item.title, model: model)
    }

    /// Reads the Engine's subtitle files again and switches the new one on. The video itself is not reloaded (the app
    /// draws subtitles over it), so the position stays where it was.
    func reloadSubtitles(assetID: UUID, trackID: UUID?, language: String?) async {
        guard let api else { return }
        let wanted = generation
        var answer: PlayerManifest?
        for _ in 0..<24 {
            answer = try? await api.playerManifest(assetID: assetID)
            guard wanted == generation, current?.assetID == assetID else { return }
            if answer?.subtitlesPreparing != true { break }
            try? await Task.sleep(for: .seconds(5))
        }
        guard wanted == generation, current?.assetID == assetID, let tracks = answer?.subtitleTracks else { return }
        manifest = answer
        // The old rows' numbers mean nothing in the new list.
        selectedSubtitle = nil
        cues = []
        clock.subtitleText = nil
        subtitleTracks = tracks
        // With nothing that can be shown, the person's remembered choice is left alone (not turned to Off).
        if let chosen = FindAnotherSheetRules.chosenSubtitle(
            tracks, trackID: trackID, language: language ?? preferences?.subtitleLanguage
        ) {
            selectSubtitle(chosen)
        }
    }
}
