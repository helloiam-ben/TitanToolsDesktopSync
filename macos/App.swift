import AppKit
import Carbon
import ServiceManagement
import SwiftUI

@MainActor
final class SyncModel: ObservableObject {
    enum Page { case intro, pair, home, settings, setup, report }
    @Published var page: Page = .intro
    @Published private(set) var pairing: Pairing?
    @Published private(set) var report = SyncReport()
    @Published private(set) var running = false
    @Published private(set) var busy = false
    @Published var message: String?
    @Published var accounts = [URL]()
    @Published var profiles = [Profile]()
    @Published var account: URL?
    @Published var owner = ""
    @Published var guildReports = true
    @Published var key = ""
    @Published var replaceKey = false
    @Published var reportPage = 0
    @Published private(set) var loginEnabled = false
    @Published var startInMenu = false { didSet { defaults.set(startInMenu, forKey: "startInMenu") } }
    @Published var autoSync = false { didSet { defaults.set(autoSync, forKey: "autoSync") } }

    private let defaults = UserDefaults.standard
    private var timer: Timer?
    private var upload: Task<Void, Never>?
    private var profileRead: Task<Void, Never>?

    init() {
        pairing = read(Pairing.self, at: "pairing")
        report = read(SyncReport.self, at: "report") ?? SyncReport()
        page = pairing == nil ? .intro : .home
        startInMenu = defaults.bool(forKey: "startInMenu")
        autoSync = defaults.bool(forKey: "autoSync")
        loginEnabled = SMAppService.mainApp.status == .enabled
    }

    private func read<T: Decodable>(_ type: T.Type, at key: String) -> T? {
        defaults.data(forKey: key).flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    private func write<T: Encodable>(_ data: T, at key: String) throws {
        defaults.set(try JSONEncoder().encode(data), forKey: key)
    }

    func show(_ next: Page) {
        message = nil
        if next != .pair && next != .setup { key = ""; replaceKey = false }
        if next == .report { reportPage = 0 }
        if next == .settings { loginEnabled = SMAppService.mainApp.status == .enabled }
        if next == .pair || next == .setup { findAccounts() }
        page = next
    }

    private func saveURL(_ folder: URL) -> URL {
        folder.appendingPathComponent("SavedVariables/TitanTools.lua")
    }

    private func findAccounts() {
        let files = FileManager.default
        let home = files.homeDirectoryForCurrentUser
        let roots = [URL(fileURLWithPath: "/Applications"), home.appendingPathComponent("Applications"),
                     home.appendingPathComponent("Games")]
        var choices = Set<URL>()
        for root in roots {
            let wow = root.appendingPathComponent("World of Warcraft")
            for install in [wow.appendingPathComponent("_forever_"), wow] {
                let container = install.appendingPathComponent("WTF/Account")
                let folders = (try? files.contentsOfDirectory(at: container, includingPropertiesForKeys: nil, options: .skipsHiddenFiles)) ?? []
                for folder in folders where files.fileExists(atPath: saveURL(folder).path) { choices.insert(folder) }
            }
        }
        let saved = pairing.map { URL(fileURLWithPath: $0.path).deletingLastPathComponent().deletingLastPathComponent() }
        if let saved { choices.insert(saved) }
        accounts = choices.sorted { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedAscending }
        guildReports = pairing?.includeGuildCache ?? true
        select(saved ?? accounts.first, preferred: pairing?.owner)
    }

    func browse() {
        let panel = NSOpenPanel()
        panel.message = "Choose the WoW account folder that contains your SavedVariables."
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        guard FileManager.default.fileExists(atPath: saveURL(folder).path) else {
            message = "No TitanTools save was found in that account. Log out of WoW and try again."
            return
        }
        if !accounts.contains(folder) { accounts.append(folder) }
        select(folder)
    }

    func select(_ folder: URL?, preferred: String? = nil) {
        profileRead?.cancel()
        account = folder
        profiles = []
        owner = ""
        guard let folder else { return }
        profileRead = Task {
            do {
                let loaded = try await Tracker.profiles(at: saveURL(folder).path)
                try Task.checkCancellation()
                profiles = loaded
                owner = loaded.first(where: { $0.id == preferred })?.id ?? (loaded.count == 1 ? loaded[0].id : "")
            } catch is CancellationError {
            } catch {
                if !Task.isCancelled { message = error.localizedDescription }
            }
            if !Task.isCancelled { profileRead = nil }
        }
    }

    var canSaveAccount: Bool {
        account != nil && profileRead == nil && (profiles.count <= 1 || !owner.isEmpty)
    }

    func saveAccount() {
        guard let account, canSaveAccount else { return }
        stop()
        do {
            let chosen = Pairing(path: saveURL(account).path, owner: owner, includeGuildCache: guildReports)
            try write(chosen, at: "pairing")
            pairing = chosen
            clearReport()
            message = "Account settings saved."
        } catch { message = error.localizedDescription }
    }

    func pair(replacing: Bool = false) {
        let token = key.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !busy, DeviceKey.isValid(token) else { return }
        let newAccount = account
        guard replacing || (newAccount != nil && canSaveAccount) else { return }
        busy = true
        message = nil
        Task {
            defer { busy = false }
            do {
                try await Tracker.verify(token)
                stop()
                try DeviceKey.save(token)
                if let newAccount, !replacing {
                    let config = Pairing(path: saveURL(newAccount).path, owner: owner, includeGuildCache: guildReports)
                    try write(config, at: "pairing")
                    pairing = config
                }
                clearReport()
                key = ""
                replaceKey = false
                if !replacing { show(.home) }
            } catch { message = error.localizedDescription }
        }
    }

    func setLogin(_ enabled: Bool) {
        do {
            if enabled { try SMAppService.mainApp.register() }
            else { try SMAppService.mainApp.unregister() }
            if SMAppService.mainApp.status == .requiresApproval {
                message = "Allow TitanTools Desktop Sync in System Settings → General → Login Items."
            }
        } catch {
            message = "macOS could not change the login item. Move the app to Applications and check Login Items."
        }
        loginEnabled = SMAppService.mainApp.status == .enabled
    }

    func start() {
        guard pairing != nil, !running else { return }
        running = true
        timer = Timer.scheduledTimer(withTimeInterval: 300, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.syncNow() }
        }
        syncNow()
    }

