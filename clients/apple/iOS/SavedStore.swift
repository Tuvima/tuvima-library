import SwiftUI
import TuvimaCore

/// The active profile's saved titles, shared by every screen that draws a plus, tick or heart. A press shows its result
/// at once and is put back when the Engine refuses. `version` goes up after every change so My List and Home's My List
/// row read again.
@MainActor
final class SavedStore: ObservableObject {
    /// Nil until the first read succeeds; without it no plus or tick is drawn, so nothing wrong is ever shown.
    @Published private(set) var titles: SavedSet?
    @Published private(set) var changeFailed = false
    @Published private(set) var version = 0

    private var api: TuvimaAPIClient?
    private var loading = false
    /// Goes up when the person changes, so work started for the last one is dropped.
    private(set) var generation = 0
    /// The last request queued for each title, so a quick second press waits for the first.
    private var queued: [SavedKey: Task<Void, Never>] = [:]

    func attach(_ api: TuvimaAPIClient) {
        self.api = api
        reset()
    }

    /// Forgets the last person's titles (profile switch or sign out).
    func reset() {
        generation += 1
        titles = nil
        changeFailed = false
        loading = false
        queued = [:]
        version += 1
    }

    /// Reads the list when it is not known yet; a read that failed is tried again by the next screen that asks.
    func ensureLoaded() {
        if titles == nil { load() }
    }

    func load() {
        guard let api, !loading else { return }
        loading = true
        let mine = generation
        Task {
            let items = try? await api.savedItems()
            guard mine == generation else { return }
            if let items { titles = SavedSet(items) }
            loading = false
        }
    }

    /// Saves the title, or takes it off, as a press on its plus, tick or heart means.
    func toggle(_ key: SavedKey) {
        guard let api, let current = titles else { return }
        let save = !current.contains(key)
        titles = save ? current.adding(key) : current.removing(key)
        changeFailed = false
        let before = queued[key]
        let mine = generation
        queued[key] = Task {
            await before?.value
            guard mine == generation else { return }
            var accepted = true
            do {
                if save { try await api.saveItem(key) } else { try await api.unsaveItem(key) }
            } catch {
                accepted = false
            }
            guard mine == generation else { return }
            if !accepted {
                titles = save ? titles?.removing(key) : titles?.adding(key)
                changeFailed = true
            }
            version += 1
        }
    }

    /// A remove or restore made by the My List page, so every tick agrees and lists read again.
    func applied(removed: [SavedItem] = [], restored: [SavedItem] = [], startedAs: Int) {
        guard startedAs == generation else { return }
        if var now = titles {
            for item in removed { now = now.removing(item.key) }
            for item in restored { now = now.adding(item.key) }
            titles = now
        }
        version += 1
    }
}

/// The plus (not saved) or tick (saved) on a cover, the hero card or a Details page: a bare 44 pt button. Draws nothing
/// until the saved list is known, or for a title My List cannot hold.
struct SavedToggle: View {
    @ObservedObject var store: SavedStore
    let key: SavedKey?
    /// Replaces the default save-or-remove (the My List page removes through its own Undo).
    var onPress: ((SavedKey) -> Void)? = nil

    var body: some View {
        if let key, let titles = store.titles {
            let saved = titles.contains(key)
            Button {
                if let onPress { onPress(key) } else { store.toggle(key) }
            } label: {
                Image(systemName: saved ? "checkmark" : "plus")
                    .font(.system(size: 15, weight: .bold))
                    .foregroundStyle(saved ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                    .frame(width: 28, height: 28)
                    .background(Color.black.opacity(0.55), in: Circle())
                    .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel(saved ? MyListLogic.remove : MyListLogic.add)
        }
    }
}

/// A song's Favorite heart.
struct HeartButton: View {
    @ObservedObject var store: SavedStore
    let card: DisplayCard

    var body: some View {
        let hearted = ListenLogic.isHearted(card, saved: store.titles)
        Button {
            store.toggle(ListenLogic.songKey(card))
        } label: {
            Image(systemName: hearted ? "heart.fill" : "heart")
                .font(.system(size: 20))
                .foregroundStyle(hearted ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(store.titles == nil)
        .accessibilityLabel(ListenLogic.heartLabel(hearted))
    }
}
