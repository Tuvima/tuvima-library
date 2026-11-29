import SwiftUI
import TuvimaCore
import UIKit

/// Decoded pictures kept while the app runs, so moving back does not download them again.
final class TVImageCache: @unchecked Sendable {
    static let shared = TVImageCache()
    private let cache = NSCache<NSString, UIImage>()

    private init() { cache.countLimit = 300 }

    func image(for key: String) -> UIImage? { cache.object(forKey: key as NSString) }
    func store(_ image: UIImage, for key: String) { cache.setObject(image, forKey: key as NSString) }
    func removeAll() { cache.removeAllObjects() }
}

/// A picture from the person's own server, fetched with this television's sign-in. An address that names another host is
/// never asked for (the sign-in goes nowhere else); anything that cannot be shown leaves the placeholder.
func tvPicture(_ path: String?, api: TuvimaAPIClient?, photo: Bool = false) async -> UIImage? {
    guard let api, let path = ClientRoutes.serverPicturePath(path), !path.isEmpty else { return nil }
    let key = "\(api.origin.absoluteString)|\(await api.currentProfileID?.uuidString ?? "")|\(path)"
    if let cached = TVImageCache.shared.image(for: key) { return cached }
    do {
        let data = photo ? try await api.fetchPhotoData(path: path) : try await api.fetchData(path: path)
        guard let image = UIImage(data: data) else { return nil }
        TVImageCache.shared.store(image, for: key)
        return image
    } catch {
        // A missing picture is not worth an error: the tile keeps its placeholder.
        return nil
    }
}

struct TVArtwork: View {
    @EnvironmentObject private var model: TVAppModel
    let path: String?
    var photo = false
    @State private var image: UIImage?

    var body: some View {
        LinearGradient(
            colors: [Color(red: 0.227, green: 0.290, blue: 0.439), Color(red: 0.110, green: 0.137, blue: 0.220)],
            startPoint: .topLeading, endPoint: .bottomTrailing
        )
        .overlay {
            if let image { Image(uiImage: image).resizable().scaledToFill() }
        }
        .clipped()
        .accessibilityHidden(true)
        .task(id: path) { image = await tvPicture(path, api: model.api, photo: photo) }
    }
}