    func stop() {
        running = false
        timer?.invalidate()
        timer = nil
        upload?.cancel()
    }

    func syncNow() {
        guard let pairing, upload == nil, !busy else { return }
        let previous = report
        upload = Task {
            defer { upload = nil }
            do {
                guard let token = try DeviceKey.read() else { throw SyncError.message("Pair this Mac with a Tracker device key.") }
                let next = try await Tracker.sync(pairing: pairing, key: token, previous: previous)
                try Task.checkCancellation()
                report = next
                try write(next, at: "report")
            } catch is CancellationError {
            } catch {
                if !Task.isCancelled {
                    report.checkError = (error as? SyncError)?.localizedDescription ?? "Sync could not be completed. Check the selected save and your connection."
                    report.lastCheck = Date()
                    report.checkedNoChanges = false
                    try? write(report, at: "report")
                }
            }
        }
    }

    private func clearReport() {
        report = SyncReport()
        defaults.removeObject(forKey: "report")
    }

    func wipe() {
        stop()
        do {
            if SMAppService.mainApp.status != .notRegistered { try SMAppService.mainApp.unregister() }
            try DeviceKey.wipe()
            defaults.removeObject(forKey: "pairing")
            pairing = nil
            clearReport()
            loginEnabled = false
            startInMenu = false
            autoSync = false
            show(.intro)
        } catch { message = error.localizedDescription }
    }
}

final class SyncWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

