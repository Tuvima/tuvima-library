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
        var body: [String: Any] = ["profile": profile.uuidString, "seconds": positionSeconds]
        if let durationSeconds, durationSeconds > 0, positionSeconds <= durationSeconds {
            body["percent"] = positionSeconds / durationSeconds * 100
        }
        if let reveal { body["reveal"] = reveal.uuidString }
        return body
    }
}

public struct BeaconLens: Decodable, Sendable {
    public struct Link: Decodable, Sendable {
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

extension TuvimaAPIClient {
    public func beaconDevices(_ binding: ProfileBinding) async throws -> [BeaconDevice] {
        guard binding == profileBinding else { throw CancellationError() }
        let response: BeaconSessions = try await get("/api/v1/companion/devices")
        guard binding == profileBinding, response.profileId == binding.profileID else { throw CancellationError() }
        return response.devices.filter { $0.active }
    }

    public func beaconLens(_ device: BeaconDevice, binding: ProfileBinding, reveal: UUID?) async throws -> BeaconLens {
        guard binding == profileBinding, device.active else { throw CancellationError() }
        let lens: BeaconLens = try await post("/api/v1/me/lens/" + device.assetId.uuidString,
            json: device.request(profile: binding.profileID, reveal: reveal))
        guard binding == profileBinding else { throw CancellationError() }
        return lens
    }
}
