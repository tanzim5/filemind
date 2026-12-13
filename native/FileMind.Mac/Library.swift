import SwiftUI
import QuickLook
import ServiceManagement

enum SectionID: String, CaseIterable {
    case library = "Library", folders = "Folders", discover = "Discover", duplicates = "Duplicates"
    var symbol: String {
        switch self {
        case .library: "photo.stack"
        case .folders: "folder"
        case .discover: "sparkles"
        case .duplicates: "square.on.square"
        }
    }
}
struct Scope: Hashable {
    let label, key, value: String
}

@MainActor final class Library: ObservableObject {
    let api = Engine.shared
    @Published var section: SectionID? = .library
    @Published var scope: Scope?
    @Published var model: Model?
    @Published var status: Status?
    @Published var roots: [Root] = []
    @Published var assets: [Asset] = []
    @Published var folders: [Folder] = []
    @Published var groups: [DiscoveryGroup] = []
    @Published var spaces: [Space] = []
    @Published var matches: Matches?
    @Published var query = ""
    @Published var order = "mtime"
    @Published var kind = ""
    @Published var error: String?
    @Published var preview: URL?
    @Published var busy = false
    @Published var more = false
    @Published var recent = UserDefaults.standard.stringArray(forKey: "history") ?? []
    @Published var size = 205.0
    private var pageTask: Task<Void, Never>?
    private var monitor: Task<Void, Never>?
    private var generation = 0

    func begin() {
        monitor?.cancel()
        monitor = Task {
            do {
                try await api.start()
                try await refresh()
                poll()
            } catch { self.error = error.localizedDescription }
        }
    }

    func refresh() async throws {
        model = try await api.load("model")
        if model?.ready == true {
            roots = try await api.load("roots")
            spaces = try await api.load("projects")
            reload()
        }
    }

    func poll() {
        monitor = Task {
            do {
                var wasRunning = false
                var tick = 0
                while !Task.isCancelled {
                    if model?.ready != true {
                        guard model?.running == true else { return }
                        try await Task.sleep(for: .seconds(1))
                        try await refresh()
                        continue
                    }
                    status = try await api.load("status")
                    if status?.phase == "error" { throw Problem(status?.message ?? "Indexing failed") }
                    let running = status?.running == true
                    if (wasRunning && !running) || (running && tick % 5 == 0 && query.isEmpty && section == .library) {
                        roots = try await api.load("roots")
                        if !busy { reload() }
                    }
                    wasRunning = running
                    tick += 1
                    try await Task.sleep(for: .seconds(running ? 2 : 20))
                }
            } catch { if !Task.isCancelled { self.error = error.localizedDescription } }
        }
    }

    func action(_ path: String, _ body: [String:Any] = [:]) {
        Task {
            do {
                _ = try await api.data(path, body: body)
                monitor?.cancel()
                try await refresh()
                poll()
            } catch { self.error = error.localizedDescription }
        }
    }

    func choose() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.prompt = "Add folder"
        if panel.runModal() == .OK, let url = panel.url { action("roots", ["path":url.path]) }
    }

    func search() {
        query = query.trimmingCharacters(in: .whitespacesAndNewlines)
        if !query.isEmpty {
            recent = [query] + recent.filter { $0 != query }.prefix(11)
            UserDefaults.standard.set(recent, forKey:"history")
        }
        scope = nil
        section = .library
        reload()
    }

    func navigate(_ page: SectionID?, to destination: Scope? = nil) {
        query = ""
        kind = ""
        scope = destination
        section = page
        reload()
    }

    func reload(append: Bool = false, rescan: Bool = false) {
        guard model?.ready == true else { return }
        pageTask?.cancel()
        generation += 1
        let stamp = generation
        busy = true
        more = false
        pageTask = Task {
            defer { if stamp == generation { busy = false } }
            do {
                switch section {
                case .folders where scope == nil:
                    let result: [Folder] = try await api.load("directories")
                    try Task.checkCancellation()
                    folders = result
                case .discover where scope == nil:
                    repeat {
                        let result: Discover = try await api.load("discover")
                        try Task.checkCancellation()
                        groups = result.groups
                        if !result.building { break }
                        try await Task.sleep(for: .seconds(3))
                    } while !Task.isCancelled
                case .duplicates:
                    let result: Matches = try await api.load("duplicates", query: ["rescan":String(rescan)])
                    try Task.checkCancellation()
                    matches = result
                default:
                    let offset = append ? assets.count : 0
                    let page: Page
                    if query.isEmpty {
                        var args = ["offset":String(offset), "limit":"120", "sort":order]
                        if let scope { args[scope.key] = scope.value }
                        if !kind.isEmpty { args["kind"] = kind }
                        page = try await api.load("files", query:args)
                    } else {
                        var body: [String:Any] = ["q":query, "contextual":true, "limit":120, "offset":offset,
                            "utc_offset_min":TimeZone.current.secondsFromGMT()/60]
                        if !kind.isEmpty { body["kinds"] = [kind] }
                        page = try await api.load("search", body:body)
                    }
                    try Task.checkCancellation()
                    assets = append ? assets + page.files : page.files
                    more = !page.files.isEmpty && (page.total.map { assets.count < $0 } ?? (page.files.count == 120))
                }
            } catch { if !Task.isCancelled { self.error = error.localizedDescription } }
        }
    }
}

struct Thumbnail: View {
    let id: Int?
    var symbol = "doc"
    @State private var image: NSImage?
    private static let cache: NSCache<NSNumber, NSImage> = {
        let c = NSCache<NSNumber, NSImage>()
        c.totalCostLimit = 96 * 1024 * 1024
        return c
    }()
    var body: some View {
        Color.secondary.opacity(0.09).aspectRatio(1.45, contentMode: .fit)
            .overlay {
                if let image { Image(nsImage:image).resizable().scaledToFill() }
                else { Image(systemName:symbol).font(.largeTitle).foregroundStyle(.secondary) }
            }.clipShape(RoundedRectangle(cornerRadius:8))
            .task(id:id) {
                image = nil
                guard let id else { return }
                let key = NSNumber(value:id)
                if let cached = Self.cache.object(forKey:key) { image = cached; return }
                guard let data = try? await Engine.shared.data("thumb/\(id)"),
                      !Task.isCancelled, let picture = NSImage(data:data) else { return }
                Self.cache.setObject(picture, forKey:key, cost:Int(picture.size.width * picture.size.height * 4))
                image = picture
            }
    }
}
