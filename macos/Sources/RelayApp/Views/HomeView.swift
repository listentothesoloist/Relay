import RelayCore
import SwiftUI

struct HomeView: View {
    @ObservedObject var vm: AppViewModel

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text(vm.t("nav_home"))
                    .font(.system(size: 24, weight: .bold))
                    .foregroundColor(RelayTheme.textPrimary)

                // Hero Card
                ZStack(alignment: .trailing) {
                    Image(systemName: heroWatermark)
                        .font(.system(size: 116, weight: .regular))
                        .foregroundColor(.white.opacity(0.04))
                        .padding(.trailing, 8)
                        .allowsHitTesting(false)

                    VStack(alignment: .leading, spacing: 0) {
                        if !vm.detectedGames.isEmpty {
                            Text(vm.tf("status_game_badge", vm.detectedGames.joined(separator: ", ")))
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundColor(RelayTheme.ok)
                                .padding(.horizontal, 9)
                                .padding(.vertical, 3)
                                .background(
                                    RoundedRectangle(cornerRadius: 5)
                                        .fill(Color(red: 0.14, green: 0.20, blue: 0.16))
                                        .overlay(RoundedRectangle(cornerRadius: 5).stroke(RelayTheme.ok.opacity(0.35), lineWidth: 1))
                                )
                                .padding(.bottom, 10)
                        }

                        Text(heroTitle)
                            .font(.system(size: 26, weight: .bold))
                            .foregroundColor(RelayTheme.textPrimary)

                        Text(heroSubtitle)
                            .font(.system(size: 13.5))
                            .foregroundColor(vm.engineState == .error ? RelayTheme.err : RelayTheme.textSecondary)
                            .lineLimit(1)
                            .frame(height: 20, alignment: .leading)
                            .padding(.top, 4)

                        // Fixed-height stats row to prevent layout jitter
                        HStack(spacing: 12) {
                            if vm.settings.showStatsOnHome && (vm.engineState == .vpn || vm.engineState == .byeDpi) {
                                Text(uptimeText)
                                    .font(.system(size: 12, design: .monospaced))
                                    .foregroundColor(RelayTheme.textSecondary)
                                    .frame(width: 56, alignment: .leading)

                                if vm.stats.rxBytes > 0 || vm.stats.txBytes > 0 {
                                    Text("↓ \(TunnelStats.formatBytes(vm.stats.rxBytes))")
                                        .font(.system(size: 12, design: .monospaced))
                                        .foregroundColor(RelayTheme.textMuted)
                                        .frame(width: 92, alignment: .leading)

                                    Text("↑ \(TunnelStats.formatBytes(vm.stats.txBytes))")
                                        .font(.system(size: 12, design: .monospaced))
                                        .foregroundColor(RelayTheme.textMuted)
                                        .frame(width: 92, alignment: .leading)
                                }
                            }
                        }
                        .frame(height: 18, alignment: .leading)
                        .padding(.top, 8)

                        // Animated 3-way segmented control
                        ModeSegmentedControl(
                            activeIndex: segmentIndex,
                            labels: ["VPN", "ByeDPI", vm.t("common_off")],
                            isDisabled: vm.engineState == .switching
                        ) { index in
                            let target: OperatingMode = index == 0 ? .vpn : (index == 1 ? .byeDpi : .off)
                            let srcKey = index == 0 ? "source_btn_vpn" : (index == 1 ? "source_btn_byedpi" : "source_btn_off")
                            vm.switchModeFromUser(target, sourceKey: srcKey)
                        }
                        .padding(.top, 18)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .padding(22)
                .background(
                    RoundedRectangle(cornerRadius: 14, style: .continuous)
                        .fill(
                            LinearGradient(
                                colors: [RelayTheme.cardElevated, RelayTheme.card],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )
                        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).stroke(Color.white.opacity(0.09), lineWidth: 1))
                )

                // 2-Column Quick Config Pickers
                HStack(spacing: 12) {
                    RelayBentoCard {
                        VStack(alignment: .leading, spacing: 10) {
                            Label("VPN", systemImage: "globe")
                                .font(.system(size: 13.5, weight: .semibold))
                                .foregroundColor(RelayTheme.textPrimary)

                            Picker("", selection: Binding(
                                get: { vm.settings.selectedProfileId ?? vm.settings.profiles.first?.id ?? "" },
                                set: { id in vm.saveSettings { $0.selectedProfileId = id } }
                            )) {
                                if vm.settings.profiles.isEmpty {
                                    Text("—").tag("")
                                } else {
                                    ForEach(vm.settings.profiles) { p in
                                        Text(p.displayName(lang: vm.lang)).tag(p.id)
                                    }
                                }
                            }
                            .labelsHidden()
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }

                    RelayBentoCard {
                        VStack(alignment: .leading, spacing: 10) {
                            Label("ByeDPI", systemImage: "bolt.fill")
                                .font(.system(size: 13.5, weight: .semibold))
                                .foregroundColor(RelayTheme.textPrimary)

                            Picker("", selection: Binding(
                                get: { vm.settings.selectedByeDpiPresetName },
                                set: { name in vm.saveSettings { $0.selectedByeDpiPresetName = name } }
                            )) {
                                ForEach(ByeDpiPresets.allPresets()) { preset in
                                    Text(preset.name).tag(preset.name)
                                }
                            }
                            .labelsHidden()
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                }

                // Auto-switch Card
                RelayBentoCard {
                    HStack(spacing: 14) {
                        Image(systemName: "gamecontroller.fill")
                            .font(.system(size: 16))
                            .foregroundColor(RelayTheme.textSecondary)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(vm.t("home_auto_switch"))
                                .font(.system(size: 14, weight: .semibold))
                                .foregroundColor(RelayTheme.textPrimary)
                            Text(vm.settings.byeDpiRoutingMode == .tunViaSingBox ? vm.t("home_byedpi_tun") : vm.t("home_byedpi_proxy"))
                                .font(.system(size: 11.5))
                                .foregroundColor(RelayTheme.textMuted)
                        }
                        Spacer()
                        Toggle("", isOn: Binding(
                            get: { vm.settings.autoSwitchForGames },
                            set: { val in vm.saveSettings { $0.autoSwitchForGames = val } }
                        ))
                        .toggleStyle(.switch)
                        .labelsHidden()
                    }
                }

                // Emergency Reset Card
                RelayBentoCard {
                    HStack(spacing: 14) {
                        Image(systemName: "arrow.clockwise")
                            .font(.system(size: 16))
                            .foregroundColor(RelayTheme.err)
                        Text(vm.t("home_network_reset"))
                            .font(.system(size: 14, weight: .semibold))
                            .foregroundColor(RelayTheme.textPrimary)
                        Spacer()
                        Button(vm.t("home_reset_button")) {
                            vm.emergencyReset()
                        }
                        .buttonStyle(RelayDangerButtonStyle())
                    }
                }
            }
            .padding(.horizontal, 26)
            .padding(.vertical, 22)
        }
    }

