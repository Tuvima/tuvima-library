import Foundation

public struct BeaconSessions: Decodable, Sendable {
    public let profileId: UUID
    public let devices: [BeaconDevice]
}

public struct BeaconDevice: Decodable, Sendable, Identifiable {
    public struct Item: Decodable, Sendable { public let title: String? }
    public let deviceId: String
    public let deviceName: String?
    public let client: String
    public let assetId: UUID
    public let playbackState: String
    public let positionSeconds: Double
    public let durationSeconds: Double?
    public let item: Item?
    public var id: String { deviceId }
    public var active: Bool { ["playing", "paused"].contains(playbackState) && positionSeconds >= 0 }
    public func matches(_ other: Self) -> Bool {
        active && deviceId == other.deviceId && assetId == other.assetId
    }
    func request(profile: UUID, reveal: UUID?) -> [String: Any] {
        var body: [String: Any] = ["profile": profile.uuidString, "device": deviceId]
        if let reveal { body["reveal"] = reveal.uuidString }
        return body
    }
}

public struct BeaconLens: Decodable, Sendable {
    public struct Scene: Decodable, Sendable {
        public struct Evidence: Decodable, Sendable {
            public let kind, name, line: String
        }
        public let name, line: String
        public let speaker, performer: String?
        public let connections, earlier: [Evidence]
    }
    public let scene: Scene?
    public struct Position: Decodable, Sendable {
        public let kind: String
        public let number: Int?
        public let seconds: Double?
        public let device, recorded: String?
    }
    public let position: Position?
    public let work: UUID?
    public struct Guide: Decodable, Sendable {
        public let collection, target: UUID
        public let name, title, note: String
    }
    public let initialGuide: UUID?
    public let guides: [Guide]?
    public let cast: [String]?
    public struct Article: Decodable, Sendable {
        public let introduction, aliases, reference: String
    }
    public struct Link: Decodable, Sendable {
        public let article: Article?
        public let id, from, to: UUID
        public let name, label, target, reference: String
        public let forward: Bool
        public var text: String { [name, label, target].joined(separator: " ") }
    }
    public struct Mark: Decodable, Sendable { public let category, label: String }
    public let source, mode: String
    public let links: [Link]
    public let marks: [Mark]?
    public let hidden: [UUID]
    public let detail: Link?
}

public struct BeaconTitle: Decodable, Sendable {
    public let kind: String?
    public struct People: Decodable, Sendable {
        public struct Person: Decodable, Sendable { public let name: String }
        public let characters: [Person]
    }
    public let title: String
    public let workId: UUID
    public let cast: [String]
    public let whosHere: People
}

extension TuvimaAPIClient {
    public func beaconLookup(_ work: UUID, binding: ProfileBinding, kind: String, number: Int?) async throws -> BeaconLens {
        guard binding == profileBinding else { throw CancellationError() }
        var source: [String: Any] = ["kind": kind, "byWork": true]
        if let number { source["number"] = number }
        let lens: BeaconLens = try await post("/api/v1/companion/lens/" + work.uuidString,
            json: ["profile": binding.profileID.uuidString, "device": "", "source": source])
        guard binding == profileBinding, lens.work == work, lens.position != nil else { throw CancellationError() }
        return lens
    }

    public func beaconTitle(_ work: UUID, binding: ProfileBinding) async throws -> BeaconTitle {
        guard binding == profileBinding else { throw CancellationError() }
        let title: BeaconTitle = try await get("/api/v1/companion/context?workId=" + work.uuidString)
        guard binding == profileBinding, title.workId == work else { throw CancellationError() }
        return title
    }

    public func beaconDevices(_ binding: ProfileBinding) async throws -> [BeaconDevice] {
        guard binding == profileBinding else { throw CancellationError() }
        let response: BeaconSessions = try await get("/api/v1/companion/devices")
        guard binding == profileBinding, response.profileId == binding.profileID else { throw CancellationError() }
        return response.devices.filter { $0.active }
    }

    public func beaconLens(_ device: BeaconDevice, binding: ProfileBinding, reveal: UUID?) async throws -> BeaconLens {
        guard binding == profileBinding, device.active else { throw CancellationError() }
        let lens: BeaconLens = try await post("/api/v1/companion/lens/" + device.assetId.uuidString,
            json: device.request(profile: binding.profileID, reveal: reveal))
        guard binding == profileBinding else { throw CancellationError() }
        return lens
    }
}
