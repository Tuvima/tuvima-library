import BackgroundTasks
import Network
import Photos
import TuvimaCore
import UIKit

struct BackupIssue: Identifiable {
    let id: String
    let name: String
    let problem: String
}

@MainActor
final class PhotoBackupController: NSObject, ObservableObject, PHPhotoLibraryChangeObserver {
    static let shared = PhotoBackupController()
    static let taskID = "com.tuvima.library.Tuvima.photo-discovery"

    @Published private(set) var journal: PhotoBackupJournal?
    @Published private(set) var status = "Off"
    @Published private(set) var total = 0
    @Published private(set) var filed = 0
    @Published private(set) var files = 0
    @Published private(set) var progress: Double?
    @Published private(set) var issues: [BackupIssue] = []
    @Published private(set) var running = false
    @Published private(set) var needsConfirmation = false

    private var dismissed: [String: BackupIssue] = [:]
    private var client: TuvimaAPIClient?
    private var worker: Task<Void, Never>?
    private var wakeup: Task<Void, Never>?
    private var observing = false
    private var scanAgain = false
    private let network = NWPathMonitor()
    private var path: NWPath?
    private var generation = 0

    private override init() {
        super.init()
        PhotoBackupJournal.clearStaging()
        network.pathUpdateHandler = { [weak self] path in
            Task { @MainActor in
                self?.path = path
                self?.constraintsChanged()
            }
        }
        network.start(queue: DispatchQueue(label: "com.tuvima.library.backup.network"))
        NotificationCenter.default.addObserver(self, selector: #selector(powerChanged),
                                               name: UIDevice.batteryStateDidChangeNotification, object: nil)
    }

    @objc private func powerChanged() { constraintsChanged() }

    private func constraintsChanged() {
        guard let journal, !journal.paused else { return }
        do {
            try check(journal)
            requestScan()
        } catch {
            stop()
            status = error.localizedDescription
            reportBlock(error)
        }
    }

    func attach(_ api: TuvimaAPIClient) {
        stop()
        client = api
        resetCounts()
        needsConfirmation = false
        do {
            journal = try PhotoBackupJournal.read()
            guard journal?.binding.origin == api.origin else { journal = nil; return }
            total = journal?.counts?.total ?? 0
            filed = journal?.counts?.filed ?? 0
            files = journal?.counts?.files ?? 0
            Task { await PhotoBackupTransport.shared.cancelOutstanding() }
            status = journal?.paused == true ? "Paused" : "Waiting to check"
            requestScan()
        } catch { status = "Unlock this device to check backup." }
    }

    func detach() {
        client = nil
        turnOff()
    }

    func turnOff() {
        pause()
        journal = nil
        needsConfirmation = false
        resetCounts()
        status = "Off"
        try? PhotoBackupJournal.erase()
        BGTaskScheduler.shared.cancel(taskRequestWithIdentifier: Self.taskID)
        if observing {
            PHPhotoLibrary.shared().unregisterChangeObserver(self)
            observing = false
        }
        Task { await PhotoBackupTransport.shared.cancelOutstanding() }
    }

    func refresh(using api: TuvimaAPIClient) async throws -> PhotoBackupState {
        guard api.origin.user == nil, api.origin.password == nil else { throw TuvimaClientError.invalidServer }
        guard let token = await api.currentToken, token.scope.split(separator: " ").contains("view.upload")
        else { throw TuvimaClientError.photoAccessDenied }
        let state = try await api.backupState()
        try Task.checkCancellation()
        guard client === api, token.deviceID == state.deviceId else { throw BackupProblem.assignment }
        if let stored = journal, stored.binding != state.binding(origin: api.origin) {
            pause()
            needsConfirmation = true
            status = BackupProblem.assignment.localizedDescription
        } else {
            needsConfirmation = false
        }
        return state
    }

