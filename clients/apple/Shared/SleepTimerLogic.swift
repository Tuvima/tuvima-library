import Foundation

// The audiobook Sleep timer: four lengths, End of chapter (with timed chapters) and a custom length. It runs on this
// device only. The clock is passed in so the timing is checked without a device.

public enum SleepTimer: Equatable, Sendable {
    case off
    case after(Date)
    /// Pauses when chapter `number` (counted from 1) ends at `endSeconds` of the book.
    case endOfChapter(number: Int, endSeconds: Double)
}

public struct SleepChoice: Equatable, Identifiable, Sendable {
    public var id: String { key }
    public let key: String
    public let label: String
}

public enum SleepTimerRules {
    public static let presetMinutes = [15, 30, 45, 60]
    public static let endOfChapterKey = "end-of-chapter"
    public static let customKey = "custom"
    public static let plusFive = "+5 minutes"
    public static let cancel = "Cancel timer"
    public static let runningNote = "Playback will pause automatically."
    /// The longest custom length: 12 hours.
    public static let maximumCustomMinutes = 720

    public static func choices(hasChapters: Bool) -> [SleepChoice] {
        var list = presetMinutes.map { SleepChoice(key: String($0), label: "\($0) min") }
        if hasChapters { list.append(SleepChoice(key: endOfChapterKey, label: "End of chapter")) }
        list.append(SleepChoice(key: customKey, label: "Custom duration…"))
        return list
    }

    public static func after(minutes: Int, now: Date) -> SleepTimer {
        (1...maximumCustomMinutes).contains(minutes) ? .after(now.addingTimeInterval(Double(minutes) * 60)) : .off
    }

    public static func parseCustomMinutes(_ text: String) -> Int? {
        Int(text.trimmingCharacters(in: .whitespaces)).flatMap { (1...maximumCustomMinutes).contains($0) ? $0 : nil }
    }

    public static func endOfChapter(_ chapters: [PlayerChapter], position: Double, duration: Double?) -> SleepTimer {
        guard !chapters.isEmpty else { return .off }
        let at = Chapters.index(chapters, position: position)
        guard let end = Chapters.end(chapters, index: at, duration: duration) else { return .off }
        return .endOfChapter(number: at + 1, endSeconds: end)
    }

    /// A new timer at what is left plus five minutes; with none timed it starts five minutes.
    public static func addingFive(_ timer: SleepTimer, now: Date) -> SleepTimer {
        if case .after(let ends) = timer { return .after(max(ends, now).addingTimeInterval(300)) }
        return .after(now.addingTimeInterval(300))
    }

    public static func isDue(_ timer: SleepTimer, now: Date, position: Double) -> Bool {
        switch timer {
        case .off: false
        case .after(let ends): now >= ends
        case .endOfChapter(_, let end): position >= end - 0.25
        }
    }

    /// "14:32" for the time left.
    public static func clock(_ timer: SleepTimer, now: Date) -> String? {
        guard case .after(let ends) = timer else { return nil }
        return PlayerText.time(max(0, ends.timeIntervalSince(now)).rounded(.up))
    }

    /// The panel's lead line while a timer runs.
    public static func lead(_ timer: SleepTimer, now: Date) -> String? {
        switch timer {
        case .off: nil
        case .after: "Stopping in \(clock(timer, now: now) ?? "0:00")"
        case .endOfChapter(let number, _): "Stopping at the end of chapter \(number)"
        }
    }

    /// The small label on the tool while a timer runs.
    public static func badge(_ timer: SleepTimer, now: Date) -> String? {
        switch timer {
        case .off: nil
        case .after: clock(timer, now: now)
        case .endOfChapter: "End of chapter"
        }
    }

    /// An End of chapter timer belongs to one book: another item drops it. A timed one carries on.
    public static func afterItemChange(_ timer: SleepTimer, from previous: UUID?, to next: UUID?) -> SleepTimer {
        if case .endOfChapter = timer, previous != next { return .off }
        return timer
    }
}
