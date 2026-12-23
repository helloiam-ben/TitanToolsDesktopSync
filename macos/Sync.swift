import Foundation
import Security
import CryptoKit

enum SyncError: LocalizedError {
    case message(String)
    var errorDescription: String? {
        if case let .message(text) = self { return text }
        return nil
    }
}

struct Profile: Codable, Identifiable, Equatable {
    let id: String
    let name: String
}

struct UploadFiles: Decodable {
    let snapshotAt: Int64
    let recipes: String?
    let skills: [SkillReport]
    let loot: String?
}

struct Pairing: Codable, Equatable {
    let path: String
    let owner: String
    let includeGuildCache: Bool
}

struct RecipeResult: Codable {
    struct Skip: Codable { let character: String; let profession: Int; let reason: String }
    let saved: Int
    let unchanged: Int
    let held: Int
    let skipped: [Skip]
}

struct SkillReport: Codable {
    let character: String
    let profession: Int
    let skill: Int
    let max: Int
    let seen: Int64
}

struct SkillResult: Codable {
    let saved: Int
    let unchanged: Int
    let skipped: [RecipeResult.Skip]
}

struct LootResult: Codable {
    let added: Int
    let duplicates: Int
    let recovered: Int?
    let dismissed: Int?
}

struct SyncReport: Codable {
    var recipe: RecipeResult?
    var skills: SkillResult?
    var loot: LootResult?
    var checkError: String?
    var recipeError: String?
    var skillError: String?
    var lootError: String?
    var recipeTime: Date?
    var skillTime: Date?
    var lootTime: Date?
    var recipeHash: String?
    var skillHash: String?
    var lootHash: String?
    var snapshotAt: Int64?
    var lastCheck: Date?
    var lastSuccessfulCheck: Date?
    var checkedNoChanges: Bool?
    var lastUpload: Date? { [recipeTime, skillTime, lootTime].compactMap { $0 }.max() }
    var lastSuccess: Date? { lastSuccessfulCheck ?? lastUpload }

    var lines: [String] {
        var lines = [String]()
        if let lastCheck {
            let detail = checkedNoChanges == true ? " · No changes to upload" : ""
            lines.append("Last check " + lastCheck.formatted(date: .numeric, time: .shortened) + detail)
        }
        if let checkError { lines.append(checkError) }
        if let recipeError { lines.append("Recipes: " + recipeError) }
        if let recipe {
            lines.append("\(recipe.saved) recipe lists saved · \(recipe.unchanged) unchanged")
            lines += recipe.skipped.map { "\($0.character) · profession \($0.profession) · \($0.reason)" }
        }
        if let skillError { lines.append("Profession skills: " + skillError) }
        if let skills {
            lines.append("\(skills.saved) skill reports saved · \(skills.unchanged) unchanged")
            lines += skills.skipped.map { "\($0.character) · profession \($0.profession) · \($0.reason)" }
        }
        if let lootError { lines.append("Loot: " + lootError) }
        if let loot {
            lines.append("\(loot.added) loot awards added · \(loot.duplicates) already on the Tracker")
            if let recovered = loot.recovered, recovered > 0 {
                lines.append("\(recovered) previously submitted loot awards also synced")
            }
            if let dismissed = loot.dismissed, dismissed > 0 {
                lines.append("\(dismissed) loot awards previously dismissed")
            }
        }
        return lines.isEmpty ? ["No sync report yet."] : lines
    }
}

