import SwiftUI
import PDFKit
import TuvimaCore

private enum BookPages: @unchecked Sendable {
    case text([ReadingLeaf])
    case comic(BookArchive, [String])
    case pdf(PDFDocument)

    static func load(_ url: URL, _ manifest: ReadingManifest) throws -> BookPages {
        guard try BookTransfer.verified(url, manifest) else { throw TuvimaClientError.invalidServer }
        if manifest.format == "pdf" {
            guard let doc = PDFDocument(url: url), !doc.isLocked, doc.pageCount > 0 else { throw TuvimaClientError.invalidServer }
            return .pdf(doc)
        }
        let archive = try BookArchive(bytes: Data(contentsOf: url, options: .mappedIfSafe))
        if manifest.format == "cbz" { return .comic(archive, try archive.comic()) }
        return .text(try archive.chapters())
    }

    var count: Int {
        switch self {
        case .text(let leaves): return leaves.count
        case .comic(_, let files): return files.count
        case .pdf(let doc): return doc.pageCount
        }
    }

    func point(_ index: Int) -> BookPoint {
        if case .text(let leaves) = self { return leaves[index].point }
        return BookPoint(page: index + 1)
    }

    func position(_ point: BookPoint, note: Bool = false) -> Int? {
        if case .text(let leaves) = self {
            if note { return leaves.lastIndex { $0.contains(point) } }
            return leaves.firstIndex { $0.contains(point) }
        }
        guard let page = point.page, (1...count).contains(page) else { return nil }
        return page - 1
    }
}

struct OfflineBookView: View {
    @ObservedObject var manager: OfflineDownloadManager
    let held: DownloadRecord
    @Environment(\.dismiss) private var dismiss
    @State private var pages: BookPages?
    @State private var index = 0
    @State private var problem: String?
    @State private var notebook = false
    @State private var draft = ""
    @State private var query = ""
    @State private var results: [String] = []

    var body: some View {
        NavigationStack {
            VStack {
                if let journal = manager.journal(for: held) {
                    if let problem { Text(problem).foregroundStyle(.secondary) }
                    if let pages {
                        if journal.review { Text("Review saved positions in Library.").font(.caption) }
                        content(pages).id(index).frame(maxWidth: .infinity, maxHeight: .infinity)
                        HStack {
                            Button("Previous") { turn(pages, index - 1) }.disabled(index == 0)
                            Spacer()
                            Text("\(index + 1) / \(pages.count)").monospacedDigit()
                            Spacer()
                            if index + 1 == pages.count {
                                Button("Finish") { turn(pages, index, finished: true); dismiss() }
                            } else {
                                Button("Next") { turn(pages, index + 1) }
                            }
                        }.padding()
                    } else if problem == nil { ProgressView() }
                } else { Text("This download is no longer available.") }
            }
            .navigationTitle(held.title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() } }
                ToolbarItem(placement: .primaryAction) {
                    Button("Lens & notes") { notebook = true }.disabled(pages == nil)
                }
            }
            .sheet(isPresented: $notebook) {
                if let pages, let journal = manager.journal(for: held) { notes(pages, journal) }
            }
        }
        .task {
            guard let journal = manager.journal(for: held) else { dismiss(); return }
            do {
                let url = try manager.openBook(held)
                let loaded = try await Task.detached(priority: .userInitiated) {
                    try BookPages.load(url, journal.manifest)
                }.value
                guard !Task.isCancelled, manager.journal(for: held) != nil else { return }
                if let point = journal.point {
                    if let saved = loaded.position(point) { index = saved }
                    else { problem = "Saved position unavailable. Showing the start." }
                }
                pages = loaded
            } catch { problem = "Cannot open this copy. Check the format and download again." }
        }
        .task {
            guard let expiry = held.expiresAt else { dismiss(); return }
            while expiry > Date() {
                do { try await Task.sleep(for: .seconds(min(60, expiry.timeIntervalSinceNow))) }
                catch { return }
            }
            dismiss()
        }
        .onChange(of: manager.records) { _, _ in if manager.journal(for: held) == nil { dismiss() } }
        .onDisappear { if manager.readingCopy == held.fileName { manager.readingCopy = nil } }
    }

    private func turn(_ pages: BookPages, _ to: Int, finished: Bool = false) {
        index = to
        results = []
        query = ""
        problem = nil
        manager.editBook(held) { $0.turn(to: pages.point(to), percent: finished ? 100 : Double(to) * 100 / Double(pages.count)) }
    }

    @ViewBuilder private func content(_ pages: BookPages) -> some View {
        switch pages {
        case .text(let leaves):
            ScrollView { Text(leaves[index].text).textSelection(.enabled).padding().frame(maxWidth: .infinity, alignment: .leading) }
        case .pdf(let doc):
            if let page = doc.page(at: index) { SingleBookPage(page: page) }
        case .comic(let archive, let files):
            if let bytes = try? archive.data(files[index]), let image = UIImage(data: bytes),
               image.size.width * image.size.height <= 32000000 {
                Image(uiImage: image).resizable().scaledToFit().accessibilityLabel("Comic page \(index + 1)")
            } else { Text("Page unavailable") }
        }
    }

    private func notes(_ pages: BookPages, _ journal: BookJournal) -> some View {
        NavigationStack {
            List {
                if case .text(let leaves) = pages {
                    Section("Offline Lens") {
                        TextField("Name or phrase", text: $query).onChange(of: query) { _, _ in results = [] }
                        Button("Find earlier mentions") {
                            let term = query.trimmingCharacters(in: .whitespacesAndNewlines)
                            let hits = leaves.indices.prefix(index).filter { leaves[$0].text.localizedCaseInsensitiveContains(term) }
                            let chosen = hits.count > 1 ? [hits.first!, hits.last!] : hits
                            results = ["Earlier pages with mentions: \(hits.count)"] + chosen.map { i in
                                let text = leaves[i].text
                                let start = text.range(of: term, options: .caseInsensitive)?.lowerBound ?? text.startIndex
                                return "Page \(i + 1) · " + text[start...].prefix(120)
                            }
                        }.disabled(!(2...80).contains(query.trimmingCharacters(in: .whitespacesAndNewlines).count))
                        ForEach(results, id: \.self) { Text($0) }
                    }
                }
                Section("Private note on this page") {
                    TextField("Note", text: $draft, axis: .vertical)
                    Button("Save note") {
                        manager.editBook(held) { $0.notes.append(BookNote(point: pages.point(index), text: draft)) }
                        draft = ""
                    }.disabled(draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || draft.utf16.count > 1000)
                }
                Section("Notes on this device through here") {
                    ForEach(journal.notes) { note in
                        if let at = pages.position(note.point, note: true), at <= index {
                            Text("Page \(at + 1) · \(note.text)")
                            if note.pending { Text("Waiting to sync").font(.caption) }
                        }
                    }
                }
            }.navigationTitle("Lens & notes").toolbar { Button("Done") { notebook = false } }
        }
    }
}

private struct SingleBookPage: UIViewRepresentable {
    let page: PDFPage
    func makeUIView(context: Context) -> PDFView {
        let view = PDFView()
        let doc = PDFDocument()
        if let copy = page.copy() as? PDFPage { doc.insert(copy, at: 0) }
        view.document = doc
        view.autoScales = true
        return view
    }
    func updateUIView(_ view: PDFView, context: Context) {}
}
