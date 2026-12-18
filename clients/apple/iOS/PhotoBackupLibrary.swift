import CryptoKit
import Foundation
import Photos
import TuvimaCore

enum BackupProblem: LocalizedError {
    case permission, changed, power, network, wifi, assignment, unavailable, companion

    var errorDescription: String? {
        switch self {
        case .permission: return "Photos access is off. Allow access in Settings."
        case .changed: return "The original changed or is no longer available. Check again."
        case .power: return "Waiting for the charger."
        case .network: return "Waiting for a network connection."
        case .wifi: return "Waiting for unmetered Wi-Fi."
        case .assignment: return "Backup destination changed. Confirm the profile on this phone."
        case .unavailable: return "Original unavailable. Check iCloud download access and device storage."
        case .companion: return "Companion unavailable for backup. Keep the original in Photos."
        }
    }
}

struct BackupAlbum: Identifiable {
    let id: String
    let title: String
}

struct BackupSource: Identifiable {
    let id: String
    let revision: Date?
    let queueKey: String
    let resources: [BackupResource]

    var primary: BackupResource? {
        resources.first { $0.resource.type == .photo || $0.resource.type == .video }
    }

    /// Album removal need not change the asset's modification date. Recheck both before
    /// opening a staged original and before committing it.
    func validate(_ options: PhotoBackupOptions) async throws {
        try Task.checkCancellation()
        guard PhotoBackupLibrary.canRead else { throw BackupProblem.permission }
        let result = PHAsset.fetchAssets(withLocalIdentifiers: [id], options: nil)
        guard let asset = result.firstObject, !asset.isHidden, asset.modificationDate == revision,
              options.includes(created: asset.creationDate, video: asset.mediaType == .video)
        else { throw BackupProblem.changed }
        if !options.albumIds.isEmpty {
            let containing = PHAssetCollection.fetchAssetCollectionsContaining(asset, with: .album, options: nil)
            guard (0..<containing.count).contains(where: { options.albumIds.contains(containing.object(at: $0).localIdentifier) })
            else { throw BackupProblem.changed }
        }
    }
}

struct BackupResource {
    let resource: PHAssetResource
    let key: String

    init(asset: PHAsset, resource: PHAssetResource, index: Int) {
        self.resource = resource
        let date = asset.modificationDate?.timeIntervalSinceReferenceDate ?? 0
        let identity = "\(asset.localIdentifier):\(date):\(index):\(resource.type.rawValue):\(resource.originalFilename)"
        key = SHA256.hash(data: Data(identity.utf8)).map { String(format: "%02x", $0) }.joined()
    }

    var sidecar: Bool {
        ["aae", "xmp"].contains((resource.originalFilename as NSString).pathExtension.lowercased())
    }

    var companion: Bool {
        sidecar || [.alternatePhoto, .pairedVideo, .fullSizePairedVideo, .adjustmentBasePairedVideo].contains(resource.type)
    }

    /// PhotoKit handles RAW, paired motion, gain maps and full-size edits. Never render a UIImage.
    func stage(in directory: URL, cloud: Bool) async throws -> StagedOriginal {
        guard resource.type != .adjustmentData || sidecar else { throw BackupProblem.companion }
        let file = directory.appendingPathComponent(UUID().uuidString)
        let options = PHAssetResourceRequestOptions()
        options.isNetworkAccessAllowed = cloud
        do {
            let writer = try ResourceWriter(file: file)
            defer { writer.close() }
            try await withTaskCancellationHandler {
                try Task.checkCancellation()
                try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                    let request = PHAssetResourceManager.default().requestData(
                        for: resource, options: options, dataReceivedHandler: { writer.append($0) }
                    ) { error in
                        if let problem = writer.failure ?? error { continuation.resume(throwing: problem) }
                        else { continuation.resume() }
                    }
                    writer.track(request)
                }
            } onCancel: { writer.cancel() }
            try Task.checkCancellation()
            return try writer.result(file)
        } catch {
            try? FileManager.default.removeItem(at: file)
            throw error
        }
    }
}

/// PhotoKit delivers data serially but cancellation can come from any queue, even before
/// requestData returns its identifier. Cancel iCloud retrieval when the phone leaves Wi-Fi.
private final class ResourceWriter: @unchecked Sendable {
    private let lock = NSLock()
    private var identifier: PHAssetResourceDataRequestID?
    private var cancelled = false
    private let stream: FileHandle
    private var hash = SHA256()
    private var length: Int64 = 0
    private(set) var failure: Error?

    init(file: URL) throws {
        try Data().write(to: file, options: [.withoutOverwriting, .completeFileProtectionUntilFirstUserAuthentication])
        stream = try FileHandle(forWritingTo: file)
    }

    func track(_ id: PHAssetResourceDataRequestID) {
        let stop = lock.withLock {
            identifier = id
            return cancelled
        }
        if stop { PHAssetResourceManager.default().cancelDataRequest(id) }
    }

