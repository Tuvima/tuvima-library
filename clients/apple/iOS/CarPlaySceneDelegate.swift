import CarPlay
import Combine
import Foundation
import TuvimaCore
import UIKit

/// CarPlay: four tabs of lists and the system's Now playing screen (spec ios-apps D5). The rules are in
/// `TuvimaCore` (`CarLogic.swift`); this draws them. An audio app may only use list, tab bar, Now playing, alert,
/// action sheet and grid templates: any other (search and information included) ends the app.
@MainActor
final class CarPlaySceneDelegate: UIResponder, CPTemplateApplicationSceneDelegate, CPTabBarTemplateDelegate,
    CPNowPlayingTemplateObserver {
    private var interfaceController: CPInterfaceController?
    private var observers: Set<AnyCancellable> = []
    /// Counts the roots shown, so a list read for an earlier person or server is dropped.
    private var generation = 0
    private var rootTask: Task<Void, Never>?
    private var loads: [ObjectIdentifier: Task<Void, Never>] = [:]
    private var tabs: [(template: CPListTemplate, tab: CarTab)] = []
    private var shownState: CarNowPlayingState?
    private var shownFailure: String?

    private var environment: AppEnvironment { .shared }
    private var playback: PlaybackCoordinator { AppEnvironment.shared.playback }

    // MARK: Connecting

    func templateApplicationScene(
        _ templateApplicationScene: CPTemplateApplicationScene,
        didConnect interfaceController: CPInterfaceController
    ) {
        disconnect()
        self.interfaceController = interfaceController
        CPNowPlayingTemplate.shared.add(self)
        playback.inCar = true
        // Pairing, signing out, a revoked device and a profile switch all start the car's lists again.
        environment.$api.map { $0.map(ObjectIdentifier.init) }
            .combineLatest(environment.$sessionRevision)
            .removeDuplicates { $0 == $1 }
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.showRoot() } }
            .store(in: &observers)
        playback.objectWillChange.map { _ in () }
            .merge(with: playback.clock.$position.map { _ in () })
            // The value is announced before it is stored; look once it is.
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.playbackChanged() } }
            .store(in: &observers)
        playbackChanged()
    }

    func templateApplicationScene(
        _ templateApplicationScene: CPTemplateApplicationScene,
        didDisconnectInterfaceController interfaceController: CPInterfaceController
    ) {
        disconnect()
    }

    private func disconnect() {
        guard interfaceController != nil else { return }
        observers = []
        cancelLoads()
        generation += 1
        tabs = []
        shownState = nil
        shownFailure = nil
        CPNowPlayingTemplate.shared.remove(self)
        CPNowPlayingTemplate.shared.updateNowPlayingButtons([])
        CPNowPlayingTemplate.shared.isUpNextButtonEnabled = false
        playback.inCar = false
        interfaceController = nil
    }

    private func cancelLoads() {
        rootTask?.cancel()
        loads.values.forEach { $0.cancel() }
        loads = [:]
    }

    // MARK: The tabs

    private func showRoot() {
        guard interfaceController != nil else { return }
        cancelLoads()
        generation += 1
        let wanted = generation
        tabs = []
        let api = environment.api
        rootTask = Task { [weak self] in
            let paired = await api?.isPaired ?? false
            guard let self, wanted == self.generation, !Task.isCancelled else { return }
            if paired {
                await self.showTabs()
            } else {
                await self.showNotPaired(generation: wanted)
            }
        }
    }

    private func showNotPaired(generation wanted: Int) async {
        let template = CPListTemplate(title: CarWords.rootTitle, sections: [])
        template.emptyViewTitleVariants = [CarWords.notPairedTitle]
        template.emptyViewSubtitleVariants = [CarWords.notPairedDetail]
        await setRoot(template)
        // Pairing finishes on the iPhone without replacing the client, so look again until it has.
        while wanted == generation, !Task.isCancelled {
            do { try await Task.sleep(for: .seconds(3)) } catch { return }
            guard wanted == generation else { return }
            if await environment.api?.isPaired == true { return showRoot() }
        }
    }

    private func showTabs() async {
        tabs = CarTab.allCases.prefix(CPTabBarTemplate.maximumTabCount).map { tab in
            let template = CPListTemplate(title: tab.title, sections: [])
            template.tabTitle = tab.title
            template.tabImage = UIImage(systemName: tab.symbol)
            template.emptyViewTitleVariants = [CarWords.loading]
            return (template, tab)
        }
        let bar = CPTabBarTemplate(templates: tabs.map(\.template))
        bar.delegate = self
        await setRoot(bar)
        tabs.forEach { load($0.template, $0.tab.source) }
    }

    /// A tab is read again each time it is chosen, so a list that failed or changed is fresh.
    func tabBarTemplate(_ tabBarTemplate: CPTabBarTemplate, didSelect selectedTemplate: CPTemplate) {
        guard let chosen = tabs.first(where: { $0.template === selectedTemplate }) else { return }
        load(chosen.template, chosen.tab.source)
    }

    // MARK: Lists

    private func load(_ template: CPListTemplate, _ source: CarSource) {
        let key = ObjectIdentifier(template)
        loads[key]?.cancel()
        let wanted = generation
        if template.itemCount == 0 {
            template.emptyViewTitleVariants = [CarWords.loading]
            template.emptyViewSubtitleVariants = []
        }
        loads[key] = Task { [weak self] in
            guard let self, let api = self.environment.api else { return }
            do {
                let limit = CarLists.limit(system: Int(CPListTemplate.maximumItemCount))
                let rows = try await api.carRows(source, limit: limit)
                guard wanted == self.generation, !Task.isCancelled else { return }
                let items = rows.map { row in self.item(row, in: rows, source: source) }
                template.emptyViewTitleVariants = [CarWords.empty(source)]
                template.emptyViewSubtitleVariants = []
                template.updateSections(items.isEmpty ? [] : [CPListSection(items: items)])
                await self.loadCovers(Array(zip(items, rows)), generation: wanted)
            } catch {
                guard wanted == self.generation, !Task.isCancelled else { return }
                if case TuvimaClientError.notPaired = error { return self.showRoot() }
                NSLog("A CarPlay list could not be read: %@", error.localizedDescription)
                self.showRetry(template, source, message: CarWords.failure(error, source: source))
            }
        }
    }

    private func showRetry(_ template: CPListTemplate, _ source: CarSource, message: String) {
        let retry = CPListItem(text: CarWords.tryAgain, detailText: message)
        retry.handler = { [weak self, weak template] _, completion in
            MainActor.assumeIsolated {
                if let self, let template {
                    template.updateSections([])
                    self.load(template, source)
                }
            }
            completion()
        }
        template.updateSections([CPListSection(items: [retry])])
    }

    private func item(_ row: CarRow, in rows: [CarRow], source: CarSource) -> CPListItem {
        let item = CPListItem(text: row.title, detailText: row.line, image: UIImage(systemName: row.symbol))
        if case .open = row.target { item.accessoryType = .disclosureIndicator }
        item.handler = { [weak self] _, completion in
            Task { @MainActor in
                await self?.pressed(row, in: rows, source: source)
                completion()
            }
        }
        return item
    }

    private func pressed(_ row: CarRow, in rows: [CarRow], source: CarSource) async {
        switch row.target {
        case .open(let next):
            let template = CPListTemplate(title: next.title, sections: [])
            template.emptyViewTitleVariants = [CarWords.loading]
            await push(template)
            load(template, next)
        case .play:
            guard let request = CarLists.playRequest(rows, pressed: row, source: source.title) else { return }
            shownFailure = nil
            playback.play(
                queue: request.entries, startIndex: request.startIndex, source: request.source,
                shuffled: request.shuffled
            )
            await showNowPlaying()
        }
    }

    // MARK: Covers

    private func loadCovers(_ pairs: [(CPListItem, CarRow)], generation wanted: Int) async {
        // A few at a time (the image loader keeps the same limit), stopping as soon as the list is no longer wanted.
        for start in stride(from: 0, to: pairs.count, by: 6) {
            guard wanted == generation, !Task.isCancelled else { return }
            await withTaskGroup(of: Void.self) { group in
                for (item, row) in pairs[start..<min(start + 6, pairs.count)] {
                    group.addTask { @MainActor [weak self] in await self?.loadCover(item, row) }
                }
            }
        }
    }

    private func loadCover(_ item: CPListItem, _ row: CarRow) async {
        guard let api = environment.api else { return }
        var path = row.artworkPath
        if path == nil, case .open(.playlist(let id, _)) = row.target {
            // A cover that cannot be read leaves the playlist its symbol.
            path = (try? await api.carPlaylistCover(id)) ?? nil
        }
        guard let image = await loadArtwork(path: path, api: api), !Task.isCancelled else { return }
        item.setImage(thumbnail(image))
    }

    /// A square cover at the size this car's screen asks for.
    private func thumbnail(_ image: UIImage) -> UIImage {
        let size = CPListItem.maximumImageSize
        let format = UIGraphicsImageRendererFormat()
        format.scale = max(interfaceController?.carTraitCollection.displayScale ?? 2, 1)
        return UIGraphicsImageRenderer(size: size, format: format).image { _ in
            let fill = max(size.width / max(image.size.width, 1), size.height / max(image.size.height, 1))
            let drawn = CGSize(width: image.size.width * fill, height: image.size.height * fill)
            image.draw(in: CGRect(
                x: (size.width - drawn.width) / 2, y: (size.height - drawn.height) / 2,
                width: drawn.width, height: drawn.height
            ))
        }
    }

    // MARK: Moving between templates

    private func setRoot(_ template: CPTemplate) async {
        do {
            _ = try await interfaceController?.setRootTemplate(template, animated: false)
        } catch {
            NSLog("CarPlay could not show its first screen: %@", error.localizedDescription)
        }
    }

    private func push(_ template: CPTemplate) async {
        guard let interfaceController else { return }
        do {
            // CarPlay refuses a stack deeper than its limit, so a full one starts again from the tabs.
            if interfaceController.templates.count >= CarLists.maximumDepth {
                _ = try await interfaceController.popToRootTemplate(animated: false)
            }
            _ = try await interfaceController.pushTemplate(template, animated: true)
        } catch {
            NSLog("CarPlay could not open a screen: %@", error.localizedDescription)
        }
    }

    /// The one Now playing screen may be in the stack only once.
    private func showNowPlaying() async {
        guard let interfaceController else { return }
        let nowPlaying = CPNowPlayingTemplate.shared
        if interfaceController.topTemplate === nowPlaying { return }
        if interfaceController.templates.contains(where: { $0 === nowPlaying }) {
            do {
                _ = try await interfaceController.pop(to: nowPlaying, animated: true)
            } catch {
                NSLog("CarPlay could not return to Now playing: %@", error.localizedDescription)
            }
        } else {
            await push(nowPlaying)
        }
    }

    // MARK: Now playing

    private func playbackChanged() {
        guard interfaceController != nil else { return }
        updateNowPlayingButtons()
        reportFailure()
    }

    private func updateNowPlayingButtons() {
        let state = CarNowPlaying.state(
            kind: playback.current?.kind, visible: playback.lockScreenCard.visible,
            shuffled: playback.playQueue.isShuffled, repeatChoice: playback.repeatChoice,
            hasChapters: !playback.chapters.isEmpty, canPrevious: playback.canPrevious, canNext: playback.canNext,
            hasUpcoming: !playback.playQueue.upcoming.isEmpty
        )
        guard state != shownState else { return }
        shownState = state
        let template = CPNowPlayingTemplate.shared
        template.upNextTitle = CarWords.upNext
        template.isUpNextButtonEnabled = state.upNext
        template.updateNowPlayingButtons(state.buttons.map(button))
    }

    private func button(_ model: CarButton) -> CPNowPlayingButton {
        let button: CPNowPlayingButton
        switch model.kind {
        case .shuffle:
            button = CPNowPlayingShuffleButton { _ in
                MainActor.assumeIsolated {
                    let playback = AppEnvironment.shared.playback
                    playback.setShuffle(!playback.playQueue.isShuffled)
                }
            }
        case .repeatMode:
            button = CPNowPlayingRepeatButton { _ in
                MainActor.assumeIsolated { AppEnvironment.shared.playback.cycleRepeat() }
            }
        case .speed:
            button = CPNowPlayingPlaybackRateButton { _ in
                MainActor.assumeIsolated {
                    let playback = AppEnvironment.shared.playback
                    playback.setSpeed(CarNowPlaying.nextSpeed(playback.speed))
                }
            }
        case .previousChapter:
            button = CPNowPlayingImageButton(image: Self.symbol("backward.end.fill")) { _ in
                MainActor.assumeIsolated { AppEnvironment.shared.playback.previous() }
            }
        case .nextChapter:
            button = CPNowPlayingImageButton(image: Self.symbol("forward.end.fill")) { _ in
                MainActor.assumeIsolated { AppEnvironment.shared.playback.next() }
            }
        }
        button.isEnabled = model.enabled
        button.isSelected = model.selected
        return button
    }

    private static func symbol(_ name: String) -> UIImage { UIImage(systemName: name) ?? UIImage() }

    /// A title that cannot play says why, once, on the car's screen.
    private func reportFailure() {
        guard case .failed(let message) = playback.loadState else {
            if playback.loadState == .ready { shownFailure = nil }
            return
        }
        guard message != shownFailure, let interfaceController, interfaceController.presentedTemplate == nil else { return }
        shownFailure = message
        let alert = CPAlertTemplate(titleVariants: [message], actions: [
            CPAlertAction(title: CarWords.ok, style: .default) { [weak self] _ in
                MainActor.assumeIsolated { self?.dismissAlert() }
            },
        ])
        Task {
            do {
                _ = try await interfaceController.presentTemplate(alert, animated: true)
            } catch {
                NSLog("CarPlay could not show a playback message: %@", error.localizedDescription)
            }
        }
    }

    private func dismissAlert() {
        interfaceController?.dismissTemplate(animated: true) { _, error in
            if let error { NSLog("CarPlay could not close a message: %@", error.localizedDescription) }
        }
    }

    nonisolated func nowPlayingTemplateUpNextButtonTapped(_ nowPlayingTemplate: CPNowPlayingTemplate) {
        MainActor.assumeIsolated { showUpNext() }
    }

    private func showUpNext() {
        // A locked Vault item shows nothing, so neither does its queue.
        let hidden = !playback.lockScreenCard.visible
        let limit = CarLists.limit(system: Int(CPListTemplate.maximumItemCount))
        let rows = hidden ? [] : CarLists.songRows(playback.playQueue.upcoming, limit: limit)
        let items = rows.map { row in
            let item = CPListItem(text: row.title, detailText: row.line, image: UIImage(systemName: row.symbol))
            item.handler = { [weak self] _, completion in
                Task { @MainActor in
                    await self?.playUpcoming(row)
                    completion()
                }
            }
            return item
        }
        let template = CPListTemplate(title: CarWords.upNext, sections: items.isEmpty ? [] : [CPListSection(items: items)])
        template.emptyViewTitleVariants = [CarWords.nothingUpNext]
        let wanted = generation
        Task { [weak self] in
            guard let self else { return }
            await self.push(template)
            self.loads[ObjectIdentifier(template)] = Task { await self.loadCovers(Array(zip(items, rows)), generation: wanted) }
        }
    }

    private func playUpcoming(_ row: CarRow) async {
        // Looked up by file, in case the queue moved on while the list was open.
        if let assetID = row.entry?.assetID,
           let index = playback.queue.firstIndex(where: { $0.assetID == assetID }) {
            playback.jump(to: index)
        }
        await showNowPlaying()
    }
}
