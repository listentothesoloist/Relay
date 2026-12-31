import RelayCore
import SwiftUI

struct ConfigsView: View {
    @ObservedObject var vm: AppViewModel

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text(vm.t("nav_configs"))
                    .font(.system(size: 24, weight: .bold))
                    .foregroundColor(RelayTheme.textPrimary)

                // VPN Card
                RelayBentoCard {
                    VStack(alignment: .leading, spacing: 12) {
                        Text("VPN")
                            .font(.system(size: 15, weight: .semibold))

                        // sing-box row
                        VStack(alignment: .leading, spacing: 5) {
                            HStack {
                                Text(vm.t("configs_singbox_hint"))
                                    .font(.system(size: 12))
                                    .foregroundColor(RelayTheme.textMuted)
                                Spacer()
                                binaryStatusText(
                                    overrideStatus: vm.singBoxDownloadStatus,
                                    path: vm.settings.singBoxPath,
                                    notFoundKey: "configs_not_specified"
                                )
                            }
                            HStack(spacing: 8) {
                                TextField("/path/to/sing-box", text: Binding(
                                    get: { vm.settings.singBoxPath },
                                    set: { v in vm.saveSettings { $0.singBoxPath = v } }
                                ))
                                .textFieldStyle(.roundedBorder)

                                Button(vm.t("common_browse")) {
                                    vm.browseBinary(title: "sing-box") { path in
                                        vm.saveSettings { $0.singBoxPath = path }
                                    }
                                }
                                .buttonStyle(RelaySecondaryButtonStyle())

                                Button(vm.isDownloadingSingBox ? "..." : vm.t(fileExists(vm.settings.singBoxPath) ? "common_refresh" : "common_download")) {
                                    vm.downloadSingBox()
                                }
                                .buttonStyle(RelaySecondaryButtonStyle())
                                .disabled(vm.isDownloadingSingBox)
                            }
                        }

                        // amneziawg-go row
                        VStack(alignment: .leading, spacing: 5) {
                            HStack {
                                Text(vm.t("configs_awg_hint"))
                                    .font(.system(size: 12))
                                    .foregroundColor(RelayTheme.textMuted)
                                Spacer()
                                binaryStatusText(
                                    overrideStatus: vm.awgDownloadStatus,
                                    path: vm.settings.amneziaWgGoPath,
                                    notFoundKey: "configs_not_found"
                                )
                            }
                            HStack(spacing: 8) {
                                TextField("/opt/homebrew/bin/amneziawg-go", text: Binding(
                                    get: { vm.settings.amneziaWgGoPath },
                                    set: { v in vm.saveSettings { $0.amneziaWgGoPath = v } }
                                ))
                                .textFieldStyle(.roundedBorder)

                                Button(vm.t("common_browse")) {
                                    vm.browseBinary(title: "amneziawg-go") { path in
                                        vm.saveSettings { $0.amneziaWgGoPath = path }
                                    }
                                }
                                .buttonStyle(RelaySecondaryButtonStyle())

                                Button(vm.isDownloadingAwg ? "..." : vm.t("common_download")) {
                                    vm.downloadAmneziaWg()
                                }
                                .buttonStyle(RelaySecondaryButtonStyle())
                                .disabled(vm.isDownloadingAwg)
                            }
                        }

                        // Profiles list
                        VStack(alignment: .leading, spacing: 6) {
                            Text(vm.t("configs_profiles"))
                                .font(.system(size: 12))
                                .foregroundColor(RelayTheme.textMuted)

                            List(selection: Binding(
                                get: { vm.settings.selectedProfileId },
                                set: { id in vm.saveSettings { $0.selectedProfileId = id } }
                            )) {
                                ForEach(vm.settings.profiles) { profile in
                                    Text(profile.displayName(lang: vm.lang))
                                        .font(.system(size: 13))
                                        .tag(Optional(profile.id))
                                }
                            }
                            .listStyle(.inset(alternatesRowBackgrounds: true))
                            .frame(height: 130)
                        }

                        HStack {
                            Button(vm.isPinging ? vm.t("configs_ping_running") : vm.t("configs_ping")) {
                                vm.pingAllProfiles()
                            }
                            .buttonStyle(RelaySecondaryButtonStyle())
                            .disabled(vm.isPinging || vm.settings.profiles.isEmpty)

                            if !vm.settings.subscriptions.isEmpty {
                                Button(vm.isUpdatingSubs ? vm.t("configs_updating") : vm.t("configs_subscriptions")) {
                                    vm.refreshSubscriptions()
                                }
                                .buttonStyle(RelaySecondaryButtonStyle())
                                .disabled(vm.isUpdatingSubs)
                            }

                            Spacer()

                            Button(vm.t("configs_import_file")) { vm.importFromFile() }
                                .buttonStyle(RelayPrimaryButtonStyle())

                            Button(vm.t("configs_import_link")) { vm.showImportSheet = true }
                                .buttonStyle(RelaySecondaryButtonStyle())

                            Button(vm.t("common_delete")) {
                                if let id = vm.settings.selectedProfileId {
                                    vm.deleteProfile(id: id)
                                }
                            }
                            .buttonStyle(RelayDangerButtonStyle())
                            .disabled(vm.settings.selectedProfileId == nil)
                        }
                    }
                }

