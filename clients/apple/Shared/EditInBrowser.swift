import Foundation

// "Edit in browser" in the "..." menu of a title's Details page (spec `ios-apps` D4 and WP-A5): the app has no editor of
// its own, so it opens the Dashboard in the browser on that title's own page, where the Dashboard's "..." menu has its
// Edit. The link is only the page: it never opens the editor, and nothing about a sign-in travels with it (no Engine route
// hands the app's sign-in to a browser, so the browser uses its own). A Kids profile has no such row. Ported from the
// Android phone app (`EditInBrowser.kt`). Pure rules; nothing here opens anything.

public enum EditInBrowser {
    /// The menu row's words (mock sheet screen 3).
    public static let label = "Edit in browser"

    public static let noBrowser = "No browser app was found on this device to open the Dashboard."

    /// Whether the menu offers it at all: a Kids profile may not. `treatAsKids` is the shell's fail-closed answer, so
    /// the row never flashes for a child's profile while the profile list is still loading.
    public static func isOffered(treatAsKids: Bool) -> Bool { !treatAsKids }

    /// The Dashboard page of a title, or nil when the page has none the Dashboard can open: a podcast, an id that is not
    /// a Library id, an episode whose show is not known (the Dashboard opens an episode through its show), or a server
    /// address that is not a web address.
    public static func pageURL(serverAddress: String?, entityType: String, id: String, showID: String? = nil) -> String? {
        guard let base = base(of: serverAddress) else { return nil }
        let type = entityType.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "-", with: "")
            .replacingOccurrences(of: "_", with: "")
            .lowercased()
        let cleanID = String(id.trimmingCharacters(in: .whitespacesAndNewlines).prefix { $0 != "?" && $0 != "#" })
        if type.isEmpty || type.contains("podcast") || !isLibraryID(cleanID) { return nil }
        // An episode has no page of its own: the Dashboard opens its show on that episode.
        if type == "tvepisode" {
            guard let show = showID?.trimmingCharacters(in: .whitespacesAndNewlines), isLibraryID(show) else { return nil }
            return "\(base)/details/tvshow/\(show)?episode=\(cleanID)"
        }
        return "\(base)/details/\(type)/\(cleanID)"
    }

    /// The address without a trailing slash, only when it is a web address.
    static func base(of serverAddress: String?) -> String? {
        guard var trimmed = serverAddress?.trimmingCharacters(in: .whitespacesAndNewlines) else { return nil }
        while trimmed.hasSuffix("/") { trimmed.removeLast() }
        let lower = trimmed.lowercased()
        guard lower.hasPrefix("http://") || lower.hasPrefix("https://"), let scheme = trimmed.range(of: "://"),
              !trimmed[scheme.upperBound...].trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
        return trimmed
    }

    private static func isLibraryID(_ value: String) -> Bool {
        // `UUID(uuidString:)` accepts exactly the 8-4-4-4-12 hexadecimal form.
        value.count == 36 && UUID(uuidString: value) != nil
    }
}
