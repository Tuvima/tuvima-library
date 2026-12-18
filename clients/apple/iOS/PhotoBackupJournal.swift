import Foundation
import TuvimaCore

/// Only one phone assignment is active. Reassignment discards local progress, never server media.
/// No tokens, PINs, filenames or paths are stored in the journal.
struct PhotoBackupJournal: Codable {
    let binding: PhotoBackupBinding
    var options: PhotoBackupOptions
    var paused = false
    var checked: Date?
    var nextAttempt: Date?
    var failures = 0
    var counts: Counts?
    var queue: PhotoBackupQueue?
    var verifiedAt: Date?
    var history: [Activity]?

    struct Activity: Codable, Identifiable {
        var id = UUID()
        var date = Date()
        let summary: String
    }

    /// Keep recent counts and actions on this device only. Avoid filling history with identical checks.
    mutating func remember(_ summary: String) {
        var recent = history ?? []
        if recent.first?.summary == summary { recent.removeFirst() }
        recent.insert(Activity(summary: summary), at: 0)
        history = Array(recent.prefix(30))
    }

    struct Counts: Codable {
        let total: Int
        let filed: Int
        let files: Int
    }

    struct Progress: Codable {
        let session: UUID
        let size: Int64
        let digest: String
        let offset: Int64
        let item: UUID?
    }

    private static let root = URL.applicationSupportDirectory.appendingPathComponent("PhotoBackup", isDirectory: true)
    private static let manifest = root.appendingPathComponent("assignment.json")
    static let staging = root.appendingPathComponent("staging", isDirectory: true)
    private var records: URL {
        Self.root.appendingPathComponent("\(binding.device)-\(binding.owner)-\(binding.revision)", isDirectory: true)
    }

    static func read() throws -> Self? {
        guard FileManager.default.fileExists(atPath: manifest.path) else { return nil }
        return try JSONDecoder().decode(Self.self, from: Data(contentsOf: manifest))
    }

    static func erase() throws {
        if FileManager.default.fileExists(atPath: root.path) { try FileManager.default.removeItem(at: root) }
    }

    static func clearStaging() {
        try? FileManager.default.removeItem(at: staging)
    }

    func save() throws {
        var directory = Self.root
        let attributes: [FileAttributeKey: Any] = [.protectionKey: FileProtectionType.completeUntilFirstUserAuthentication]
        let manager = FileManager.default
        try manager.createDirectory(at: directory, withIntermediateDirectories: true, attributes: attributes)
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try directory.setResourceValues(values)
        for folder in [Self.staging, records] {
            try manager.createDirectory(at: folder, withIntermediateDirectories: true, attributes: attributes)
        }
        try JSONEncoder().encode(self).write(to: Self.manifest, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
    }

    func receipts() async throws -> Set<String> {
        let urls = try FileManager.default.contentsOfDirectory(at: records, includingPropertiesForKeys: nil)
        return Set(urls.filter { $0.pathExtension == "filed" }.map { $0.deletingPathExtension().lastPathComponent })
    }

    func verifiedPrimary(for key: String) async throws -> (digest: String, item: UUID) {
        let receipt = records.appendingPathComponent(key).appendingPathExtension("filed")
        let progress = try JSONDecoder().decode(Progress.self, from: Data(contentsOf: receipt))
        guard let item = progress.item, progress.offset == progress.size, progress.size > 0,
              progress.digest.utf8.count == 64 else { throw URLError(.badServerResponse) }
        return (progress.digest, item)
    }

    func record(_ transfer: PhotoTransfer, original: StagedOriginal, key: String) throws {
        let value = Progress(session: transfer.id, size: original.size, digest: original.digest,
                             offset: transfer.offset, item: transfer.result?.itemId)
        let path = records.appendingPathComponent(key)
        let destination = transfer.complete ? path.appendingPathExtension("filed") : path
        try JSONEncoder().encode(value).write(to: destination, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        if transfer.complete { try? FileManager.default.removeItem(at: path) }
    }
}