    private var segmentIndex: Int {
        switch vm.engineState {
        case .vpn: return 0
        case .byeDpi: return 1
        case .switching:
            return vm.activeMode == .vpn ? 0 : (vm.activeMode == .byeDpi ? 1 : 2)
        default: return 2
        }
    }

    private var heroWatermark: String {
        switch vm.engineState {
        case .vpn: return "lock.shield"
        case .byeDpi: return "bolt.shield"
        case .error: return "exclamationmark.triangle"
        default: return "shield"
        }
    }

    private var heroTitle: String {
        switch vm.engineState {
        case .vpn:
            return vm.selectedProfile()?.protocolType.displayName ?? "VPN"
        case .byeDpi:
            return "ByeDPI"
        case .switching:
            return vm.t("status_switching")
        case .error:
            return vm.t("status_error")
        case .off:
            return vm.t("status_disconnected")
        }
    }

    private var heroSubtitle: String {
        switch vm.engineState {
        case .vpn:
            return vm.selectedProfile()?.name ?? ""
        case .byeDpi:
            return vm.settings.selectedByeDpiPresetName
        case .error:
            return vm.lastError ?? ""
        default:
            return ""
        }
    }

    private var uptimeText: String {
        guard let started = vm.modeStartedAt else { return "00:00" }
        let total = max(0, Int(Date().timeIntervalSince(started)))
        let h = total / 3600
        let m = (total % 3600) / 60
        let s = total % 60
        return h > 0 ? String(format: "%02d:%02d:%02d", h, m, s) : String(format: "%02d:%02d", m, s)
    }
}

private struct ModeSegmentedControl: View {
    let activeIndex: Int
    let labels: [String]
    let isDisabled: Bool
    let onSelect: (Int) -> Void

    var body: some View {
        let segWidth: CGFloat = 118
        ZStack(alignment: .leading) {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(RelayTheme.platinum)
                .frame(width: segWidth, height: 36)
                .offset(x: CGFloat(activeIndex) * segWidth)
                .animation(.easeOut(duration: 0.2), value: activeIndex)

            HStack(spacing: 0) {
                ForEach(0..<labels.count, id: \.self) { idx in
                    Button(action: { onSelect(idx) }) {
                        Text(labels[idx])
                            .font(.system(size: 13.5, weight: .semibold))
                            .foregroundColor(activeIndex == idx ? RelayTheme.darkText : RelayTheme.textPrimary)
                            .frame(width: segWidth, height: 36)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .disabled(isDisabled)
                }
            }
        }
        .padding(4)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Color.white.opacity(0.07))
                .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color.white.opacity(0.10), lineWidth: 1))
        )
    }
}
