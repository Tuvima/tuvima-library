import Foundation

// The Watch Together chat calls (spec watch-together-v5, WP9 and WP10). Every route already exists under `/api/v1/watch-together`
// (the Engine's WatchTogetherChatEndpoints): the status, the switch, the seat ticket and the first-use card with this profile's answer.
// Chat text is not one of them: it goes straight to Tuvima Social over the seat's WebSocket address.

extension ClientRoutes {
    /// GET the status, POST `{ "on": bool }` to turn chat on or off.
    public static func watchTogetherChat(_ id: UUID) -> String { "\(watchTogetherSession(id))/chat" }
    /// POST: a fresh seat ticket for the caller.
    public static func watchTogetherChatSeat(_ id: UUID) -> String { "\(watchTogetherSession(id))/chat/seat" }
    /// GET the card's wording and this profile's answer, PUT `{ "agreed": bool }` to set or clear it.
    public static let watchTogetherChatCard = "/api/v1/watch-together/chat/card"
}

extension TuvimaAPIClient {
    public func watchTogetherChatStatus(_ id: UUID) async throws -> WatchTogetherChatStatus {
        try await get(ClientRoutes.watchTogetherChat(id))
    }

    public func setWatchTogetherChat(_ id: UUID, on: Bool) async throws -> WatchTogetherChatStatus {
        try await post(ClientRoutes.watchTogetherChat(id), json: ["on": on])
    }

    public func watchTogetherChatSeat(_ id: UUID) async throws -> WatchTogetherChatSeat {
        try await post(ClientRoutes.watchTogetherChatSeat(id), json: [:])
    }

    public func watchTogetherChatCard() async throws -> WatchTogetherChatCard {
        try await get(ClientRoutes.watchTogetherChatCard)
    }

    public func setWatchTogetherChatCardAgreed(_ agreed: Bool) async throws -> WatchTogetherChatCard {
        var request = URLRequest(url: try resolve(ClientRoutes.watchTogetherChatCard))
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["agreed": agreed])
        return try await send(request, authenticated: true)
    }
}

/// The real calls, through the paired client. A call never throws: a refusal and "could not reach the Engine" are answers.
public struct WatchTogetherChatEngine: WatchTogetherChatServing {
    private let api: TuvimaAPIClient

    public init(api: TuvimaAPIClient) { self.api = api }

    public func status(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatStatus> {
        await answer { try await api.watchTogetherChatStatus(session) }
    }

    public func setChat(_ session: UUID, on: Bool) async -> WatchTogetherCall<WatchTogetherChatStatus> {
        await answer { try await api.setWatchTogetherChat(session, on: on) }
    }

    public func seat(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatSeat> {
        await answer { try await api.watchTogetherChatSeat(session) }
    }

    public func card() async -> WatchTogetherCall<WatchTogetherChatCard> {
        await answer { try await api.watchTogetherChatCard() }
    }

    public func setCardAgreed(_ agreed: Bool) async -> WatchTogetherCall<WatchTogetherChatCard> {
        await answer { try await api.setWatchTogetherChatCardAgreed(agreed) }
    }

    private func answer<Value>(_ work: () async throws -> Value) async -> WatchTogetherCall<Value> {
        do {
            return .ok(try await work())
        } catch TuvimaClientError.http(let status, let body) {
            return WatchTogetherCalls.fromChatHTTP(status: status, body: body)
        } catch is CancellationError {
            return .down("Cancelled")
        } catch {
            // No connection, a sign-out that raced a poll, or an answer this app cannot read: chat is simply unavailable for now.
            return .down(error.localizedDescription)
        }
    }
}
