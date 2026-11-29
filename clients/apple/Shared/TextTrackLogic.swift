import Foundation

// Lyrics and subtitles as text: reading an LRC or plain lyrics file, reading WebVTT or SRT cues for the subtitle
// overlay (the system player cannot show the Engine's sidecar files itself), and choosing the starting tracks.

public struct LyricLine: Equatable, Sendable {
    /// Set for a synced line only.
    public let atSeconds: Double?
    public let text: String
}

public struct Lyrics: Equatable, Sendable {
    public let synced: Bool
    public let lines: [LyricLine]

    public static let heading = "Lyrics"
    public static let looking = "Looking for lyrics…"
    public static let none = "There are no lyrics for this song yet."
    public static let notLoaded = "The lyrics could not be loaded."
    public static let resumeFollowing = "Resume following"
    public static let selectLine = "Select a line to jump to that moment."

    public var chip: String { synced ? "Synced" : "Unsynced" }

    /// "Synced lyrics · LRCLIB".
    public func footer(source: String?) -> String {
        PlayerText.join([synced ? "Synced lyrics" : "Unsynced lyrics", source]) ?? ""
    }

    /// The last timed line at or before the position; nil before the first line or when not synced.
    public func currentIndex(at position: Double) -> Int? {
        guard synced else { return nil }
        return lines.lastIndex { ($0.atSeconds ?? .infinity) <= position }
    }

