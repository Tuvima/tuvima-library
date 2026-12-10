import Foundation

// The Watch Together calls (spec watch-together-v5, WP6). Every route already exists under `/api/v1/watch-together` (the Engine's
// WatchTogetherEndpoints). The apps have no live channel, so they poll; the answers are camelCase on the wire.

extension ClientRoutes {
    private static let togetherAPI = "/api/v1/watch-together"

    /// The invitations waiting for the signed-in person.
    public static let watchTogetherInvites = "\(togetherAPI)/invites"

    public static func watchTogetherSession(_ id: UUID) -> String { "\(togetherAPI)/sessions/\(id.uuidString.lowercased())" }
    public static func watchTogetherJoin(_ id: UUID) -> String { "\(watchTogetherSession(id))/join" }
    public static func watchTogetherDecline(_ id: UUID) -> String { "\(watchTogetherSession(id))/decline" }
    public static func watchTogetherLeave(_ id: UUID) -> String { "\(watchTogetherSession(id))/leave" }
    public static func watchTogetherControl(_ id: UUID) -> String { "\(watchTogetherSession(id))/control" }
    public static func watchTogetherReport(_ id: UUID) -> String { "\(watchTogetherSession(id))/report" }
}

extension TuvimaAPIClient {
    public func watchTogetherInvites() async throws -> [WatchTogetherInvite] {
        let list: WatchTogetherInviteList = try await get(ClientRoutes.watchTogetherInvites)
        return list.invites
    }

    public func watchTogetherSession(_ id: UUID) async throws -> WatchTogetherSession {
        try await get(ClientRoutes.watchTogetherSession(id))
    }

    public func joinWatchTogether(_ id: UUID) async throws -> WatchTogetherSession {
        try await post(ClientRoutes.watchTogetherJoin(id), json: [:])
    }

    /// Answers 204; any other success status is accepted too.
    public func declineWatchTogether(_ id: UUID) async throws {
        try await postWithoutAnswer(ClientRoutes.watchTogetherDecline(id))
    }

    public func leaveWatchTogether(_ id: UUID) async throws {
        try await postWithoutAnswer(ClientRoutes.watchTogetherLeave(id))
    }

    public func controlWatchTogether(_ id: UUID, _ request: WatchTogetherControl) async throws -> WatchTogetherSession {
        try await post(ClientRoutes.watchTogetherControl(id), json: request.body)
    }

    public func reportWatchTogether(_ id: UUID, positionSeconds: Double, isBuffering: Bool) async throws -> WatchTogetherSyncAdvice {
        try await post(
            ClientRoutes.watchTogetherReport(id),
            json: WatchTogetherReport.body(positionSeconds: positionSeconds, isBuffering: isBuffering)
        )
    }

    private func postWithoutAnswer(_ path: String) async throws {
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data("{}".utf8)
        _ = try await sendRaw(request, authenticated: true)
    }
}

/// The real calls, through the paired client. A call never throws: a refusal and "could not reach the Engine" are answers.
public struct WatchTogetherEngine: WatchTogetherServing {
    private let api: TuvimaAPIClient

    public init(api: TuvimaAPIClient) { self.api = api }

    public func invites() async -> WatchTogetherCall<[WatchTogetherInvite]> {
        await answer { try await api.watchTogetherInvites() }
    }

    public func session(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession> {
        await answer { try await api.watchTogetherSession(id) }
    }

    public func join(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession> {
        await answer { try await api.joinWatchTogether(id) }
    }

    public func decline(_ id: UUID) async -> WatchTogetherCall<Void> {
        await answer { try await api.declineWatchTogether(id) }
    }

    public func leave(_ id: UUID) async -> WatchTogetherCall<Void> {
        await answer { try await api.leaveWatchTogether(id) }
    }

    public func control(_ id: UUID, _ request: WatchTogetherControl) async -> WatchTogetherCall<WatchTogetherSession> {
        await answer { try await api.controlWatchTogether(id, request) }
    }

    public func report(_ id: UUID, positionSeconds: Double, isBuffering: Bool) async -> WatchTogetherCall<WatchTogetherSyncAdvice> {
        await answer { try await api.reportWatchTogether(id, positionSeconds: positionSeconds, isBuffering: isBuffering) }
    }

    /// Runs one call and turns what it throws into the answer the room reads.
    private func answer<Value>(_ work: () async throws -> Value) async -> WatchTogetherCall<Value> {
        do {
            return .ok(try await work())
        } catch TuvimaClientError.http(let status, let body) {
            return WatchTogetherCalls.fromHTTP(status: status, body: body)
        } catch is CancellationError {
            return .down("Cancelled")
        } catch {
            // No connection, a sign-out or profile switch that raced a poll, or an answer this app cannot read: nothing for the person
            // to read, and the next poll tries again.
            return .down(error.localizedDescription)
        }
    }
}