enum DeviceKey {
    static func isValid(_ key: String) -> Bool {
        key.range(of: #"\Atitan_recipe_[A-Za-z0-9_-]{43}\z"#, options: .regularExpression) != nil
    }

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "au.com.titan-guild.desktopsync",
         kSecAttrAccount as String: "tracker-device-key",
         kSecAttrSynchronizable as String: false]
    }

    static func read() throws -> String? {
        var attributes = query
        attributes[kSecReturnData as String] = true
        attributes[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(attributes as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        try check(status)
        return (result as? Data).flatMap { String(data: $0, encoding: .utf8) }
    }

    static func save(_ key: String) throws {
        let value = Data(key.utf8)
        let changes = [kSecValueData as String: value]
        let status = SecItemUpdate(query as CFDictionary, changes as CFDictionary)
        if status == errSecItemNotFound {
            var attributes = query
            attributes[kSecValueData as String] = value
            try check(SecItemAdd(attributes as CFDictionary, nil))
        } else {
            try check(status)
        }
    }

    static func wipe() throws {
        let status = SecItemDelete(query as CFDictionary)
        if status != errSecItemNotFound { try check(status) }
    }

    private static func check(_ status: OSStatus) throws {
        guard status == errSecSuccess else {
            throw SyncError.message("Desktop Sync could not access the macOS Keychain (\(status)).")
        }
    }
}

private final class ExportProcess: @unchecked Sendable {
    private let lock = NSLock()
    private var process: Process?
    private var cancelled = false

    func run(_ arguments: [String]) throws -> Data {
        guard let executable = Bundle.main.url(forAuxiliaryExecutable: "TitanToolsExport") else {
            throw SyncError.message("The Desktop Sync app bundle is missing its exporter.")
        }
        let child = Process()
        let output = Pipe(), errors = Pipe()
        child.executableURL = executable
        child.arguments = arguments
        child.standardOutput = output
        child.standardError = errors
        child.standardInput = FileHandle.nullDevice
        lock.lock()
        do {
            if cancelled { throw CancellationError() }
            try child.run()
            process = child
            lock.unlock()
        } catch {
            lock.unlock()
            throw error
        }
        let result = output.fileHandleForReading.readDataToEndOfFile()
        let stderr = errors.fileHandleForReading.readDataToEndOfFile()
        child.waitUntilExit()
        lock.lock()
        process = nil
        let stopped = cancelled
        lock.unlock()
        if stopped { throw CancellationError() }
        guard child.terminationStatus == 0 else {
            let message = String(decoding: stderr.prefix(512), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
            throw SyncError.message(message.isEmpty ? "The TitanTools save export failed." : message)
        }
        guard result.count <= 4_194_304 else { throw SyncError.message("The TitanTools export exceeds the size limit.") }
        return result
    }

    func cancel() {
        lock.lock()
        cancelled = true
        if let process, process.isRunning { process.terminate() }
        lock.unlock()
    }

    static func read<T: Decodable>(_ type: T.Type, arguments: [String]) async throws -> T {
        let child = ExportProcess()
        return try await withTaskCancellationHandler {
            let worker = Task.detached { try child.run(arguments) }
            let data = try await worker.value
            try Task.checkCancellation()
            return try JSONDecoder().decode(type, from: data)
        } onCancel: {
            child.cancel()
        }
    }
}

private final class NoRedirects: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

enum Tracker {
    typealias Transport = (URLRequest) async throws -> (Data, HTTPURLResponse)

    static let devicePage = URL(string: "https://forever.titan-guild.com.au/#profession-sync")!
    private static let recipes = URL(string: "https://forever.titan-guild.com.au/api/profession-sync")!
    private static let skills = recipes.appendingPathComponent("skills")
    private static let loot = recipes.appendingPathComponent("loot-history")
    private static let fingerprintVersion = "guild-sync-1\n"
    private static let session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.httpShouldSetCookies = false
        config.urlCache = nil
        config.urlCredentialStorage = nil
        config.timeoutIntervalForRequest = 20
        config.timeoutIntervalForResource = 45
        return URLSession(configuration: config, delegate: NoRedirects(), delegateQueue: nil)
    }()

    static func profiles(at path: String) async throws -> [Profile] {
        try await ExportProcess.read([Profile].self, arguments: ["profiles", path])
    }

    static func verify(_ key: String) async throws {
        _ = try await request(loot, key: key, expected: 204, transport: network)
    }

    private struct Upload: Encodable { let text: String; let snapshotAt: Int64? }
    private struct SkillUpload: Encodable { let reports: [SkillReport] }

    static func sync(pairing: Pairing, key: String, previous: SyncReport) async throws -> SyncReport {
        let data = try await ExportProcess.read(UploadFiles.self,
            arguments: ["export", pairing.path, pairing.owner, pairing.includeGuildCache ? "guild" : "owned"])
        return try await sync(data: data, key: key, previous: previous, transport: network)
    }

    static func sync(data: UploadFiles, key: String, previous: SyncReport, transport: Transport) async throws -> SyncReport {
        var report = previous
        var uploaded = false
        report.checkError = nil
        if let text = data.recipes {
            let hash = fingerprint(text)
            let previousWasIncomplete = (report.recipe?.held ?? 0) > 0 || report.recipe?.skipped.isEmpty == false
            if report.recipeHash != hash || report.recipeError != nil || (previousWasIncomplete && report.snapshotAt != data.snapshotAt) {
                do {
                    let result: RecipeResult = try await send(recipes, key: key,
                        payload: Upload(text: text, snapshotAt: data.snapshotAt), transport: transport)
                    guard result.saved >= 0, result.unchanged >= 0, result.held >= 0 else { throw invalidAnswer() }
                    report.recipe = result
                    report.recipeTime = Date()
                    report.recipeHash = hash
                    report.recipeError = nil
                    uploaded = true
                } catch {
                    try Task.checkCancellation()
                    report.recipeError = reportMessage(error)
                }
            }
        }
        if !data.skills.isEmpty {
            let skillUpload = SkillUpload(reports: data.skills)
            let encoder = JSONEncoder()
            encoder.outputFormatting = .sortedKeys
            let hash = fingerprint(String(decoding: try encoder.encode(skillUpload), as: UTF8.self))
            let previousWasIncomplete = report.skills?.skipped.isEmpty == false && report.snapshotAt != data.snapshotAt
            if report.skillHash != hash || report.skillError != nil || previousWasIncomplete {
                do {
                    let result: SkillResult = try await send(skills, key: key, payload: skillUpload, transport: transport)
                    let count = data.skills.count
                    guard (0...count).contains(result.saved), (0...count).contains(result.unchanged),
                          result.saved + result.unchanged + result.skipped.count == count else { throw invalidAnswer() }
                    report.skills = result
                    report.skillTime = Date()
                    report.skillHash = hash
                    report.skillError = nil
                    uploaded = true
                } catch {
                    try Task.checkCancellation()
                    report.skillError = reportMessage(error)
                }
            }
        }
        report.snapshotAt = data.snapshotAt
        if let text = data.loot {
            let hash = fingerprint(text)
            if report.lootHash != hash || report.lootError != nil {
                do {
                    let (_, permission) = try await request(loot, key: key, expected: 204, transport: transport)
                    guard permission.value(forHTTPHeaderField: "X-TitanTools-Guild-Sync") == "1" else {
                        throw SyncError.message("The Tracker does not support automatic guild loot sync yet. Recipes and skills will still sync.")
                    }
                    let result: LootResult = try await send(loot, key: key,
                        payload: Upload(text: text, snapshotAt: nil), transport: transport)
                    let dismissed = result.dismissed ?? 0
                    guard (0...500).contains(result.added), (0...500).contains(result.duplicates),
                          (0...500).contains(dismissed), (0...500).contains(result.recovered ?? 0),
                          (1...500).contains(result.added + result.duplicates + dismissed) else { throw invalidAnswer() }
                    report.loot = result
                    report.lootTime = Date()
                    report.lootHash = hash
                    report.lootError = nil
                    uploaded = true
                } catch {
                    try Task.checkCancellation()
                    report.lootError = reportMessage(error)
                }
            }
        }
        let now = Date()
        report.lastCheck = now
        let successful = report.recipeError == nil && report.skillError == nil && report.lootError == nil
        report.checkedNoChanges = successful && !uploaded
        if successful { report.lastSuccessfulCheck = now }
        return report
    }

    private static func fingerprint(_ text: String) -> String {
        Data(SHA256.hash(data: Data((fingerprintVersion + text).utf8))).base64EncodedString()
    }

    private static func invalidAnswer() -> SyncError {
        .message("The Tracker returned an invalid sync report.")
    }

    private static func reportMessage(_ error: Error) -> String {
        if let specific = error as? SyncError { return specific.localizedDescription }
        if error is DecodingError { return invalidAnswer().localizedDescription }
        return "The Tracker request failed. Check your connection and try again."
    }

    private static func send<T: Decodable, Payload: Encodable>(_ url: URL, key: String, payload: Payload,
                                                                transport: Transport) async throws -> T {
        let body = try JSONEncoder().encode(payload)
        let (data, _) = try await request(url, key: key, body: body, transport: transport)
        return try JSONDecoder().decode(T.self, from: data)
    }

    private static func request(_ url: URL, key: String, body: Data? = nil, expected: Int = 200,
                                transport: Transport) async throws -> (Data, HTTPURLResponse) {
        try Task.checkCancellation()
        guard DeviceKey.isValid(key) else { throw SyncError.message("Enter a valid Tracker device key.") }
        var request = URLRequest(url: url)
        request.setValue("Bearer " + key, forHTTPHeaderField: "Authorization")
        if let body {
            request.httpMethod = "POST"
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            if url == loot { request.setValue("1", forHTTPHeaderField: "X-TitanTools-Loot-Review") }
            request.httpBody = body
        }
        let (data, http) = try await transport(request)
        guard http.statusCode == expected else {
            switch http.statusCode {
            case 401: throw SyncError.message("The device key is no longer valid. Pair again through the Tracker.")
            case 403: throw SyncError.message("This device needs current guild access and an approved character link.")
            case 409: throw SyncError.message("Wait for WoW to save again, then retry.")
            case 426: throw SyncError.message("This Tracker needs a newer version of Desktop Sync.")
            case 429, 503: throw SyncError.message("The Tracker is busy. The next background check will retry.")
            default: throw SyncError.message("The Tracker returned HTTP \(http.statusCode).")
            }
        }
        return (data, http)
    }

    private static func network(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let (bytes, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else { throw invalidAnswer() }
        var data = Data()
        for try await byte in bytes {
            guard data.count < 1_048_576 else { throw SyncError.message("The Tracker response exceeds the size limit.") }
            data.append(byte)
        }
        return (data, http)
    }
}
