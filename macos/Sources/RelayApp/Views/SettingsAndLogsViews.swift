import AppKit
import RelayCore
import SwiftUI

struct SettingsView: View {
    @ObservedObject var vm: AppViewModel

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 10) {
                Text(vm.t("nav_settings"))
                    .font(.system(size: 24, weight: .bold))
                    .foregroundColor(RelayTheme.textPrimary)
                    .padding(.bottom, 4)

                RelayBentoCard {
                    HStack {
                        Image(systemName: "globe")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_language"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Picker("", selection: Binding(
                            get: { vm.settings.language },
                            set: { l in vm.saveSettings { $0.language = l } }
                        )) {
                            ForEach(AppLanguage.allCases) { lang in
                                Text(lang.displayName).tag(lang)
                            }
                        }
                        .labelsHidden()
                        .frame(width: 150)
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "play.circle")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_autostart"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.launchAtLogin },
                            set: { enabled in vm.toggleLaunchAtLogin(enabled) }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "menubar.rectangle")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_start_minimized"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.settings.startMinimized },
                            set: { v in vm.saveSettings { $0.startMinimized = v } }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "power")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_startup_mode"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Picker("", selection: Binding(
                            get: { vm.settings.startupMode },
                            set: { m in vm.saveSettings { $0.startupMode = m } }
                        )) {
                            ForEach(OperatingMode.allCases) { mode in
                                Text(mode.label(lang: vm.lang)).tag(mode)
                            }
                        }
                        .labelsHidden()
                        .frame(width: 150)
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "arrow.clockwise")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_flush_dns"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.settings.flushDnsOnSwitch },
                            set: { v in vm.saveSettings { $0.flushDnsOnSwitch = v } }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "chart.bar")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_show_stats"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.settings.showStatsOnHome },
                            set: { v in vm.saveSettings { $0.showStatsOnHome = v } }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "arrow.triangle.2.circlepath")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        Text(vm.t("settings_auto_check_updates"))
                            .font(.system(size: 14, weight: .semibold))
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.settings.autoCheckUpdates },
                            set: { v in vm.saveSettings { $0.autoCheckUpdates = v } }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                RelayBentoCard {
                    HStack {
                        Image(systemName: "arrow.down.circle")
                            .foregroundColor(RelayTheme.textSecondary)
                            .frame(width: 24)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Relay — \(vm.tf("settings_version_label", "v\(AppUpdater.currentAppVersion())"))")
                                .font(.system(size: 14, weight: .semibold))
                            Text(updateStatusLine)
                                .font(.system(size: 12))
                                .foregroundColor(updateStatusColor)
                        }
                        Spacer()
                        Button(vm.t("settings_check_updates")) {
                            Task { await vm.checkForUpdates(userInitiated: true) }
                        }
                        .buttonStyle(RelaySecondaryButtonStyle())
                        .disabled(vm.isCheckingUpdates || vm.isDownloadingUpdate)

                        if vm.availableUpdate != nil {
                            Button(vm.isDownloadingUpdate ? vm.t("common_cancel") : vm.t("update_install")) {
                                vm.installUpdate()
                            }
                            .buttonStyle(RelayPrimaryButtonStyle())
                        }
                    }
                }
            }
            .padding(.horizontal, 26)
            .padding(.vertical, 22)
        }
    }

    private var updateStatusLine: String {
        if let p = vm.updateProgressText { return p }
        if let key = vm.updateStatusKey {
            if let arg = vm.updateStatusArg { return vm.tf(key, arg) }
            return vm.t(key)
        }
        return vm.t("settings_updates_title")
    }

    private var updateStatusColor: Color {
        if vm.updateProgressText != nil { return RelayTheme.warn }
        if vm.updateStatusIsError { return RelayTheme.err }
        if vm.updateStatusIsOk { return RelayTheme.ok }
        return RelayTheme.textMuted
    }
}

struct LogsView: View {
    @ObservedObject var vm: AppViewModel

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text(vm.t("nav_logs"))
                    .font(.system(size: 24, weight: .bold))
                    .foregroundColor(RelayTheme.textPrimary)
                Spacer()
                Button(vm.t("common_copy")) {
                    let text = vm.logs.map(\.formatted).joined(separator: "\n")
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(text, forType: .string)
                }
                .buttonStyle(RelaySecondaryButtonStyle())

                Button(vm.t("common_clear")) {
                    vm.logs.removeAll()
                }
                .buttonStyle(RelaySecondaryButtonStyle())
            }

            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 3) {
                        ForEach(vm.logs) { entry in
                            Text(entry.formatted)
                                .font(.system(size: 11.5, design: .monospaced))
                                .foregroundColor(logColor(entry.level))
                                .textSelection(.enabled)
                                .id(entry.id)
                        }
                    }
                    .padding(12)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .background(
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .fill(Color(red: 0.085, green: 0.09, blue: 0.105))
                        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).stroke(Color.white.opacity(0.08), lineWidth: 1))
                )
                .onChange(of: vm.logs.count) { _ in
                    if let last = vm.logs.last {
                        proxy.scrollTo(last.id, anchor: .bottom)
                    }
                }
            }
        }
        .padding(.horizontal, 26)
        .padding(.vertical, 22)
    }

    private func logColor(_ level: LogLevel) -> Color {
        switch level {
        case .error: return RelayTheme.err
        case .warn: return RelayTheme.warn
        case .process: return RelayTheme.textMuted
        case .info: return RelayTheme.textPrimary
        }
    }
}