@MainActor
final class DesktopController: NSObject, NSApplicationDelegate, NSWindowDelegate, NSMenuDelegate {
    let model = SyncModel()
    private var window: NSWindow?
    private var status: NSStatusItem?
    private var notice: NSPanel?
    private var dismissNotice: Timer?
    private var startItem: NSMenuItem?
    private var stopItem: NSMenuItem?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = helmet(size: 18)
        item.button?.toolTip = "TitanTools Desktop Sync"
        item.button?.setAccessibilityLabel("TitanTools Desktop Sync")
        let menu = NSMenu()
        menu.delegate = self
        add("Open window", #selector(openWindow), to: menu)
        startItem = add("Start background sync", #selector(start), to: menu)
        stopItem = add("Stop background sync", #selector(stop), to: menu)
        menu.addItem(.separator())
        add("Exit TitanTools Desktop Sync", #selector(exit), to: menu)
        item.menu = menu
        status = item
        let startupEvent = NSAppleEventManager.shared().currentAppleEvent?.paramDescriptor(forKeyword: AEKeyword(keyAEPropData))
        let atLogin = startupEvent?.enumCodeValue == OSType(keyAELaunchedAsLogInItem)
        if !(atLogin && model.loginEnabled && model.startInMenu) { openWindow() }
        if model.autoSync { model.start() }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        openWindow()
        return true
    }

    func applicationWillTerminate(_ notification: Notification) { model.stop() }
    func windowWillClose(_ notification: Notification) { exit() }

    func menuWillOpen(_ menu: NSMenu) {
        menu.autoenablesItems = false
        startItem?.isEnabled = model.pairing != nil && !model.running
        stopItem?.isEnabled = model.running
    }

    @discardableResult
    private func add(_ text: String, _ action: Selector, to menu: NSMenu) -> NSMenuItem {
        let item = NSMenuItem(title: text, action: action, keyEquivalent: "")
        item.target = self
        menu.addItem(item)
        return item
    }

    @objc func openWindow() {
        hideNotice()
        if window == nil {
            let panel = SyncWindow(contentRect: NSRect(x: 0, y: 0, width: 540, height: 480),
                styleMask: [.borderless], backing: .buffered, defer: false)
            panel.isReleasedWhenClosed = false
            panel.isMovableByWindowBackground = true
            panel.delegate = self
            panel.backgroundColor = NSColor(srgbRed: 0.12, green: 0.10, blue: 0.09, alpha: 1)
            panel.contentView = NSHostingView(rootView: MainView(model: model, app: self))
            panel.center()
            window = panel
        }
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func minimise() {
        window?.orderOut(nil)
        hideNotice()
        guard let area = NSScreen.main?.visibleFrame else { return }
        let panel = NSPanel(contentRect: NSRect(x: area.maxX - 360, y: area.maxY - 78, width: 348, height: 65),
            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .floating
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        let labels = HStack(spacing: 10) {
            Image(nsImage: helmet(size: 28)).resizable().frame(width: 28, height: 28)
            Text("TitanTools Desktop Sync has been minimised to the menu bar.")
                .foregroundStyle(Palette.ink)
        }.padding(12).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading).background(Palette.canvas)
        let view = NoticeView(rootView: labels)
        view.dismiss = { [weak self] in self?.hideNotice() }
        panel.contentView = view
        notice = panel
        panel.orderFrontRegardless()
        dismissNotice = Timer.scheduledTimer(withTimeInterval: 3.5, repeats: false) { [weak self] _ in
            Task { @MainActor in self?.hideNotice() }
        }
    }

    func hideNotice() {
        dismissNotice?.invalidate()
        dismissNotice = nil
        notice?.orderOut(nil)
        notice = nil
    }

    @objc private func start() { model.start() }
    @objc private func stop() { model.stop() }
    @objc func exit() { NSApp.terminate(nil) }

    func helmet(size: CGFloat) -> NSImage {
        let image = Bundle.main.url(forResource: "TitanHelmet", withExtension: "png")
            .flatMap { NSImage(contentsOf: $0) } ?? NSImage(systemSymbolName: "shield", accessibilityDescription: nil)!
        image.size = NSSize(width: size, height: size)
        return image
    }
}

private final class NoticeView<Content: View>: NSHostingView<Content> {
    var dismiss: (() -> Void)?
    override func rightMouseUp(with event: NSEvent) { dismiss?() }
}

@main
struct DesktopSync {
    @MainActor static func main() async {
        if CommandLine.arguments.contains("--self-test") {
            let sample = "titan_recipe_" + String(repeating: "A", count: 43)
            guard DeviceKey.isValid(sample), !DeviceKey.isValid(sample + "\n"),
                  Bundle.main.url(forResource: "TitanHelmet", withExtension: "png") != nil,
                  Bundle.main.url(forAuxiliaryExecutable: "TitanToolsExport") != nil else {
                fatalError("The Mac bundle or device-key validation failed.")
            }
            await SyncChecks.run(key: sample)
            print("macOS bundle resources and device-key validation passed.")
            return
        }
        runApplication()
    }

    @MainActor private static func runApplication() {
        let app = NSApplication.shared
        let delegate = DesktopController()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        app.run()
        withExtendedLifetime(delegate) {}
    }
}
