import Foundation

/// A phone assignment has its own lifetime. The active browsing profile is deliberately absent.
public struct PhotoBackupState: Decodable, Sendable {
    public typealias Profile = DeviceProfile

    public let profiles: [Profile]
    public let profileId: UUID?
    public let defaultProfileId: UUID?
    public let revision: Int64
    public let confirmed: Bool
    public let deviceId: UUID

    public func profile(_ id: UUID?) -> Profile? { profiles.first { $0.id == id } }

    /// An eligible list of length one doesn't imply a household of one.
    public var suggestion: Profile? { profile(profileId ?? defaultProfileId) }

    /// A clear or reassignment must not silently give the next person the phone's history.
    public func initialOptions(previous: PhotoBackupBinding?, now: Date) -> PhotoBackupOptions {
        var options = PhotoBackupOptions()
        if previous != nil || profileId != nil || revision > 0 { options.cutoff = now }
        return options
    }

    public func binding(origin: URL) -> PhotoBackupBinding? {
        guard confirmed, let owner = profile(profileId) else { return nil }
        return PhotoBackupBinding(origin: origin, device: deviceId, owner: owner.id, revision: revision)
    }
}

public struct PhotoBackupBinding: Codable, Equatable, Sendable {
    public let origin: URL
    public let device: UUID
    public let owner: UUID
    public let revision: Int64
}

public struct PhotoBackupOptions: Codable, Equatable, Sendable {
    public var wifiOnly = true
    public var chargingOnly = false
    public var videos = true
    public var downloadFromCloud = false
    public var albumIds: Set<String> = []
    public var cutoff: Date?

    public init() {}

    public func includes(created: Date?, video: Bool) -> Bool {
        guard videos || !video else { return false }
        guard let cutoff else { return true }
        return created.map { $0 >= cutoff } ?? false
    }
}

public struct PhotoTransfer: Decodable, Sendable {
    public struct Result: Decodable, Sendable {
        public let itemId: UUID
        public let outcome: String
    }

    public let id: UUID
    public let offset: Int64
    public let complete: Bool
    public let result: Result?
    public let sha256: String?

    public static let chunkSize = 4 * 1024 * 1024

    /// Trust only an acknowledged byte boundary, even if URLSession reports success.
    public func validate(size: Int64, digest: String, session: UUID? = nil, expected: Int64? = nil) throws {
        guard size > 0, (0...size).contains(offset),
              session == nil || id == session,
              expected == nil || expected == offset,
              complete == (result != nil) else { throw URLError(.badServerResponse) }
        if let result {
            guard offset == size, digest.utf8.count == 64, sha256 == digest,
                  ["filed", "duplicate"].contains(result.outcome),
                  result.itemId.uuidString != "00000000-0000-0000-0000-000000000000"
            else { throw URLError(.badServerResponse) }
        }
    }

    public static func decode(_ data: Data) throws -> PhotoTransfer {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(PhotoTransfer.self, from: data)
    }
}

extension TuvimaAPIClient {
    private static let backupPath = "/api/v1/view/backup"
    private static let transfersPath = "/api/v1/view/transfers"

    public func backupState() async throws -> PhotoBackupState {
        let request = URLRequest(url: try resolve(Self.backupPath), cachePolicy: .reloadIgnoringLocalCacheData)
        return try await send(request, authenticated: true, keys: .convertFromSnakeCase)
    }

    public func confirmBackup(owner: UUID, revision: Int64, pin: String?) async throws -> PhotoBackupState {
        var request = URLRequest(url: try resolve(Self.backupPath))
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        var body: [String: Any] = ["profile_id": owner.uuidString, "revision": revision]
        if let pin { body["pin"] = pin }
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        return try await send(request, authenticated: true, keys: .convertFromSnakeCase)
    }

    public func resumeBackup(
        binding: PhotoBackupBinding, name: String, size: Int64, sha256: String
    ) async throws -> PhotoTransfer {
        guard origin == binding.origin else { throw TuvimaClientError.invalidServer }
        return try await post(Self.transfersPath, json: [
            "file_name": name, "total_bytes": size, "sha256": sha256,
            "revision": binding.revision, "profile_id": binding.owner.uuidString,
        ], keys: .convertFromSnakeCase)
    }

    public func backupChunkRequest(_ transfer: PhotoTransfer, wifiOnly: Bool) async throws -> URLRequest {
        let path = "\(Self.transfersPath)/\(transfer.id.uuidString)?offset=\(transfer.offset)"
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "PUT"
        request.allowsCellularAccess = !wifiOnly
        request.allowsExpensiveNetworkAccess = !wifiOnly
        request.allowsConstrainedNetworkAccess = !wifiOnly
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        request.setValue("Bearer \(try await accessToken())", forHTTPHeaderField: "Authorization")
        return request
    }

    public func finishBackup(_ id: UUID) async throws -> PhotoTransfer {
        var request = URLRequest(url: try resolve("\(Self.transfersPath)/\(id.uuidString)/complete"))
        request.httpMethod = "POST"
        return try await send(request, authenticated: true, keys: .convertFromSnakeCase)
    }
}