    /// Lines with times make the file synced (a line with several stamps appears at each; word stamps are dropped).
    /// A file with no timed line is plain words, without its tag lines.
    public static func parse(_ content: String) -> Lyrics {
        let raw = content.replacingOccurrences(of: "\u{FEFF}", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")
        var timed: [(Double, Int, String)] = []
        var plain: [LyricLine] = []
        let stamp = /\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]/
        for line in raw {
            let stamps: [Double] = line.matches(of: stamp).map { match in
                let fraction = match.3.map { Double("0.\($0)") ?? 0 } ?? 0
                return (Double(match.1) ?? 0) * 60 + (Double(match.2) ?? 0) + fraction
            }
            let words = line.replacing(stamp, with: "")
                .replacing(/<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>/, with: "")
                .split(whereSeparator: \.isWhitespace).joined(separator: " ")
            if !stamps.isEmpty {
                for at in stamps { timed.append((at, timed.count, words)) }
            } else if !words.isEmpty && words.wholeMatch(of: /\[[A-Za-z#]+:[^\]]*\]/) == nil {
                plain.append(LyricLine(atSeconds: nil, text: words))
            }
        }
        if timed.isEmpty { return Lyrics(synced: false, lines: plain) }
        let ordered = timed.sorted { $0.0 == $1.0 ? $0.1 < $1.1 : $0.0 < $1.0 }
        return Lyrics(synced: true, lines: ordered.map { LyricLine(atSeconds: $0.0, text: $0.2) })
    }
}

public struct SubtitleCue: Equatable, Sendable {
    public let start: Double
    public let end: Double
    public let text: String
}

public enum SubtitleCues {
    /// Reads WebVTT or SubRip: every block with a "start --> end" line, its styling tags removed.
    public static func parse(_ content: String) -> [SubtitleCue] {
        let text = content.replacingOccurrences(of: "\u{FEFF}", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        var cues: [SubtitleCue] = []
        var lines = text.components(separatedBy: "\n")[...]
        while let line = lines.popFirst() {
            let parts = line.components(separatedBy: "-->")
            guard parts.count == 2, let start = seconds(parts[0]),
                  let end = seconds(parts[1].split(separator: " ").first.map(String.init) ?? "") else { continue }
            var words: [String] = []
            while let next = lines.first, !next.trimmingCharacters(in: .whitespaces).isEmpty {
                words.append(clean(next))
                lines = lines.dropFirst()
            }
            let body = words.filter { !$0.isEmpty }.joined(separator: "\n")
            if !body.isEmpty && end > start { cues.append(SubtitleCue(start: start, end: end, text: body)) }
        }
        return cues.sorted { $0.start < $1.start }
    }

    /// "01:02:03.400", "02:03,400" or "03.4".
    private static func seconds(_ stamp: String) -> Double? {
        let parts = stamp.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
            .split(separator: ":").map { Double($0) }
        guard !parts.isEmpty, parts.count <= 3, parts.allSatisfy({ $0 != nil }) else { return nil }
        return parts.reduce(0) { $0 * 60 + ($1 ?? 0) }
    }

    private static func clean(_ line: String) -> String {
        line.replacing(/<[^>]*>/, with: "").replacing(/\{\\[^}]*\}/, with: "")
            .replacingOccurrences(of: "&lt;", with: "<").replacingOccurrences(of: "&gt;", with: ">")
            .replacingOccurrences(of: "&nbsp;", with: " ").replacingOccurrences(of: "&amp;", with: "&")
            .trimmingCharacters(in: .whitespaces)
    }

    /// The text on screen at a position (cues that overlap show together); nil between cues.
    public static func text(_ cues: [SubtitleCue], at position: Double) -> String? {
        let shown = cues.filter { $0.start <= position && position < $0.end }.map(\.text)
        return shown.isEmpty ? nil : shown.joined(separator: "\n")
    }
}

// MARK: Choosing tracks

public enum TrackLanguage {
    private static let aliases: [String: String] = {
        var map = ["fre": "fra", "ger": "deu", "chi": "zho", "dut": "nld", "gre": "ell", "cze": "ces", "rum": "ron"]
        let codes = "en:eng ja:jpn fr:fra de:deu es:spa it:ita pt:por ru:rus zh:zho ko:kor ar:ara hi:hin nl:nld sv:swe pl:pol tr:tur he:heb el:ell da:dan fi:fin no:nor cs:ces uk:ukr th:tha vi:vie id:ind hu:hun ro:ron"
        for pair in codes.split(separator: " ") {
            let two = pair.split(separator: ":")
            map[String(two[0])] = String(two[1])
        }
        let names = "english:eng japanese:jpn french:fra german:deu spanish:spa italian:ita portuguese:por russian:rus chinese:zho korean:kor arabic:ara hindi:hin dutch:nld swedish:swe polish:pol turkish:tur hebrew:heb greek:ell danish:dan finnish:fin norwegian:nor czech:ces ukrainian:ukr thai:tha vietnamese:vie indonesian:ind hungarian:hun romanian:ron"
        for pair in names.split(separator: " ") {
            let two = pair.split(separator: ":")
            map[String(two[0])] = String(two[1])
        }
        return map
    }()

    /// A track's code (eng) and a wanted code or name (en, English) are the same language.
    public static func matches(_ track: String?, _ wanted: String?) -> Bool {
        guard let a = normalise(track), let b = normalise(wanted) else { return false }
        return a == b
    }

    private static func normalise(_ value: String?) -> String? {
        guard let base = value?.trimmingCharacters(in: .whitespaces).split(whereSeparator: { "-_ ".contains($0) }).first
        else { return nil }
        let code = base.lowercased()
        return aliases[code] ?? code
    }
}

public enum SubtitleChoice {
    public static let off = "off"

    /// What to remember after the person picked a row. A track with no language keeps what was remembered.
    public static func remember(language: String?, previous: String?) -> String? {
        let clean = language?.trimmingCharacters(in: .whitespaces)
        return clean?.isEmpty == false && clean?.lowercased() != "und" ? clean : previous
    }

    /// The subtitles a video starts with: the person's last choice, else the profile's preference, else none. A
    /// remembered language this video does not carry means no subtitles, never another language. Returns the index
    /// into `tracks`.
    public static func starting(
        remembered: String?, prefs: PlayerPreferences?, audioLanguage: String?, tracks: [PlayerSubtitleTrack]
    ) -> Int? {
        let usable = tracks.indices.filter { tracks[$0].deliveryUrl != nil }
        if remembered == off { return nil }
        if let remembered {
            return usable.first { TrackLanguage.matches(tracks[$0].language, remembered) && tracks[$0].isForced != true }
                ?? usable.first { TrackLanguage.matches(tracks[$0].language, remembered) }
        }
        guard let prefs else { return nil }
        let wanted = prefs.subtitleLanguage
        switch prefs.subtitleMode?.lowercased() {
        case "always": break
        case "auto": if TrackLanguage.matches(audioLanguage, wanted) { return nil }
        default: return nil
        }
        return usable.first { TrackLanguage.matches(tracks[$0].language, wanted) && tracks[$0].isForced != true }
            ?? usable.first { TrackLanguage.matches(tracks[$0].language, wanted) }
            ?? usable.first { tracks[$0].isDefault == true }
            ?? usable.first
    }
}

/// How subtitles look on this device (the Subtitle appearance panel).
public enum SubtitleAppearance {
    public static let styles = ["Default", "Large text", "High contrast"]
    public static let backgrounds = ["None", "Shadow", "Box"]

    public static func style(_ prefs: PlayerPreferences?, _ device: PlayerDeviceChoices) -> String {
        if let chosen = device.subtitleStyle, styles.contains(chosen) { return chosen }
        let size = prefs?.subtitleSize?.lowercased() ?? ""
        return size == "large" || size == "extralarge" ? styles[1] : styles[0]
    }

    public static func background(_ prefs: PlayerPreferences?, _ device: PlayerDeviceChoices) -> String {
        if let chosen = device.subtitleBackground, backgrounds.contains(chosen) { return chosen }
        return prefs?.subtitleBackground == true ? "Box" : "None"
    }

    /// The text size as a fraction of the picture height.
    public static func sizeFraction(style: String, profileSize: String?) -> Double {
        switch style == styles[1] ? "large" : profileSize?.lowercased() {
        case "small": 0.045
        case "large": 0.07
        case "extralarge", "extra large": 0.09
        default: 0.0533
        }
    }
}
