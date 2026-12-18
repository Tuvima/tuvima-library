import Foundation
import TuvimaCore

/// The suspended app may disappear between an accepted PUT and its reply. When there's no
/// continuation left, the next scan recovers the authoritative offset via the idempotent POST.
@MainActor
final class PhotoBackupTransport: NSObject, URLSessionDataDelegate {
    static let identifier = "com.tuvima.library.Tuvima.photo-chunks"
    static let shared = PhotoBackupTransport()
    private var finishedEvents: (() -> Void)?
    private var continuations: [Int: CheckedContinuation<PhotoTransfer, Error>] = [:]
    private var bodies: [Int: Data] = [:]

    private lazy var session: URLSession = {
        let config = URLSessionConfiguration.background(withIdentifier: Self.identifier)
        config.sessionSendsLaunchEvents = true
        config.httpShouldSetCookies = false
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.timeoutIntervalForResource = 10 * 60
        return URLSession(configuration: config, delegate: self, delegateQueue: .main)
    }()

    func reattach(completion: @escaping () -> Void) {
        finishedEvents = completion
        _ = session
    }

    func cancelOutstanding() async {
        for task in await session.allTasks where continuations[task.taskIdentifier] == nil {
            task.cancel()
        }
    }

    func upload(_ request: URLRequest, file: URL) async throws -> PhotoTransfer {
        try Task.checkCancellation()
        let task = session.uploadTask(with: request, fromFile: file)
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                continuations[task.taskIdentifier] = continuation
                task.resume()
            }
        } onCancel: {
            task.cancel()
        }
    }

    // URLSession's delegate queue is explicitly the main queue. Keep replies in order.
    nonisolated func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        MainActor.assumeIsolated {
            let id = dataTask.taskIdentifier
            guard continuations[id] != nil else { return }
            guard (bodies[id]?.count ?? 0) + data.count <= 65536 else { dataTask.cancel(); return }
            bodies[id, default: Data()].append(data)
        }
    }

    nonisolated func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        MainActor.assumeIsolated {
            let id = task.taskIdentifier
            guard let continuation = continuations.removeValue(forKey: id) else { return }
            let data = bodies.removeValue(forKey: id) ?? Data()
            continuation.resume(with: Result {
                if let error { throw error }
                guard let response = task.response as? HTTPURLResponse,
                      response.url == task.originalRequest?.url else { throw URLError(.badServerResponse) }
                guard (200...299).contains(response.statusCode) else {
                    throw TuvimaClientError.http(response.statusCode, "")
                }
                return try PhotoTransfer.decode(data)
            })
        }
    }

    nonisolated func urlSessionDidFinishEvents(forBackgroundURLSession session: URLSession) {
        MainActor.assumeIsolated {
            let finish = finishedEvents
            finishedEvents = nil
            finish?()
        }
    }
}
