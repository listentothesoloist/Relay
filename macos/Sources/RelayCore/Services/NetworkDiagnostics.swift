import Foundation
import Network

public enum NetworkDiagnostics {
    public static func measureTcpLatency(host: String, port: Int, timeoutSeconds: TimeInterval = 3.0) async -> Int? {
        guard !host.isEmpty, let nwPort = NWEndpoint.Port(rawValue: UInt16(clamping: port)), port > 0 else {
            return nil
        }

        let start = Date()
        return await withCheckedContinuation { continuation in
            let queue = DispatchQueue(label: "com.relay.tcp-ping.\(UUID().uuidString)")
            let connection = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: .tcp)
            let once = OnceBox()

            let finish: @Sendable (Int?) -> Void = { value in
                guard once.tryFinish() else { return }
                connection.cancel()
                continuation.resume(returning: value)
            }

            connection.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    let ms = max(1, Int(Date().timeIntervalSince(start) * 1000.0))
                    finish(ms)
                case .failed, .cancelled:
                    finish(nil)
                default:
                    break
                }
            }

            connection.start(queue: queue)
            queue.asyncAfter(deadline: .now() + timeoutSeconds) {
                finish(nil)
            }
        }
    }

    private final class OnceBox: @unchecked Sendable {
        private let lock = NSLock()
        private var finished = false

        func tryFinish() -> Bool {
            lock.withLock {
                if finished { return false }
                finished = true
                return true
            }
        }
    }

    public static func pingProfile(_ profile: VpnProfile, timeoutSeconds: TimeInterval = 3.0) async -> Int {
        guard let endpoint = ProxyUriParser.extractEndpointDisplay(profile) else {
            return -1
        }
        if let ms = await measureTcpLatency(host: endpoint.host, port: endpoint.port, timeoutSeconds: timeoutSeconds) {
            return ms
        }
        return -1
    }
}
