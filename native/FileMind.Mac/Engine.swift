import Foundation
import AppKit

struct Asset: Decodable, Identifiable {
    let id: Int
    let name, path, kind: String
    let size: Int64
    let has_thumb: Bool
    var url: URL { URL(fileURLWithPath: path) }
}
struct Page: Decodable { let files: [Asset]; let total: Int? }
struct Folder: Decodable, Identifiable {
    let path: String
    let files: Int
    let covers: [Int]
    let latest: Double
    var id: String { path }
}
struct Root: Decodable, Identifiable { let id, indexed, errors: Int; let path: String }
struct Sample: Decodable { let id: Int }
struct Space: Decodable, Identifiable { let id, count: Int; let name: String; let smart: Bool; let cover: [Sample] }
struct DiscoveryGroup: Decodable, Identifiable {
    let key, title: String
    let count: Int
    let sample: [Sample]
    var id: String { key }
}
struct Discover: Decodable { let groups: [DiscoveryGroup]; let building: Bool }
struct Matches: Decodable { let exact, visual: [[Asset]] }
struct Model: Decodable { let ready, running: Bool; let done, total: Double; let error, device: String? }
struct Status: Decodable { let running: Bool; let done, total, errors: Int; let phase, message: String }
struct Problem: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

final class Engine {
    static let shared = Engine()
    private let token = UUID().uuidString
    private let session = URLSession(configuration: .ephemeral)
    private var child: Process?
    private var port = 0
    let home = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("File Mind")
    func start() async throws {
        stop()
        let base = Bundle.main.resourceURL!.appendingPathComponent("engine")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        let log = home.appendingPathComponent("engine.log")
        FileManager.default.createFile(atPath: log.path, contents: nil)
        let process = Process()
        process.executableURL = base.appendingPathComponent("python/bin/python3.12")
        process.arguments = ["-I", "-B", base.appendingPathComponent("engine.py").path]
        var env = ProcessInfo.processInfo.environment
        env["FILEMIND_TOKEN"] = token
        env["FILEMIND_DATA"] = home.appendingPathComponent("data").path
        env["FILEMIND_MODELS"] = home.appendingPathComponent("models").path
        env["FILEMIND_PARENT"] = String(ProcessInfo.processInfo.processIdentifier)
        env["FILEMIND_ACCEL"] = UserDefaults.standard.bool(forKey: "cpu") ? "cpu" : "mlx"
        process.environment = env
        process.currentDirectoryURL = home
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = try FileHandle(forWritingTo: log)
        try process.run()
        child = process
        try? pipe.fileHandleForWriting.close()
        for try await line in pipe.fileHandleForReading.bytes.lines {
            guard let number = Int(line), (1...65535).contains(number) else { continue }
            port = number
            Task.detached { while !pipe.fileHandleForReading.availableData.isEmpty {} }
            return
        }
        throw Problem("Engine could not start. See \(log.path)")
    }
    func stop() {
        if let child, child.isRunning { child.terminate() }
        child = nil
        port = 0
    }
    func request(_ path: String, query: [String:String] = [:], body: [String:Any]? = nil) throws -> URLRequest {
        guard port > 0 else { throw Problem("Engine unavailable") }
        var url = URLComponents()
        url.scheme = "http"
        url.host = "127.0.0.1"
        url.port = port
        url.path = "/api/" + path
        if !query.isEmpty { url.queryItems = query.map { URLQueryItem(name: $0.key, value: $0.value) } }
        guard let endpoint = url.url else { throw URLError(.badURL) }
        var req = URLRequest(url: endpoint, timeoutInterval: 180)
        req.setValue(token, forHTTPHeaderField: "X-FileMind-Token")
        if let body {
            req.httpMethod = "POST"
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = try JSONSerialization.data(withJSONObject: body)
        }
        return req
    }
    func data(_ path: String, query: [String:String] = [:], body: [String:Any]? = nil) async throws -> Data {
        let (data, response) = try await session.data(for: request(path, query: query, body: body))
        guard (response as? HTTPURLResponse)?.statusCode == 200 else {
            let detail = (try? JSONSerialization.jsonObject(with: data)) as? [String:Any]
            throw Problem(detail?["detail"] as? String ?? "Could not load \(path)")
        }
        return data
    }
    func load<T: Decodable>(_ path: String, query: [String:String] = [:], body: [String:Any]? = nil) async throws -> T {
        try JSONDecoder().decode(T.self, from: await data(path, query: query, body: body))
    }
}

final class Delegate: NSObject, NSApplicationDelegate {
    func applicationWillTerminate(_ notification: Notification) { Engine.shared.stop() }
}
