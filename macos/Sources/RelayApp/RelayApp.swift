import AppKit
import RelayCore
import SwiftUI

@main
struct RelayApp: App {
    @NSApplicationDelegateAdaptor(RelayAppDelegate.self) var appDelegate
    @StateObject private var vm = AppViewModel()
    @Environment(\.openWindow) private var openWindow

    var body: some Scene {
        Window("Relay", id: "main") {
            MainView(vm: vm)
                .frame(minWidth: 780, minHeight: 540)
                .preferredColorScheme(.dark)
                .onAppear {
                    appDelegate.viewModel = vm
                    if vm.settings.startMinimized {
                        DispatchQueue.main.async {
                            NSApp.windows.first { $0.title == "Relay" }?.close()
                        }
                    }
                }
        }
        .defaultSize(width: 900, height: 620)
        .windowStyle(.titleBar)

        MenuBarExtra {
            MenuBarContent(vm: vm, openMainWindow: {
                openWindow(id: "main")
                NSApp.activate(ignoringOtherApps: true)
            })
        } label: {
            Image(systemName: menuBarIconName)
        }
    }

    private var menuBarIconName: String {
        switch vm.engineState {
        case .vpn: return "lock.shield.fill"
        case .byeDpi: return "bolt.shield.fill"
        case .error: return "exclamationmark.shield.fill"
        default: return "shield"
        }
    }
}

final class RelayAppDelegate: NSObject, NSApplicationDelegate {
    weak var viewModel: AppViewModel?
    private var isCleaningUp = false

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard !isCleaningUp, let vm = viewModel else { return .terminateNow }
        if vm.activeMode == .off { return .terminateNow }

        isCleaningUp = true
        Task { @MainActor in
            await vm.shutdownForQuit()
            sender.reply(toApplicationShouldTerminate: true)
        }
        return .terminateLater
    }
}

private struct MenuBarContent: View {
    @ObservedObject var vm: AppViewModel
    let openMainWindow: () -> Void

    var body: some View {
        Button(vm.t("common_open")) { openMainWindow() }
        Divider()

        Button(action: { vm.switchModeFromUser(.vpn, sourceKey: "source_menubar") }) {
            Text(vm.engineState == .vpn ? "● VPN" : "VPN")
        }
        Button(action: { vm.switchModeFromUser(.byeDpi, sourceKey: "source_menubar") }) {
            Text(vm.engineState == .byeDpi ? "● ByeDPI" : "ByeDPI")
        }
        Button(action: { vm.switchModeFromUser(.off, sourceKey: "source_menubar") }) {
            Text(vm.engineState == .off ? "● \(vm.t("common_off"))" : vm.t("common_off"))
        }

        Divider()

        Toggle(vm.t("home_auto_switch"), isOn: Binding(
            get: { vm.settings.autoSwitchForGames },
            set: { val in vm.saveSettings { $0.autoSwitchForGames = val } }
        ))

        Button(vm.t("home_network_reset")) {
            vm.emergencyReset()
        }

        Divider()

        Button(vm.t("common_exit")) {
            Task { @MainActor in
                await vm.shutdownForQuit()
                NSApp.terminate(nil)
            }
        }
    }
}
