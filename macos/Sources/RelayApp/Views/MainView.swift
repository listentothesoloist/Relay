import RelayCore
import SwiftUI

struct MainView: View {
    @ObservedObject var vm: AppViewModel

    var body: some View {
        HStack(spacing: 0) {
            // LEFT SIDEBAR
            VStack(spacing: 0) {
                // Status Pill
                HStack(spacing: 10) {
                    ZStack(alignment: .bottomTrailing) {
                        Circle()
                            .fill(Color(red: 0.18, green: 0.195, blue: 0.225))
                            .frame(width: 36, height: 36)
                            .overlay(
                                Image(systemName: statusIcon)
                                    .font(.system(size: 15, weight: .semibold))
                                    .foregroundColor(statusColor)
                            )
                        Circle()
                            .fill(statusColor)
                            .frame(width: 10, height: 10)
                            .overlay(Circle().stroke(RelayTheme.sidebar, lineWidth: 2))
                    }

                    VStack(alignment: .leading, spacing: 1) {
                        Text("Relay")
                            .font(.system(size: 13.5, weight: .semibold))
                            .foregroundColor(RelayTheme.textPrimary)
                        Text(sidebarStatusText)
                            .font(.system(size: 11.5))
                            .foregroundColor(RelayTheme.textSecondary)
                            .lineLimit(1)
                    }
                    Spacer()
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 8)
                .background(
                    Capsule()
                        .fill(Color(red: 0.135, green: 0.145, blue: 0.17))
                        .overlay(Capsule().stroke(Color.white.opacity(0.07), lineWidth: 1))
                )
                .padding(.bottom, 18)

                // Nav items
                VStack(spacing: 4) {
                    ForEach(SidebarTab.allCases) { tab in
                        SidebarNavButton(
                            title: vm.t(tab.titleKey),
                            icon: tab.icon,
                            isSelected: vm.selectedTab == tab
                        ) {
                            withAnimation(.easeOut(duration: 0.14)) {
                                vm.selectedTab = tab
                            }
                        }
                    }
                }

                Spacer()

                Divider().background(Color.white.opacity(0.08)).padding(.vertical, 8)

                Button(action: {
                    Task { @MainActor in
                        await vm.shutdownForQuit()
                        NSApp.terminate(nil)
                    }
                }) {
                    HStack(spacing: 10) {
                        Image(systemName: "power")
                            .font(.system(size: 14))
                            .frame(width: 22)
                        Text(vm.t("common_exit"))
                            .font(.system(size: 13.5, weight: .medium))
                        Spacer()
                    }
                    .foregroundColor(RelayTheme.textSecondary)
                    .padding(.horizontal, 12)
                    .frame(height: 36)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
            }
            .padding(12)
            .frame(width: 215)
            .background(RelayTheme.sidebar)
            .overlay(
                Rectangle()
                    .fill(Color.white.opacity(0.06))
                    .frame(width: 1),
                alignment: .trailing
            )

            // RIGHT CONTENT CANVAS
            VStack(spacing: 0) {
                if vm.showUpdateBanner, let release = vm.availableUpdate {
                    UpdateBannerView(vm: vm, release: release)
                        .padding(.horizontal, 26)
                        .padding(.top, 16)
                        .transition(.move(edge: .top).combined(with: .opacity))
                }

                Group {
                    switch vm.selectedTab {
                    case .home:
                        HomeView(vm: vm)
                    case .games:
                        GamesView(vm: vm)
                    case .configs:
                        ConfigsView(vm: vm)
                    case .settings:
                        SettingsView(vm: vm)
                    case .logs:
                        LogsView(vm: vm)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .background(RelayTheme.canvas)
        }
        .alert(vm.alertTitle ?? "", isPresented: Binding(
            get: { vm.alertTitle != nil },
            set: { if !$0 { vm.alertTitle = nil; vm.alertMessage = nil } }
        )) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(vm.alertMessage ?? "")
        }
        .sheet(isPresented: $vm.showImportSheet) {
            ImportProfileSheet(vm: vm)
        }
        .sheet(isPresented: $vm.showSteamSheet) {
            SteamPickerSheet(vm: vm)
        }
        .sheet(isPresented: $vm.showRunningAppsSheet) {
            RunningAppsPickerSheet(vm: vm)
        }
    }

    private var statusIcon: String {
        switch vm.engineState {
        case .vpn: return "lock.fill"
        case .byeDpi: return "bolt.fill"
        case .switching: return "arrow.triangle.2.circlepath"
        case .error: return "exclamationmark.triangle.fill"
        case .off: return "shield.fill"
        }
    }

    private var statusColor: Color {
        switch vm.engineState {
        case .vpn, .byeDpi: return RelayTheme.ok
        case .switching: return RelayTheme.warn
        case .error: return RelayTheme.err
        case .off: return RelayTheme.idle
        }
    }

    private var sidebarStatusText: String {
        switch vm.engineState {
        case .vpn: return "VPN"
        case .byeDpi: return "ByeDPI"
        case .switching: return vm.t("status_switching")
        case .error: return vm.t("status_error")
        case .off: return vm.t("common_off")
        }
    }
}

private struct SidebarNavButton: View {
    let title: String
    let icon: String
    let isSelected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                RoundedRectangle(cornerRadius: 2)
                    .fill(isSelected ? RelayTheme.platinum : Color.clear)
                    .frame(width: 3, height: 18)
                Image(systemName: icon)
                    .font(.system(size: 14, weight: .medium))
                    .frame(width: 22)
                Text(title)
                    .font(.system(size: 13.5, weight: isSelected ? .semibold : .medium))
                Spacer()
            }
            .foregroundColor(isSelected ? RelayTheme.textPrimary : RelayTheme.textSecondary)
            .padding(.horizontal, 8)
            .frame(height: 38)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(isSelected ? Color.white.opacity(0.08) : Color.clear)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

private struct UpdateBannerView: View {
    @ObservedObject var vm: AppViewModel
    let release: AppReleaseInfo

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: "arrow.down.circle.fill")
                .font(.system(size: 18))
                .foregroundColor(RelayTheme.platinum)

            VStack(alignment: .leading, spacing: 2) {
                Text(vm.tf("update_banner_title", release.tagName))
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundColor(RelayTheme.textPrimary)
                Text(subtitleText)
                    .font(.system(size: 12))
                    .foregroundColor(RelayTheme.textSecondary)
                    .lineLimit(1)
            }

            Spacer()

            Button(vm.t("update_github")) {
                vm.openUrl(release.htmlUrl)
            }
            .buttonStyle(RelaySecondaryButtonStyle())

            Button(vm.isDownloadingUpdate ? vm.t("common_cancel") : vm.t("update_install")) {
                vm.installUpdate()
            }
            .buttonStyle(RelayPrimaryButtonStyle())

            if !vm.isDownloadingUpdate {
                Button(action: {
                    withAnimation { vm.showUpdateBanner = false }
                }) {
                    Image(systemName: "xmark")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundColor(RelayTheme.textSecondary)
                        .frame(width: 28, height: 28)
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(Color(red: 0.12, green: 0.145, blue: 0.17))
                .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).stroke(RelayTheme.platinum.opacity(0.22), lineWidth: 1))
        )
    }

    private var subtitleText: String {
        if let progress = vm.updateProgressText { return progress }
        let line = AppUpdater.firstReleaseNoteLine(release.releaseNotes)
        return line.isEmpty ? vm.t("update_banner_default") : line
    }
}
