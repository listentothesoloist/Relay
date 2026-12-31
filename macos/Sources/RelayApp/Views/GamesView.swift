import RelayCore
import SwiftUI

struct GamesView: View {
    @ObservedObject var vm: AppViewModel
    @State private var selectedExe: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(vm.t("nav_games"))
                .font(.system(size: 24, weight: .bold))
                .foregroundColor(RelayTheme.textPrimary)

            // Top toggles grid
            VStack(spacing: 10) {
                HStack(spacing: 12) {
                    RelayBentoCard {
                        HStack {
                            Text(vm.t("games_auto_switch"))
                                .font(.system(size: 13.5, weight: .semibold))
                            Spacer()
                            Toggle("", isOn: Binding(
                                get: { vm.settings.autoSwitchForGames },
                                set: { v in vm.saveSettings { $0.autoSwitchForGames = v } }
                            ))
                            .toggleStyle(.switch)
                            .labelsHidden()
                        }
                    }
                    RelayBentoCard {
                        HStack {
                            Text(vm.t("games_from_off"))
                                .font(.system(size: 13.5, weight: .semibold))
                            Spacer()
                            Toggle("", isOn: Binding(
                                get: { vm.settings.switchFromOffOnGame },
                                set: { v in vm.saveSettings { $0.switchFromOffOnGame = v } }
                            ))
                            .toggleStyle(.switch)
                            .labelsHidden()
                        }
                    }
                }

                RelayBentoCard {
                    HStack {
                        Text(vm.t("games_return_delay"))
                            .font(.system(size: 13.5, weight: .semibold))
                        Spacer()
                        Stepper(
                            value: Binding(
                                get: { vm.settings.returnToVpnDelaySeconds },
                                set: { v in vm.saveSettings { $0.returnToVpnDelaySeconds = max(0, v) } }
                            ),
                            in: 0...120
                        ) {
                            Text("\(vm.settings.returnToVpnDelaySeconds) s")
                                .font(.system(size: 13, design: .monospaced))
                                .frame(width: 44, alignment: .trailing)
                        }
                    }
                }
            }

            // Games List Card
            RelayBentoCard {
                VStack(alignment: .leading, spacing: 10) {
                    Text(vm.t("games_list_title"))
                        .font(.system(size: 14, weight: .semibold))

                    List(selection: $selectedExe) {
                        ForEach(vm.settings.gameRules) { rule in
                            HStack {
                                Text(rule.displayName)
                                    .lineLimit(1)
                                    .truncationMode(.tail)
                                Spacer()
                                Text(rule.actionSummary(lang: vm.lang))
                                    .font(.system(size: 12))
                                    .foregroundColor(RelayTheme.textSecondary)
                            }
                            .padding(.vertical, 2)
                            .tag(rule.executable)
                        }
                    }
                    .listStyle(.inset(alternatesRowBackgrounds: true))
                    .frame(minHeight: 150)

                    if let exe = selectedExe,
                       let idx = vm.settings.gameRules.firstIndex(where: { $0.executable == exe }) {
                        HStack(spacing: 12) {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(vm.t("games_action"))
                                    .font(.system(size: 11.5))
                                    .foregroundColor(RelayTheme.textMuted)
                                Picker("", selection: Binding(
                                    get: { vm.settings.gameRules[idx].action },
                                    set: { a in vm.saveSettings { $0.gameRules[idx].action = a } }
                                )) {
                                    ForEach(GameAction.allCases) { action in
                                        Text(action.label(lang: vm.lang)).tag(action)
                                    }
                                }
                                .labelsHidden()
                            }

                            VStack(alignment: .leading, spacing: 4) {
                                Text(vm.t("games_preset"))
                                    .font(.system(size: 11.5))
                                    .foregroundColor(RelayTheme.textMuted)
                                Picker("", selection: Binding(
                                    get: { vm.settings.gameRules[idx].presetName ?? "" },
                                    set: { p in vm.saveSettings { $0.gameRules[idx].presetName = p.isEmpty ? nil : p } }
                                )) {
                                    Text(vm.t("common_default")).tag("")
                                    ForEach(ByeDpiPresets.allPresets()) { preset in
                                        Text(preset.name).tag(preset.name)
                                    }
                                }
                                .labelsHidden()
                                .disabled(vm.settings.gameRules[idx].action != .byeDpi)
                            }
                        }
                    }

                    HStack {
                        Spacer()
                        Button(vm.t("common_add")) { vm.addGameFromFile() }
                            .buttonStyle(RelayPrimaryButtonStyle())
                        Button(vm.t("games_from_steam")) { vm.showSteamSheet = true }
                            .buttonStyle(RelaySecondaryButtonStyle())
                        Button(vm.t("games_from_apps")) { vm.showRunningAppsSheet = true }
                            .buttonStyle(RelaySecondaryButtonStyle())
                        Button(vm.t("common_delete")) {
                            if let exe = selectedExe {
                                vm.saveSettings { $0.gameRules.removeAll { $0.executable == exe } }
                                selectedExe = nil
                            }
                        }
                        .buttonStyle(RelayDangerButtonStyle())
                        .disabled(selectedExe == nil)
                    }
                }
            }
        }
        .padding(.horizontal, 26)
        .padding(.vertical, 22)
    }
}
