import AppKit
import SwiftUI

enum Palette {
    static let canvas = Color(red: 0.12, green: 0.10, blue: 0.09)
    static let header = Color(red: 0.08, green: 0.07, blue: 0.06)
    static let surface = Color(red: 0.18, green: 0.15, blue: 0.12)
    static let border = Color(red: 0.34, green: 0.27, blue: 0.20)
    static let gold = Color(red: 0.99, green: 0.82, blue: 0.51)
    static let ink = Color(red: 0.96, green: 0.92, blue: 0.88)
    static let muted = Color(red: 0.79, green: 0.74, blue: 0.68)
    static let green = Color(red: 0.56, green: 0.80, blue: 0.58)
}

@MainActor
struct MainView: View {
    @ObservedObject var model: SyncModel
    unowned let app: DesktopController
    @State private var replacing = false
    @State private var wiping = false
    private let pageSize = 7

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Image(nsImage: app.helmet(size: 19)).accessibilityHidden(true)
                Text("TitanTools Desktop Sync").fontWeight(.medium).foregroundStyle(Palette.gold)
                Spacer()
                Button("−", action: app.minimise).accessibilityLabel("Minimise to the menu bar")
                Button("×", action: app.exit).accessibilityLabel("Close")
                    .keyboardShortcut("w", modifiers: .command)
            }
            .buttonStyle(.plain)
            .padding(.horizontal, 15).frame(height: 38).background(Palette.header)
            VStack(alignment: .leading, spacing: 10) {
                if let message = model.message {
                    Text(message).font(.callout).foregroundStyle(Palette.gold).lineLimit(3)
                }
                switch model.page {
                case .intro: intro
                case .pair: pairing
                case .home: dashboard
                case .settings: settings
                case .setup: setup
                case .report: report
                }
                Spacer(minLength: 0)
            }
            .padding(18)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .disabled(model.busy)
        }
        .foregroundStyle(Palette.ink)
        .frame(width: 540, height: 480)
        .background(Palette.canvas)
        .preferredColorScheme(.dark)
        .confirmationDialog("Are you sure?", isPresented: $replacing) {
            Button("Enter a new key") { model.key = ""; model.replaceKey = true }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Your current key stays in use until the Tracker verifies the replacement.")
        }
        .confirmationDialog("Wipe Config?", isPresented: $wiping) {
            Button("Wipe Config", role: .destructive, action: model.wipe)
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("This clears this Mac’s pairing, login settings and local report, and returns to setup.")
        }
    }

    private var intro: some View {
        Group {
            title("Set up Desktop Sync")
            Text("Keep guild recipes and loot history up to date from TitanTools.")
            step("1. Save your TitanTools data", "Log out of WoW or type /reload in game.")
            step("2. Get a device key", "Sign into the Tracker with Discord. Open Settings → Misc → TitanTools Desktop Sync.")
            step("3. Pair this Mac", "Choose your WoW account and enter the key. Start background sync when you’re ready.")
            action("Continue to setup", primary: true) { model.show(.pair) }
            action("Settings") { model.show(.settings) }
        }
    }

    private var pairing: some View {
        Group {
            title("Pair this Mac")
            accountFields
            Text("Device key").foregroundStyle(Palette.gold)
            SecureField("Paste your device key", text: $model.key)
            Link("Get a device key from the Tracker", destination: Tracker.devicePage).foregroundStyle(Palette.gold)
            HStack {
                action("Back") { model.show(.intro) }
                action("Pair this Mac", primary: true) { model.pair() }
                    .disabled(!model.canSaveAccount || !DeviceKey.isValid(model.key.trimmingCharacters(in: .whitespacesAndNewlines)))
            }
        }
    }

    private var dashboard: some View {
        Group {
            Text(model.running ? "●  Background sync is running" : "●  Background sync is stopped")
                .font(.title2.bold()).foregroundStyle(model.running ? Palette.green : Palette.gold)
            Text(model.running ? "Checks every five minutes while Desktop Sync is open or in the menu bar."
                : "Start background sync when you’re ready to upload recipes and guild loot history.")
                .foregroundStyle(Palette.muted)
            HStack(spacing: 6) {
                action("Start Background Sync", primary: true, perform: model.start).disabled(model.running)
                action("Stop Background Sync", primary: true, perform: model.stop).disabled(!model.running)
            }
            action(reportTitle) { model.show(.report) }
            action("Settings") { model.show(.settings) }
        }
    }

    private var settings: some View {
        Group {
            title("Settings")
            Toggle("Launch TitanTools Desktop Sync when I log into macOS",
                   isOn: Binding(get: { model.loginEnabled }, set: model.setLogin))
            if model.loginEnabled {
                Toggle("Start minimised in menu bar", isOn: $model.startInMenu).padding(.leading, 22)
            }
            Toggle("Start Background Sync automatically when TitanTools Desktop Sync launches", isOn: $model.autoSync)
            action("Change Setup") { model.show(.setup) }.disabled(model.pairing == nil)
            HStack {
                action("Back") { model.show(model.pairing == nil ? .intro : .home) }
                action("Wipe Config") { wiping = true }
            }
        }
    }

    private var setup: some View {
        Group {
            title("Change Setup")
            accountFields
            HStack {
                action("Back") { model.show(.settings) }
                action("Save account", perform: model.saveAccount).disabled(!model.canSaveAccount)
            }
            Text("Device key").foregroundStyle(Palette.gold)
            if model.replaceKey {
                SecureField("New device key", text: $model.key)
                HStack {
                    action("Cancel") { model.key = ""; model.replaceKey = false }
                    action("Save", primary: true) { model.pair(replacing: true) }
                        .disabled(!DeviceKey.isValid(model.key.trimmingCharacters(in: .whitespacesAndNewlines)))
                }
            } else {
                Text("Device key is already set").foregroundStyle(Palette.muted)
                action("Enter a new key") { replacing = true }
            }
        }
    }

    private var accountFields: some View {
        Group {
            HStack {
                Picker("WoW account", selection: Binding(get: { model.account }, set: { model.select($0) })) {
                    Text("Choose an account").tag(nil as URL?)
                    ForEach(model.accounts, id: \.self) { account in
                        Text(account.lastPathComponent).tag(Optional(account))
                    }
                }
                .pickerStyle(.menu)
                Button("Browse…", action: model.browse)
            }
            if model.profiles.count > 1 {
                Picker("Character", selection: $model.owner) {
                    Text("Choose a character").tag("")
                    ForEach(model.profiles) { profile in Text(profile.name).tag(profile.id) }
                }
                .pickerStyle(.menu)
            }
            Toggle("Include guild profession reports", isOn: $model.guildReports)
        }
    }

    private var reportTitle: String {
        guard let stamp = model.report.lastSuccess else { return "Last sync report" }
        return "Last sync report  ·  " + stamp.formatted(date: .numeric, time: .shortened)
    }

    private var report: some View {
        let lines = model.report.lines
        let pages = max(1, (lines.count + pageSize - 1) / pageSize)
        let selectedPage = min(max(model.reportPage, 0), pages - 1)
        let entries = Array(lines.dropFirst(selectedPage * pageSize).prefix(pageSize).enumerated())
        return Group {
            title("Last sync report")
            if let stamp = model.report.lastUpload {
                Text("Last successful upload  ·  " + stamp.formatted(date: .numeric, time: .shortened))
                    .foregroundStyle(Palette.muted)
            }
            VStack(alignment: .leading, spacing: 5) {
                ForEach(entries, id: \.offset) { row in
                    Text(row.element).font(.callout).lineLimit(2).textSelection(.enabled)
                }
            }.frame(maxWidth: .infinity, alignment: .leading).padding(10).background(Palette.surface)
            if pages > 1 {
                HStack {
                    action("Previous") { model.reportPage = selectedPage - 1 }.disabled(selectedPage == 0)
                    Text("Page \(selectedPage + 1) of \(pages)").fixedSize()
                    action("Next") { model.reportPage = selectedPage + 1 }.disabled(selectedPage + 1 >= pages)
                }
            }
            HStack {
                action("Back") { model.show(.home) }
                action("Sync now", perform: model.syncNow)
            }
        }
    }

    private func title(_ text: String) -> some View {
        Text(text).font(.title2.bold()).foregroundStyle(Palette.gold)
    }

    private func step(_ heading: String, _ detail: String) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(heading).fontWeight(.semibold).foregroundStyle(Palette.gold)
            Text(detail).foregroundStyle(Palette.muted)
        }
    }

    private func action(_ text: String, primary: Bool = false, perform: @escaping () -> Void) -> some View {
        Button(text, action: perform).buttonStyle(DesktopButtonStyle(primary: primary))
    }
}

private struct DesktopButtonStyle: ButtonStyle {
    let primary: Bool
    @Environment(\.isEnabled) private var enabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .foregroundStyle(primary && enabled ? Palette.header : enabled ? Palette.ink : Palette.muted.opacity(0.7))
            .frame(maxWidth: .infinity, minHeight: 33)
            .background(primary && enabled ? Palette.gold : Palette.surface)
            .overlay { Rectangle().strokeBorder(Palette.border, lineWidth: 1) }
            .opacity(configuration.isPressed ? 0.8 : 1)
    }
}