                // ByeDPI Card
                RelayBentoCard {
                    VStack(alignment: .leading, spacing: 12) {
                        HStack {
                            Text("ByeDPI")
                                .font(.system(size: 15, weight: .semibold))
                            Spacer()
                            binaryStatusText(
                                overrideStatus: vm.byeDpiDownloadStatus,
                                path: vm.settings.byeDpiPath,
                                notFoundKey: "configs_not_found"
                            )
                        }

                        HStack(spacing: 8) {
                            TextField("/path/to/ciadpi", text: Binding(
                                get: { vm.settings.byeDpiPath },
                                set: { v in vm.saveSettings { $0.byeDpiPath = v } }
                            ))
                            .textFieldStyle(.roundedBorder)

                            Button(vm.t("common_browse")) {
                                vm.browseBinary(title: "ciadpi") { path in
                                    vm.saveSettings { $0.byeDpiPath = path }
                                }
                            }
                            .buttonStyle(RelaySecondaryButtonStyle())

                            Button(vm.isDownloadingByeDpi ? "..." : vm.t(fileExists(vm.settings.byeDpiPath) ? "common_refresh" : "common_download")) {
                                vm.downloadByeDpi()
                            }
                            .buttonStyle(RelaySecondaryButtonStyle())
                            .disabled(vm.isDownloadingByeDpi)
                        }

                        HStack(spacing: 12) {
                            Text(vm.t("configs_byedpi_mode"))
                                .font(.system(size: 12.5))
                                .foregroundColor(RelayTheme.textSecondary)
                            Picker("", selection: Binding(
                                get: { vm.settings.byeDpiRoutingMode },
                                set: { m in vm.saveSettings { $0.byeDpiRoutingMode = m } }
                            )) {
                                ForEach(ByeDpiRoutingMode.allCases) { mode in
                                    Text(mode.label(lang: vm.lang)).tag(mode)
                                }
                            }
                            .labelsHidden()
                        }

                        Picker("", selection: Binding(
                            get: { vm.settings.selectedByeDpiPresetName },
                            set: { name in vm.saveSettings { $0.selectedByeDpiPresetName = name } }
                        )) {
                            ForEach(ByeDpiPresets.allPresets()) { preset in
                                Text(preset.name).tag(preset.name)
                            }
                        }
                        .labelsHidden()

                        VStack(alignment: .leading, spacing: 4) {
                            Text(vm.t("configs_arguments"))
                                .font(.system(size: 12))
                                .foregroundColor(RelayTheme.textMuted)

                            if vm.settings.selectedByeDpiPresetName.caseInsensitiveCompare(ByeDpiPresets.customPresetName) == .orderedSame {
                                TextEditor(text: Binding(
                                    get: { vm.settings.customByeDpiArguments },
                                    set: { v in vm.saveSettings { $0.customByeDpiArguments = v } }
                                ))
                                .font(.system(size: 12, design: .monospaced))
                                .frame(height: 82)
                            } else {
                                Text(ByeDpiPresets.resolveArguments(
                                    presetName: vm.settings.selectedByeDpiPresetName,
                                    customArguments: vm.settings.customByeDpiArguments
                                ))
                                .font(.system(size: 12, design: .monospaced))
                                .foregroundColor(RelayTheme.textSecondary)
                                .textSelection(.enabled)
                                .padding(8)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .background(RoundedRectangle(cornerRadius: 6).fill(Color.black.opacity(0.25)))
                            }
                        }
                    }
                }
            }
            .padding(.horizontal, 26)
            .padding(.vertical, 22)
        }
    }

    private func fileExists(_ path: String) -> Bool {
        !path.isEmpty && FileManager.default.isExecutableFile(atPath: path)
    }

    @ViewBuilder
    private func binaryStatusText(overrideStatus: String?, path: String, notFoundKey: String) -> some View {
        if let overrideStatus {
            Text(overrideStatus)
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(RelayTheme.warn)
        } else if fileExists(path) {
            Text(vm.tf("configs_found", URL(fileURLWithPath: path).lastPathComponent))
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(RelayTheme.ok)
        } else {
            Text(vm.t(notFoundKey))
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(RelayTheme.textMuted)
        }
    }
}
