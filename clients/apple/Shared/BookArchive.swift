import Foundation
import zlib

// Read only named entries in memory. Never extract paths, load external resources or run markup.
public struct BookArchive {
    private struct Entry {
        let start, length, size, method, check: Int
    }
    private let bytes: Data
    private var entries: [String: Entry] = [:]
    private static var invalid: TuvimaClientError { .invalidServer }

    public init(bytes: Data) throws {
        self.bytes = bytes
        func word(_ at: Int) -> Int { Int(bytes[at]) | Int(bytes[at + 1]) << 8 }
        func number(_ at: Int) -> Int { word(at) | word(at + 2) << 16 }
        guard bytes.startIndex == 0, bytes.count >= 22 else { throw Self.invalid }
        let end = bytes.count - 22
        guard let footer = stride(from: end, through: max(0, end - 65535), by: -1).first(where: {
            number($0) == 0x06054b50 && $0 + word($0 + 20) == end
        }), number(footer + 4) == 0, (1...10000).contains(word(footer + 10)) else { throw Self.invalid }
        let central = number(footer + 16)
        var offset = central
        for _ in 0..<word(footer + 10) {
            guard offset + 46 <= footer, number(offset) == 0x02014b50, word(offset + 8) & 1 == 0 else { throw Self.invalid }
            let local = number(offset + 42), nameEnd = offset + 46 + word(offset + 28)
            guard nameEnd <= footer, local + 30 <= central, number(local) == 0x04034b50,
                  let name = String(data: bytes[(offset + 46)..<nameEnd], encoding: .utf8),
                  name.utf8.count <= 1024, entries[name] == nil else { throw Self.invalid }
            let start = local + 30 + word(local + 26) + word(local + 28)
            let length = number(offset + 20)
            guard start + length <= central else { throw Self.invalid }
            entries[name] = Entry(start: start, length: length, size: number(offset + 24),
                                  method: word(offset + 10), check: number(offset + 16))
            offset = nameEnd + word(offset + 30) + word(offset + 32)
        }
    }

    public func data(_ name: String, limit: Int = 16 * 1024 * 1024) throws -> Data {
        guard let entry = entries[name], entry.size > 0, entry.size <= limit else { throw Self.invalid }
        let source = bytes[entry.start..<(entry.start + entry.length)]
        let result: Data
        if entry.method == 0, entry.length == entry.size {
            result = Data(source)
        } else if entry.method == 8 {
            var output = Data(count: entry.size)
            var stream = z_stream()
            guard inflateInit2_(&stream, -15, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)) == Z_OK else { throw Self.invalid }
            defer { inflateEnd(&stream) }
            let status = source.withUnsafeBytes { (input: UnsafeRawBufferPointer) in
                output.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
                    stream.next_in = UnsafeMutablePointer(mutating: input.bindMemory(to: UInt8.self).baseAddress)
                    stream.avail_in = UInt32(entry.length)
                    stream.next_out = buffer.bindMemory(to: UInt8.self).baseAddress
                    stream.avail_out = UInt32(entry.size)
                    return inflate(&stream, Z_FINISH)
                }
            }
            guard status == Z_STREAM_END, stream.total_out == entry.size else { throw Self.invalid }
            result = output
        } else { throw Self.invalid }
        let sum = result.withUnsafeBytes { (buffer: UnsafeRawBufferPointer) in
            crc32(0, buffer.bindMemory(to: UInt8.self).baseAddress, UInt32(buffer.count))
        }
        guard sum == entry.check else { throw Self.invalid }
        return result
    }

    public func comic() throws -> [String] {
        let names = entries.keys.sorted()
        let width = names[0].prefix(while: { $0.isNumber }).count
        guard (1...10).contains(width) else { throw Self.invalid }
        for (index, name) in names.enumerated() {
            let stem = String(format: "%0*d", width, index + 1)
            guard [stem + ".jpg", stem + ".png"].contains(name.lowercased()) else { throw Self.invalid }
        }
        return names
    }

    public func chapters() throws -> [ReadingLeaf] {
        var remaining = 12 * 1024 * 1024
        func parse(_ name: String, spine: Int = 0) throws -> BookMarkup {
            let source = try data(name, limit: min(remaining, 1024 * 1024))
            remaining -= source.count
            guard let text = String(data: source, encoding: .utf8), !text.utf8.contains(0) else { throw Self.invalid }
            let clean = text.replacingOccurrences(of: "<!DOCTYPE html>", with: "")
            guard !clean.localizedCaseInsensitiveContains("<!doctype"), !clean.localizedCaseInsensitiveContains("<!entity") else {
                throw Self.invalid
            }
            let parser = XMLParser(data: Data(clean.utf8))
            let reader = BookMarkup()
            reader.spineIndex = spine
            parser.shouldProcessNamespaces = true
            parser.shouldResolveExternalEntities = false
            parser.delegate = reader
            guard parser.parse(), parser.parserError == nil else { throw Self.invalid }
            reader.flush()
            return reader
        }
        guard let path = try parse("META-INF/container.xml").package else { throw Self.invalid }
        let opf = try parse(path)
        var leaves: [ReadingLeaf] = []
        for (index, item) in opf.spine.enumerated() {
            guard let id = item else { continue }
            guard let href = opf.items[id], let decoded = href.removingPercentEncoding, !decoded.contains(":"),
                  !decoded.hasPrefix("/") else { throw Self.invalid }
            let folder = (path as NSString).deletingLastPathComponent
            let file = (folder.isEmpty ? decoded : folder + "/" + decoded).split(separator: "/").filter { $0 != "." }
            guard !file.contains("..") else { throw Self.invalid }
            leaves += try parse(file.joined(separator: "/"), spine: index + 1).leaves
            guard leaves.count <= 10000 else { throw Self.invalid }
        }
        guard !leaves.isEmpty else { throw Self.invalid }
        return leaves
    }
}

