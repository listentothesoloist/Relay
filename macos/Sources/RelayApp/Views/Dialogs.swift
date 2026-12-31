import AppKit
import RelayCore
import SwiftUI

struct ImportProfileSheet: View {
    @ObservedObject var vm: AppViewModel
    @Environment(\.dismiss) private var dismiss
    @State private var inputText = ""
    @State private var errorText: String?
    @State private var isLoading = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.t("import_heading"))
                .font(.system(size: 18, weight: .bold))
            Text(vm.t("import_subtitle"))
                .font(.system(size: 12))
                .foregroundColor(RelayTheme.textSecondary)

            TextEditor(text: $inputText)
                .font(.system(size: 12, design: .monospaced))
                .frame(minHeight: 160)
                .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.white.opacity(0.12), lineWidth: 1))

            if let errorText {
                Text(errorText)
                    .font(.system(size: 12))
                    .foregroundColor(RelayTheme.err)
            }

            HStack {
                Spacer()
                Button(vm.t("common_cancel")) { dismiss() }
                    .buttonStyle(RelaySecondaryButtonStyle())
                Button(isLoading ? vm.t("import_loading") : vm.t("import_button")) {
                    isLoading = true
                    errorText = nil
                    Task {
                        let err = await vm.importTextOrSubscription(inputText)
                        isLoading = false
                        if let err {
                            errorText = err
                        } else {
                            dismiss()
                        }
                    }
                }
                .buttonStyle(RelayPrimaryButtonStyle())
                .disabled(isLoading || inputText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(20)
        .frame(width: 500)
        .preferredColorScheme(.dark)
    }
}

struct SteamPickerSheet: View {
    @ObservedObject var vm: AppViewModel
    @Environment(\.dismiss) private var dismiss
    @State private var games: [SteamGameInfo] = []
    @State private var isScanning = true
    @State private var selectedId: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.t("steam_title"))
                .font(.system(size: 18, weight: .bold))
            Text(isScanning ? vm.t("steam_scanning") : (games.isEmpty ? vm.t("steam_none") : vm.tf("steam_found", games.count)))
                .font(.system(size: 12))
                .foregroundColor(RelayTheme.textSecondary)

            List(games, selection: $selectedId) { game in
                HStack {
                    Text(game.name)
                    Spacer()
                    Text(game.executable)
                        .font(.system(size: 11.5, design: .monospaced))
                        .foregroundColor(RelayTheme.textMuted)
                }
                .tag(game.id)
            }
            .frame(height: 240)

            HStack {
                Spacer()
                Button(vm.t("common_cancel")) { dismiss() }
                    .buttonStyle(RelaySecondaryButtonStyle())
                Button(vm.t("common_add")) {
                    if let id = selectedId, let game = games.first(where: { $0.id == id }) {
                        vm.addGameRule(executable: game.executable, title: game.name)
                        dismiss()
                    }
                }
                .buttonStyle(RelayPrimaryButtonStyle())
                .disabled(selectedId == nil)
            }
        }
        .padding(20)
        .frame(width: 480)
        .preferredColorScheme(.dark)
        .onAppear {
            DispatchQueue.global(qos: .userInitiated).async {
                let found = SteamScanner.scanInstalledGames()
                DispatchQueue.main.async {
                    games = found
                    isScanning = false
                }
            }
        }
    }
}

struct RunningAppsPickerSheet: View {
    @ObservedObject var vm: AppViewModel
    @Environment(\.dismiss) private var dismiss
    @State private var apps: [(id: String, name: String)] = []
    @State private var selectedId: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.t("apps_title"))
                .font(.system(size: 18, weight: .bold))
            Text(vm.t("apps_subtitle"))
                .font(.system(size: 12))
                .foregroundColor(RelayTheme.textSecondary)

            List(apps, id: \.id, selection: $selectedId) { app in
                HStack {
                    Text(app.name)
                    Spacer()
                    Text(app.id)
                        .font(.system(size: 11.5, design: .monospaced))
                        .foregroundColor(RelayTheme.textMuted)
                }
                .tag(app.id)
            }
            .frame(height: 240)

            HStack {
                Spacer()
                Button(vm.t("common_cancel")) { dismiss() }
                    .buttonStyle(RelaySecondaryButtonStyle())
                Button(vm.t("common_add")) {
                    if let id = selectedId, let item = apps.first(where: { $0.id == id }) {
                        vm.addGameRule(executable: item.id, title: item.name)
                        dismiss()
                    }
                }
                .buttonStyle(RelayPrimaryButtonStyle())
                .disabled(selectedId == nil)
            }
        }
        .padding(20)
        .frame(width: 480)
        .preferredColorScheme(.dark)
        .onAppear {
            let list = NSWorkspace.shared.runningApplications
                .filter { $0.activationPolicy == .regular }
                .compactMap { app -> (id: String, name: String)? in
                    guard let exe = app.executableURL?.lastPathComponent, !exe.isEmpty else { return nil }
                    return (id: exe, name: app.localizedName ?? exe)
                }
                .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
            apps = list
        }
    }
}
