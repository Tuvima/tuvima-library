import SwiftUI
import TuvimaCore

/// The Home hero card: one fixed card at the top of Home that the person swipes or steps with the dots. Each slide has
/// its title, one line of facts, a progress line while started, one full-width button and the My List plus.
struct HomeHeroCard: View {
    let slides: [HeroSlide]
    let openMusic: () -> Void
    @State private var selection = 0
    @ScaledMetric private var height: CGFloat = 300

    var body: some View {
        VStack(spacing: 0) {
            TabView(selection: $selection) {
                ForEach(Array(slides.enumerated()), id: \.element.id) { index, slide in
                    HeroSlideView(slide: slide, openMusic: openMusic).tag(index)
                }
            }
            .tabViewStyle(.page(indexDisplayMode: .never))
            .frame(height: height)
            if slides.count > 1 {
                HStack(spacing: 0) {
                    ForEach(Array(slides.enumerated()), id: \.element.id) { index, slide in
                        Button {
                            withAnimation { selection = index }
                        } label: {
                            Circle()
                                .fill(index == selection ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textMuted)
                                .frame(width: index == selection ? 10 : 8, height: index == selection ? 10 : 8)
                                .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel(HomeHeroLogic.dotLabel(index, count: slides.count, title: slide.card.title))
                        .accessibilityAddTraits(index == selection ? .isSelected : [])
                    }
                }
            }
        }
        .onChange(of: slides.map(\.id)) { _, _ in selection = 0 }
    }
}

private struct HeroSlideView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    let slide: HeroSlide
    let openMusic: () -> Void

    private var card: DisplayCard { slide.card }

    var body: some View {
        let primary = HomeHeroLogic.primary(slide)
        ZStack(alignment: .bottomLeading) {
            // The "Recently added music" slide stands for all the new music, so it opens the music library.
            if slide.isCollage {
                Button(action: openMusic) { picture }
                    .buttonStyle(.plain)
                    .accessibilityLabel(HomeHeroLogic.openMusic)
            } else {
                NavigationLink(value: DetailRoute(card: card)) { picture }
                    .buttonStyle(.plain)
                    .accessibilityLabel("\(HomeHeroLogic.openDetails): \(card.title)")
            }
            VStack(alignment: .leading, spacing: 4) {
                words.allowsHitTesting(false)
                button(primary)
            }
            .padding(TuvimaTokens.space4)
        }
        .overlay(alignment: .topTrailing) {
            // The collage is not one saveable title, so it carries no plus.
            if !slide.isCollage {
                SavedToggle(store: environment.saved, key: SavedLogic.key(for: card, saved: environment.saved.titles))
            }
        }
        .background(TuvimaTokens.bgSurface)
        .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
    }

    private var picture: some View {
        Group {
            if slide.isCollage {
                collage
            } else {
                ArtworkImage(path: card.artwork?.backgroundLargeUrl ?? card.artwork?.backgroundUrl ?? card.artworkPath)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .clipped()
        // A dark fade from the middle down keeps the words readable over any picture.
        .overlay(LinearGradient(colors: [.clear, .black.opacity(0.88)], startPoint: .center, endPoint: .bottom))
        .overlay(Color.black.opacity(0.15))
        .contentShape(Rectangle())
    }

    /// The newest covers as a two by two block (fewer when the Engine sent fewer).
    private var collage: some View {
        let covers = Array(slide.collageUrls.prefix(4))
        return VStack(spacing: 0) {
            ForEach(Array(stride(from: 0, to: covers.count, by: 2)), id: \.self) { row in
                HStack(spacing: 0) {
                    ForEach(covers[row..<min(row + 2, covers.count)], id: \.self) { path in
                        Color.clear.overlay(ArtworkImage(path: path)).clipped()
                    }
                }
            }
        }
    }

    private var words: some View {
        VStack(alignment: .leading, spacing: 4) {
            if let eyebrow = slide.eyebrow, !eyebrow.isEmpty {
                Text(eyebrow).font(.caption).foregroundStyle(TuvimaTokens.accentPrimaryHover).lineLimit(1)
            }
            Text(card.title).font(.title3.bold()).foregroundStyle(TuvimaTokens.textPrimary).lineLimit(2)
            if !slide.metaLine.isEmpty {
                Text(slide.metaLine).font(.subheadline).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(1)
            }
            if HomeHeroLogic.showsProgress(card), let percent = card.progress?.percent {
                ProgressView(value: min(max(percent, 0), 100), total: 100)
            }
        }
    }

    @ViewBuilder
    private func button(_ primary: HeroPrimary) -> some View {
        let label = Text(primary.label)
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeightMain - 14)
        if primary.opensMusic {
            Button(action: openMusic) { label }.buttonStyle(.borderedProminent)
        } else if let asset = primary.assetID {
            Button {
                playback.play(
                    queue: [PlaybackQueueEntry(
                        assetID: asset,
                        title: card.title,
                        subtitle: card.subtitle,
                        artworkPath: card.artworkPath,
                        kind: ListPlay.kind(forType: card.mediaType),
                        workID: card.workId
                    )],
                    source: nil
                )
            } label: { label }
            .buttonStyle(.borderedProminent)
        } else {
            NavigationLink(value: DetailRoute(card: card)) { label }.buttonStyle(.borderedProminent)
        }
    }
}