    func enable(api: TuvimaAPIClient, state: PhotoBackupState, owner: UUID, pin: String?, options: PhotoBackupOptions) async throws {
        guard api === client, PhotoBackupLibrary.canRead else { throw BackupProblem.permission }
        pause()
        let epoch = generation
        let response: PhotoBackupState
        if let existing = journal?.binding, existing.owner == owner, existing == state.binding(origin: api.origin),
           await api.currentProfileID == owner {
            // Editing local network or album preferences must not reset the server's transfer offsets.
            response = try await api.backupState()
            guard response.binding(origin: api.origin) == existing else { throw BackupProblem.assignment }
        } else {
            response = try await api.confirmBackup(owner: owner, revision: state.revision, pin: pin)
        }
        guard generation == epoch, api === client, response.deviceId == state.deviceId,
              let binding = response.binding(origin: api.origin), binding.owner == owner else { throw BackupProblem.assignment }
        try Task.checkCancellation()
        var value = PhotoBackupJournal(binding: binding, options: options)
        if journal?.binding == binding {
            value.queue = journal?.queue
            value.verifiedAt = journal?.verifiedAt
            value.history = journal?.history
        }
        if journal?.binding != binding { try PhotoBackupJournal.erase() }
        try value.save()
        journal = value
        needsConfirmation = false
        resetCounts()
        requestScan(now: true)
    }

    func pause() {
        stop()
        guard var value = journal else { return }
        value.paused = true
        value.counts = counts
        journal = value
        status = "Paused"
        report(.paused)
        do { try value.save() }
        catch {
            // A failed durable pause must not silently restart next launch.
            try? PhotoBackupJournal.erase()
            status = "Couldn’t save backup settings. Check device storage."
        }
        BGTaskScheduler.shared.cancel(taskRequestWithIdentifier: Self.taskID)
    }

    func resume() throws {
        guard var value = journal, !needsConfirmation else { throw BackupProblem.assignment }
        value.paused = false
        value.nextAttempt = nil
        try value.save()
        journal = value
        requestScan(now: true)
    }

    private func stop() {
        generation += 1
        worker?.cancel()
        worker = nil
        wakeup?.cancel()
        wakeup = nil
        running = false
        scanAgain = false
        progress = nil
    }

    private var counts: PhotoBackupJournal.Counts {
        .init(total: total, filed: filed, files: files)
    }

    private func resetCounts() {
        total = 0
        filed = 0
        files = 0
        issues = []
        dismissed = [:]
    }

    var skipped: Int { journal?.queue?.skipped.count ?? 0 }
    var pending: Int { max(0, total - filed - issues.count - skipped) }

    var canRetry: Bool {
        guard !running, !needsConfirmation, let journal else { return false }
        do {
            try check(journal)
            return true
        } catch {
            return false
        }
    }

    func dismiss(_ issue: BackupIssue) {
        guard !running, !needsConfirmation, var value = journal,
              issues.contains(where: { $0.id == issue.id }) else { return }
        var queue = value.queue ?? PhotoBackupQueue()
        queue.skip(issue.id)
        value.remember("Skipped one item")
        value.queue = queue
        guard saveQueue(value) else { return }
        issues.removeAll { $0.id == issue.id }
        dismissed[issue.id] = issue
        queueChanged()
    }

    func restore(all: Bool) {
        guard !running, !needsConfirmation, var value = journal,
              var queue = value.queue, !queue.skipped.isEmpty else { return }
        let keys = all ? queue.skipped : Array(queue.skipped.suffix(1))
        queue.restore(all: all)
        value.remember(all ? "Restored all skipped items" : "Restored one skipped item")
        value.queue = queue
        guard saveQueue(value) else { return }
        for key in keys {
            issues.append(dismissed.removeValue(forKey: key) ??
                BackupIssue(id: key, name: "Original", problem: "Ready to retry"))
        }
        queueChanged()
    }

    private func saveQueue(_ value: PhotoBackupJournal) -> Bool {
        do {
            try value.save()
            journal = value
            return true
        } catch {
            status = "Couldn’t save the queue. Check device storage."
            return false
        }
    }

    private func queueChanged() {
        if journal?.paused != true {
            status = issues.isEmpty ? "Items skipped" : "Some items need attention"
        }
        report(journal?.paused == true ? .paused : .retry)
    }

