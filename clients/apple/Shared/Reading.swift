import Foundation

public struct ReadingManifest: Codable, Equatable, Sendable {
    public let hash, format, title, sha256: String
    public let author: String?
    public let days: Int
    public let bytes: Int64

    public static func supports(_ entity: String) -> Bool {
        ["book", "comicissue", "comic"].contains(entity.lowercased())
    }

    public func fits(available: Int64) -> Bool {
        bytes > 0 && bytes <= min(available, 256 * 1024 * 1024) && days > 0 &&
        ["epub", "pdf", "cbz"].contains(format) && !hash.isEmpty && hash.utf8.count <= 256 &&
        hash.utf8.allSatisfy { (45...57).contains($0) && $0 != 47 || (65...90).contains($0) || (97...122).contains($0) || $0 == 95 } &&
        sha256.utf8.count == 64 && sha256.utf8.allSatisfy { (48...57).contains($0) || (97...102).contains($0) }
    }
}

public struct BookPoint: Codable, Equatable, Sendable {
    public var page: Int?
    public var cfi: String?
    public init(page: Int? = nil, cfi: String? = nil) { self.page = page; self.cfi = cfi }
    enum CodingKeys: String, CodingKey { case page, cfi }
    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        cfi = try values.decodeIfPresent(String.self, forKey: .cfi)
        page = (try? values.decode(Int.self, forKey: .page)) ?? (try? values.decode(String.self, forKey: .page)).flatMap(Int.init)
    }
    var fields: [String: Any] {
        if let page { return ["page": page] }
        return ["cfi": cfi ?? ""]
    }
}

public struct BookNote: Codable, Equatable, Sendable, Identifiable {
    public let id: UUID
    public let point: BookPoint
    public let text: String
    public var pending = true
    public init(point: BookPoint, text: String) { id = UUID(); self.point = point; self.text = text }
}

public struct BookResume: Decodable, Sendable {
    let contentHash: String?
    let revision: Int64
    let progressConflictPending: Bool?
    let extendedProperties: BookPoint?
    let progressPct: Double?
    static let empty = BookResume(contentHash: nil, revision: 0, progressConflictPending: false,
                                  extendedProperties: nil, progressPct: nil)
}

public struct BookJournal: Codable, Equatable, Sendable {
    public let manifest: ReadingManifest
    public var notes: [BookNote] = []
    public private(set) var revision: Int64 = 0
    public private(set) var point: BookPoint?
    public private(set) var pending: UUID?
    public private(set) var review = false
    var percent: Double = 0
    var recorded = Date()

    public var hasEdits: Bool { pending != nil || notes.contains { $0.pending } }
    public init(_ manifest: ReadingManifest) { self.manifest = manifest }
    public mutating func turn(to position: BookPoint, percent: Double) {
        point = position
        self.percent = min(100, max(0, percent))
        recorded = Date()
        pending = UUID()
    }

    public mutating func apply(_ response: BookResume, sent: BookJournal) {
        guard sent.manifest == manifest, sent.revision == revision, response.revision >= revision else { return }
        guard response.contentHash == manifest.hash, response.progressConflictPending != true else {
            if response.contentHash != nil || response.progressConflictPending == true {
                review = true
                if response.progressConflictPending == true && pending == sent.pending { pending = nil }
            }
            return
        }
        if let id = sent.pending {
            guard let saved = response.extendedProperties, saved == sent.point,
                  (response.progressPct == 100) == (sent.percent == 100) else { review = true; return }
            if pending == id { pending = nil }
        } else {
            guard pending == nil, response.revision > revision, let place = response.extendedProperties,
                  place.cfi != nil || place.page != nil else { return }
            point = place
        }
        revision = response.revision
        review = false
    }
}

extension TuvimaAPIClient {
    private func bookPath(_ asset: UUID) -> String { "/api/v1/offline-reading/\(asset.uuidString)" }

    public func publication(_ asset: UUID) async throws -> ReadingManifest {
        try await get(bookPath(asset))
    }

    public func bookRequest(_ asset: UUID, manifest: ReadingManifest) async throws -> URLRequest {
        guard manifest.fits(available: .max) else { throw TuvimaClientError.invalidServer }
        return try await authorizedRequest(path: bookPath(asset) + "/file?hash=" + manifest.hash)
    }

    public func sendBookNote(_ asset: UUID, hash: String, note: BookNote) async throws {
        var json = note.point.fields
        json["text"] = note.text
        json["id"] = note.id.uuidString
        json["hash"] = hash
        struct Receipt: Decodable {}
        let _: Receipt = try await post(bookPath(asset) + "/notes", json: json)
    }

    public func bookProgress(_ asset: UUID, journal: BookJournal) async throws -> BookResume {
        let path = ClientRoutes.progress(asset)
        guard let id = journal.pending, let position = journal.point else {
            do { return try await get(path, keys: .convertFromSnakeCase) }
            catch TuvimaClientError.http(404, _) { return .empty }
        }
        var fields = position.fields
        fields["media_kind"] = "reading"
        fields["reader"] = position.page == nil ? "foliate" : "page"
        fields["reader_session_id"] = id.uuidString
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "expected_content_hash": journal.manifest.hash, "expected_revision": journal.revision,
            "offline": true, "client_timestamp": OfflineLogic.formatIsoUtc(journal.recorded),
            "progress_pct": journal.percent, "extended_properties": fields
        ] as [String: Any])
        return try await send(request, authenticated: true, keys: .convertFromSnakeCase)
    }
}