    func cancel() {
        let id = lock.withLock {
            cancelled = true
            return identifier
        }
        if let id { PHAssetResourceManager.default().cancelDataRequest(id) }
    }

    func append(_ data: Data) {
        guard failure == nil else { return }
        do {
            try stream.write(contentsOf: data)
            hash.update(data: data)
            length += Int64(data.count)
        } catch {
            failure = error
            cancel()
        }
    }

    func result(_ file: URL) throws -> StagedOriginal {
        guard length > 0 else { throw BackupProblem.unavailable }
        try stream.synchronize()
        let digest = hash.finalize().map { String(format: "%02x", $0) }.joined()
        return StagedOriginal(file: file, size: length, digest: digest)
    }

    func close() { try? stream.close() }
}

struct StagedOriginal {
    let file: URL
    let size: Int64
    let digest: String

    func chunk(at offset: Int64) async throws -> (file: URL, end: Int64) {
        try Task.checkCancellation()
        let stream = try FileHandle(forReadingFrom: file)
        defer { try? stream.close() }
        try stream.seek(toOffset: UInt64(offset))
        guard let data = try stream.read(upToCount: PhotoTransfer.chunkSize), !data.isEmpty
        else { throw BackupProblem.changed }
        let chunk = file.deletingLastPathComponent().appendingPathComponent(UUID().uuidString)
        try data.write(to: chunk, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        return (chunk, offset + Int64(data.count))
    }
}

enum PhotoBackupLibrary {
    static var canRead: Bool {
        let status = PHPhotoLibrary.authorizationStatus(for: .readWrite)
        return status == .authorized || status == .limited
    }

    static func albums() async -> [BackupAlbum] {
        var albums: [BackupAlbum] = []
        PHAssetCollection.fetchAssetCollections(with: .album, subtype: .albumRegular, options: nil)
            .enumerateObjects { album, _, _ in
                albums.append(BackupAlbum(id: album.localIdentifier, title: album.localizedTitle ?? "Album"))
            }
        return albums.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
    }

    /// Reduce an existing library to missing files off the UI thread. A partial Live Photo
    /// stays pending even when the still has already been filed.
    static func pending(_ sources: [BackupSource], receipts: Set<String>) async -> (items: [BackupSource], filedFiles: Int) {
        var filedFiles = 0
        var items: [BackupSource] = []
        for source in sources {
            let missing = source.resources.filter { !receipts.contains($0.key) }
            filedFiles += source.resources.count - missing.count
            if !missing.isEmpty || source.resources.isEmpty {
                // Keep the primary descriptor when retrying an incomplete pair.
                // The controller reads its existing receipt instead of restaging the original.
                items.append(source)
            }
        }
        return (items, filedFiles)
    }

    /// Full reconciliation also catches edits and permission changes while iOS suspended the app.
    static func scan(_ options: PhotoBackupOptions, countOnly: Bool = false) async throws -> [BackupSource] {
        guard canRead else { throw BackupProblem.permission }
        let query = PHFetchOptions()
        query.includeAssetSourceTypes = [.typeUserLibrary]
        query.includeHiddenAssets = false
        query.sortDescriptors = [NSSortDescriptor(key: "creationDate", ascending: false)]
        var seen = Set<String>()
        var sources: [BackupSource] = []
        func collect(_ result: PHFetchResult<PHAsset>) throws {
            for index in 0..<result.count {
                try Task.checkCancellation()
                let asset = result.object(at: index)
                guard (asset.mediaType == .image || asset.mediaType == .video),
                      options.includes(created: asset.creationDate, video: asset.mediaType == .video),
                      seen.insert(asset.localIdentifier).inserted else { continue }
                var resources = countOnly ? [] : PHAssetResource.assetResources(for: asset).enumerated().map {
                    BackupResource(asset: asset, resource: $0.element, index: $0.offset)
                }
                // Preserve the original enumeration index in receipt keys across restarts.
                if let index = resources.firstIndex(where: { $0.resource.type == .photo || $0.resource.type == .video }),
                   index != 0 {
                    let primary = resources.remove(at: index)
                    resources.insert(primary, at: 0)
                }
                let identity = "\(asset.localIdentifier):\(asset.modificationDate?.timeIntervalSinceReferenceDate ?? 0)"
                let key = countOnly ? "" : SHA256.hash(data: Data(identity.utf8)).map { String(format: "%02x", $0) }.joined()
                sources.append(BackupSource(id: asset.localIdentifier, revision: asset.modificationDate,
                                            queueKey: key, resources: resources))
            }
        }
        if options.albumIds.isEmpty {
            try collect(PHAsset.fetchAssets(with: query))
        } else {
            let albums = PHAssetCollection.fetchAssetCollections(withLocalIdentifiers: Array(options.albumIds), options: nil)
            guard albums.count == options.albumIds.count else { throw BackupProblem.changed }
            for index in 0..<albums.count {
                try collect(PHAsset.fetchAssets(in: albums.object(at: index), options: query))
            }
        }
        return sources
    }
}