    // Coalesce consecutive updates, preserving order across a fast pause/resume.
    // A slow or unavailable reporting endpoint must never hold up original transfers.
    private var reporting: Task<Void, Never>?
    private var nextReport: (PhotoBackupBinding, PhotoBackupProgress)?
    private var lastUpdate: Date?

    private func report(_ state: PhotoBackupProgress.State, throttle: Bool = false) {
        guard let binding = journal?.binding, !needsConfirmation else { return }
        if throttle, let lastUpdate, Date().timeIntervalSince(lastUpdate) < 5 { return }
        lastUpdate = Date()
        nextReport = (binding, PhotoBackupProgress(total: total, verified: filed, failed: issues.count,
                                                   skipped: skipped, state: state))
        guard reporting == nil else { return }
        reporting = Task {
            defer { reporting = nil }
            while let (assignment, progress) = nextReport {
                nextReport = nil
                guard let client, journal?.binding == assignment, !needsConfirmation else { continue }
                try? await client.reportBackup(progress, binding: assignment)
            }
        }
    }

    private func reportBlock(_ error: Error) {
        switch error {
        case BackupProblem.network: report(.offline)
        case BackupProblem.wifi: report(.wifi)
        case BackupProblem.power: report(.power)
        case BackupProblem.permission: report(.permission)
        case TuvimaClientError.http(507, _): report(.storage)
        default: report((error as NSError).code == NSFileWriteOutOfSpaceError ? .storage : .retry)
        }
    }

    nonisolated func photoLibraryDidChange(_ changeInstance: PHChange) {
        Task { @MainActor in
            if running { scanAgain = true }
            else { requestScan() }
        }
    }

    private func check(_ value: PhotoBackupJournal) throws {
        try Task.checkCancellation()
        guard value.binding == journal?.binding, journal?.paused == false else { throw CancellationError() }
        guard PhotoBackupLibrary.canRead else { throw BackupProblem.permission }
        guard let path, path.status == .satisfied else { throw BackupProblem.network }
        if value.options.wifiOnly, !path.usesInterfaceType(.wifi) || path.isExpensive || path.isConstrained {
            throw BackupProblem.wifi
        }
        if value.options.chargingOnly, ![.charging, .full].contains(UIDevice.current.batteryState) {
            throw BackupProblem.power
        }
    }

    func requestScan(now: Bool = false) {
        guard let value = journal, !value.paused, let api = client, !running else { return }
        if UIDevice.current.isBatteryMonitoringEnabled != value.options.chargingOnly {
            UIDevice.current.isBatteryMonitoringEnabled = value.options.chargingOnly
        }
        schedule()
        if PhotoBackupLibrary.canRead, !observing {
            PHPhotoLibrary.shared().register(self)
            observing = true
        }
        wakeup?.cancel()
        if !now, let retry = value.nextAttempt, retry > Date() {
            wakeup = Task {
                try? await Task.sleep(for: .seconds(max(0, retry.timeIntervalSinceNow)))
                if !Task.isCancelled { requestScan() }
            }
            return
        }
        running = true
        let epoch = generation
        worker = Task {
            defer {
                if epoch == generation {
                    running = false
                    progress = nil
                    worker = nil
                    if scanAgain {
                        scanAgain = false
                        requestScan()
                    }
                }
            }
            do {
                status = "Checking backup…"
                try check(value)
                let remote = try await refresh(using: api)
                guard remote.binding(origin: api.origin) == value.binding else { throw BackupProblem.assignment }
                try check(value)
                try value.save() // Recreate the private staging directory after a relaunch.
                try await scan(api, value)
                try check(value)
                journal?.checked = Date()
                journal?.counts = counts
                journal?.nextAttempt = nil
                journal?.failures = 0
                let summary = "\(filed) of \(total) verified · \(issues.count) need attention · \(skipped) skipped"
                journal?.remember(summary)
                try journal?.save()
                status = filed == total ? "Up to date" : issues.isEmpty ? "Items skipped" : "Some items need attention"
                report(filed == total ? .idle : .retry)
            } catch {
                guard epoch == generation, !Task.isCancelled else { return }
                status = Self.message(error)
                reportBlock(error)
                if case TuvimaClientError.photoAccessDenied = error {
                    pause()
                    status = Self.message(error)
                } else if case TuvimaClientError.http(let code, _) = error, [403, 404].contains(code) {
                    pause()
                    needsConfirmation = true
                    status = "Access changed. Check your device permissions and backup destination."
                } else if !(error is BackupProblem) {
                    let attempts = min(8, value.failures + 1)
                    journal?.failures = attempts
                    journal?.remember(status)
                    journal?.counts = counts
                    journal?.nextAttempt = Date().addingTimeInterval(min(3600, 15 * pow(2, Double(attempts))))
                    try? journal?.save()
                    scanAgain = true
                }
            }
        }
    }