public struct ReadingLeaf: Sendable {
    public let text: String
    public let blocks: [String]
    public var point: BookPoint { BookPoint(cfi: "epubcfi(" + blocks[0] + ")") }

    public func contains(_ point: BookPoint) -> Bool {
        guard let cfi = point.cfi, cfi.hasPrefix("epubcfi("), cfi.hasSuffix(")"), !cfi.contains(",") else { return false }
        let path = String(cfi.dropFirst(8).dropLast()).replacingOccurrences(of: #"\[[^\]]*\]"#, with: "", options: .regularExpression)
        return blocks.contains { path == $0 || path.hasPrefix($0 + "/") || $0.hasPrefix(path + "/") }
    }
}

private final class BookMarkup: NSObject, XMLParserDelegate {
    var package: String?
    var items: [String: String] = [:]
    var spine: [String?] = []
    var spineIndex = 0
    var leaves: [ReadingLeaf] = []
    private var children = [0], path: [Int] = []
    private var hidden: Int?, block: Int?
    private var text = "", buffer = ""
    private var blocks: [String] = []

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?,
                qualifiedName: String?, attributes attrs: [String: String] = [:]) {
        if path.count >= 64 { parser.abortParsing(); return }
        children[children.count - 1] += 2
        path.append(children.last!)
        children.append(0)
        if spineIndex == 0 {
            if name == "rootfile", package == nil { package = attrs["full-path"] }
            if name == "item", attrs["media-type"] == "application/xhtml+xml", let id = attrs["id"] { items[id] = attrs["href"] }
            if name == "itemref" { spine.append(attrs["linear"] == "no" ? nil : attrs["idref"]) }
            return
        }
        guard hidden == nil else { return }
        if ["head", "script", "style", "svg", "template", "noscript"].contains(name) ||
            attrs["hidden"] != nil || attrs["aria-hidden"] == "true" {
            hidden = path.count
        } else if path.count >= 3, path[1] == 4, block == nil,
                  !["section", "article", "div", "main", "blockquote"].contains(name) {
            block = path.count
        }
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) {
        if hidden == nil && block != nil { text += string }
    }

    func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
        if hidden == path.count { hidden = nil }
        if block == path.count {
            let paragraph = text.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
            if !paragraph.isEmpty {
                if buffer.count + paragraph.count > 1800 { flush() }
                blocks.append("/6/\(spineIndex * 2)!" + path.dropFirst().map { "/\($0)" }.joined())
                if !buffer.isEmpty { buffer += "\n\n" }
                buffer += paragraph
            }
            text = ""
            block = nil
        }
        children.removeLast()
        path.removeLast()
    }

    func flush() {
        if !blocks.isEmpty { leaves.append(ReadingLeaf(text: buffer, blocks: blocks)) }
        buffer = ""
        blocks = []
    }
}