    private func scan(_ api: TuvimaAPIClient, _ value: PhotoBackupJournal) async throws {
        let sources = try await PhotoBackupLibrary.scan(value.options)
        let receipts = try await value.receipts()
        let pending = await PhotoBackupLibrary.pending(sources, receipts: receipts)
        try check(value)
        total = sources.count
        filed = total - pending.items.count
        files = pending.filedFiles
        var queue = value.queue ?? PhotoBackupQueue()
        if !queue.skipped.isEmpty { queue.reconcile(outstanding: Set(pending.items.map(\.queueKey))) }
        journal?.queue = queue
        journal?.counts = counts
        try journal?.save()
        let omitted = Set(queue.skipped)
        dismissed = dismissed.filter { omitted.contains($0.key) }
        issues = []
        report(.running)
        for source in pending.items {
            try check(value)
            if omitted.contains(source.queueKey) { continue }
            var primary: (digest: String, item: UUID)?
            let primaryKey = source.primary?.key
            var issue: BackupIssue?
            if source.resources.isEmpty {
                issue = BackupIssue(id: source.queueKey, name: "Original", problem: BackupProblem.unavailable.localizedDescription)
            }
            for part in source.resources where !receipts.contains(part.key) {
                try check(value)
                do {
                    if part.companion {
                        guard source.primary?.resource.type == .photo, let primaryKey else { throw BackupProblem.companion }
                        if primary == nil {
                            guard receipts.contains(primaryKey) else { throw BackupProblem.unavailable }
                            primary = try await value.verifiedPrimary(for: primaryKey)
                            try check(value)
                        }
                    }
                    status = "Preparing originals…"
                    try await source.validate(value.options)
                    let original = try await part.stage(in: PhotoBackupJournal.staging, cloud: value.options.downloadFromCloud)
                    defer { try? FileManager.default.removeItem(at: original.file) }
                    if part.sidecar && original.size > 16 * 1024 * 1024 { throw BackupProblem.companion }
                    let item = try await transfer(api, value, source, part, original, parent: part.companion ? primary : nil)
                    if part.key == primaryKey { primary = (original.digest, item) }
                    files += 1
                } catch {
                    try check(value)
                    var problem = Self.message(error)
                    if let clientError = error as? TuvimaClientError {
                        guard case let .http(code, _) = clientError else { throw error }
                        if part.companion && [409, 503].contains(code) {
                            // A missing or trashed primary blocks this pair only. Never recreate it automatically.
                            problem = "Couldn’t verify this companion. Check its original in Library before retrying."
                        } else if ![400, 413, 415, 422].contains(code) { throw error }
                    }
                    if let urlError = error as? URLError, urlError.code != .badServerResponse {
                        if let progress, progress > 0 {
                            problem = "Interrupted · \(Int(progress * 100))% received by server"
                        }
                        issues.append(BackupIssue(id: source.queueKey, name: part.resource.originalFilename, problem: problem))
                        throw error
                    }
                    if (error as NSError).code == NSFileWriteOutOfSpaceError { throw error }
                    issue = BackupIssue(id: source.queueKey, name: part.resource.originalFilename, problem: problem)
                    progress = nil
                    if part.key == primaryKey { break }
                }
            }
            progress = nil
            if let issue { issues.append(issue) }
            else {
                filed += 1
                journal?.verifiedAt = Date()
            }
            report(.running, throttle: true)
        }
    }

    private func transfer(
        _ api: TuvimaAPIClient, _ value: PhotoBackupJournal, _ source: BackupSource,
        _ part: BackupResource, _ original: StagedOriginal, parent: (digest: String, item: UUID)?
    ) async throws -> UUID {
        try check(value)
        try await source.validate(value.options)
        try check(value)
        var transfer = try await api.resumeBackup(binding: value.binding, name: part.resource.originalFilename,
                                                  size: original.size, sha256: original.digest, companionOf: parent?.digest)
        try check(value)
        try transfer.validate(size: original.size, digest: original.digest, parentItem: parent?.item)
        try value.record(transfer, original: original, key: part.key)
        status = "Backing up originals…"
        while transfer.offset < original.size {
            try check(value)
            progress = Double(transfer.offset) / Double(original.size)
            let chunk = try await original.chunk(at: transfer.offset)
            defer { try? FileManager.default.removeItem(at: chunk.file) }
            let request = try await api.backupChunkRequest(transfer, wifiOnly: value.options.wifiOnly)
            try check(value)
            let reply = try await PhotoBackupTransport.shared.upload(request, file: chunk.file)
            try check(value)
            try reply.validate(size: original.size, digest: original.digest, session: transfer.id, expected: chunk.end,
                               parentItem: parent?.item)
            try value.record(reply, original: original, key: part.key)
            transfer = reply
            progress = Double(reply.offset) / Double(original.size)
            report(.running, throttle: true)
        }
        if !transfer.complete {
            try await source.validate(value.options)
            try check(value)
            let receipt = try await api.finishBackup(transfer.id)
            try check(value)
            try receipt.validate(size: original.size, digest: original.digest, session: transfer.id, expected: original.size,
                                 parentItem: parent?.item)
            guard receipt.complete else { throw URLError(.badServerResponse) }
            try value.record(receipt, original: original, key: part.key)
            transfer = receipt
        }
        progress = nil
        guard let item = transfer.result?.itemId else { throw URLError(.badServerResponse) }
        return item
    }

    static func message(_ error: Error) -> String {
        if let problem = error as? BackupProblem { return problem.localizedDescription }
        if (error as? URLError)?.code == .badServerResponse || error is DecodingError {
            return "The server couldn’t confirm this original. Retry after the next library scan."
        }
        if (error as NSError).code == NSFileWriteOutOfSpaceError { return "Device storage is full." }
        if (error as NSError).domain == PHPhotosErrorDomain { return BackupProblem.unavailable.localizedDescription }
        switch error {
        case TuvimaClientError.invalidServer: return "Pair with a server address that contains no credentials."
        case TuvimaClientError.photoAccessDenied: return "Pair again with photo uploads enabled."
        case TuvimaClientError.http(403, _): return "Check the profile PIN and upload permission."
        case TuvimaClientError.http(409, _): return "Backup changed. Reload the destination and try again."
        case TuvimaClientError.http(429, _): return "Too many attempts. Wait before trying again."
        case TuvimaClientError.http(400, _): return "The server can’t accept this filename or file size."
        case TuvimaClientError.http(413, _): return "Original exceeds the server’s upload limit."
        case TuvimaClientError.http(415, _), TuvimaClientError.http(422, _): return "The server can’t file this format."
        case TuvimaClientError.http(507, _): return "Server storage is full."
        default: return "Can’t reach backup. Check the server and try again."
        }
    }

    private func schedule() {
        let request = BGProcessingTaskRequest(identifier: Self.taskID)
        request.requiresNetworkConnectivity = true
        request.requiresExternalPower = journal?.options.chargingOnly == true
        request.earliestBeginDate = max(journal?.nextAttempt ?? .distantPast, Date().addingTimeInterval(900))
        try? BGTaskScheduler.shared.submit(request)
    }

    func process(_ task: BGProcessingTask) {
        requestScan()
        let pending = worker
        task.expirationHandler = { pending?.cancel() }
        Task {
            await pending?.value
            task.setTaskCompleted(success: pending?.isCancelled != true && journal?.nextAttempt == nil)
        }
    }
}
