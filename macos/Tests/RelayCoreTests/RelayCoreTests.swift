import Compression
import CryptoKit
import Foundation
@testable import RelayCore
import XCTest

final class RelayCoreTests: XCTestCase {
    private func makeQtCompressedVpnUri(from jsonObject: [String: Any]) throws -> String {
        let rawData = try JSONSerialization.data(withJSONObject: jsonObject)
        let rawBytes = Array(rawData)
        var dst = [UInt8](repeating: 0, count: max(rawBytes.count * 2, 1024))
        let encodedCount = rawBytes.withUnsafeBufferPointer { srcPtr -> Int in
            dst.withUnsafeMutableBufferPointer { dstPtr -> Int in
                compression_encode_buffer(
                    dstPtr.baseAddress!,
                    dstPtr.count,
                    srcPtr.baseAddress!,
                    rawBytes.count,
                    nil,
                    COMPRESSION_ZLIB
                )
            }
        }
        XCTAssertGreaterThan(encodedCount, 0)

        let len = UInt32(rawBytes.count)
        var packet: [UInt8] = [
            UInt8((len >> 24) & 0xFF),
            UInt8((len >> 16) & 0xFF),
            UInt8((len >> 8) & 0xFF),
            UInt8(len & 0xFF),
            0x78, 0x9C
        ]
        packet.append(contentsOf: dst.prefix(encodedCount))
        packet.append(contentsOf: [0x00, 0x00, 0x00, 0x00]) // dummy Adler-32 trailer

        let b64 = Data(packet).base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
        return "vpn://\(b64)"
    }

    func testAmneziaUriDecoderDecodesAwgAndXray() throws {
        let privKey = Data(repeating: 1, count: 32).base64EncodedString()
        let pubKey = Data(repeating: 2, count: 32).base64EncodedString()
        let awgIni = """
        [Interface]
        Address = 10.8.1.2/32
        DNS = $PRIMARY_DNS, $SECONDARY_DNS
        PrivateKey = \(privKey)
        Jc = 4
        Jmin = 40
        Jmax = 70
        S1 = 15
        S2 = 20
        H1 = 100
        H2 = 200
        H3 = 300
        H4 = 400

        [Peer]
        PublicKey = \(pubKey)
        Endpoint = 1.2.3.4:51820
        AllowedIPs = 0.0.0.0/0
        """
        let lastConfigData = try JSONSerialization.data(withJSONObject: ["config": awgIni])
        let lastConfigJson = String(data: lastConfigData, encoding: .utf8)!
        let awgRoot: [String: Any] = [
            "description": "Mac VPS",
            "containers": [
                ["container": "amnezia-awg", "awg": ["last_config": lastConfigJson]]
            ]
        ]
        let awgUri = try makeQtCompressedVpnUri(from: awgRoot)
        let decodedAwg = try AmneziaUriDecoder.decodeUniversalVpnUri(awgUri)
        XCTAssertEqual(decodedAwg.name, "Mac VPS")
        XCTAssertEqual(decodedAwg.protocolType, .amneziaWg)
        XCTAssertTrue(decodedAwg.configContent.contains("1.1.1.1, 1.0.0.1"))

        let xrayConfig: [String: Any] = [
            "outbounds": [[
                "protocol": "vless",
                "settings": ["vnext": [[
                    "address": "xray.example.com",
                    "port": 443,
                    "users": [["id": "11111111-2222-3333-4444-555555555555", "flow": "xtls-rprx-vision"]]
                ]]],
                "streamSettings": [
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": [
                        "serverName": "www.apple.com",
                        "publicKey": "TEST_PBK",
                        "shortId": "abcd",
                        "fingerprint": "chrome"
                    ]
                ]
            ]]
        ]
        let xrayStr = String(data: try JSONSerialization.data(withJSONObject: xrayConfig), encoding: .utf8)!
        let xrayRoot: [String: Any] = [
            "description": "XRay Node",
            "containers": [["container": "amnezia-xray", "xray": ["last_config": xrayStr]]]
        ]
        let xrayUri = try makeQtCompressedVpnUri(from: xrayRoot)
        let decodedXray = try AmneziaUriDecoder.decodeUniversalVpnUri(xrayUri)
        XCTAssertEqual(decodedXray.protocolType, .vless)
        XCTAssertTrue(decodedXray.configContent.hasPrefix("vless://"))
        XCTAssertTrue(decodedXray.configContent.contains("pbk=TEST_PBK"))
    }

    func testWireGuardConfigParserAndUapi() throws {
        let privKey = Data(repeating: 0xAA, count: 32).base64EncodedString()
        let pubKey = Data(repeating: 0xBB, count: 32).base64EncodedString()
        let ini = """
        [Interface]
        Address = 10.8.1.5/32
        DNS = 1.1.1.1
        PrivateKey = \(privKey)
        Jc = 5
        S1 = 12

        [Peer]
        PublicKey = \(pubKey)
        Endpoint = 203.0.113.10:51820
        AllowedIPs = 0.0.0.0/0
        PersistentKeepalive = 25
        """
        let parsed = try WireGuardConfigParser.parse(ini)
        XCTAssertEqual(parsed.endpointHost, "203.0.113.10")
        XCTAssertEqual(parsed.endpointPort, 51820)
        XCTAssertEqual(parsed.awgParams["jc"], "5")
        let uapi = try WireGuardConfigParser.buildUapiConfig(parsed)
        XCTAssertTrue(uapi.contains("set=1"))
        XCTAssertTrue(uapi.contains("jc=5"))
        XCTAssertTrue(uapi.contains("s1=12"))
        XCTAssertTrue(uapi.contains("persistent_keepalive_interval=25"))
        XCTAssertTrue(uapi.contains(String(repeating: "aa", count: 32)))
    }

    func testProxyUriParserAndMacSingBoxConfig() throws {
        let vless = "vless://11111111-2222-3333-4444-555555555555@example.com:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=PUBKEY&sid=0102#DE"
        let hy2 = "hy2://secret@hy.example.com:8443?obfs=salamander&obfs-password=obfspw&insecure=1#HY2"
        let tr = "trojan://pass@tr.example.com:443?type=ws&path=%2Fws&host=ws.example.com#TR"
        let sipCreds = Data("aes-256-gcm:pw123".utf8).base64EncodedString().replacingOccurrences(of: "=", with: "")
        let ssSip = "ss://\(sipCreds)@ss.example.com:8388#SS"
        let legacyPayload = Data("chacha20-ietf-poly1305:pw@old.example.com:9000".utf8).base64EncodedString().replacingOccurrences(of: "=", with: "")
        let ssLegacy = "ss://\(legacyPayload)#Legacy"

        let batch = try ProxyUriParser.parseImportText([vless, hy2, tr, ssSip, ssLegacy].joined(separator: "\n"))
        XCTAssertEqual(batch.count, 5)
        XCTAssertEqual(batch[0].protocolType, .vless)
        XCTAssertEqual(batch[1].protocolType, .hysteria2)
        XCTAssertEqual(batch[2].protocolType, .trojan)
        XCTAssertEqual(batch[3].protocolType, .shadowsocks)
        XCTAssertEqual(batch[4].protocolType, .shadowsocks)

        let sbJson = try ProxyUriParser.buildSingBoxConfig(profile: batch[0], clashApiPort: 19090)
        let root = try JSONSerialization.jsonObject(with: Data(sbJson.utf8)) as! [String: Any]
        let inbound = (root["inbounds"] as! [[String: Any]])[0]
        // macOS must NOT specify non-utun interface_name
        XCTAssertNil(inbound["interface_name"])
        XCTAssertEqual(inbound["type"] as? String, "tun")

        let byeDpiJson = try ProxyUriParser.buildByeDpiTunSingBoxConfig(socksPort: 1080, clashApiPort: 19091)
        XCTAssertTrue(byeDpiJson.contains("\"socks\""))
        XCTAssertTrue(byeDpiJson.contains("ciadpi"))
    }

    func testSubscriptionServiceAndByeDpiPresets() throws {
        let raw = "vless://11111111-2222-3333-4444-555555555555@a.example.com:443?security=tls#One\nhy2://pw@b.example.com:443#Two"
        let b64 = Data(raw.utf8).base64EncodedString()
        let parsed = try SubscriptionService.parseSubscriptionPayload(b64, subscriptionId: "sub1")
        XCTAssertEqual(parsed.count, 2)
        XCTAssertEqual(parsed[0].subscriptionId, "sub1")

        let tokens = ByeDpiPresets.splitArguments("--split 1 --hostlist \"/my path/list.txt\" --tlsrec 1+s")
        XCTAssertEqual(tokens, ["--split", "1", "--hostlist", "/my path/list.txt", "--tlsrec", "1+s"])
    }

    func testGameWatcherTransitionsAndOverride() async {
        var settings = AppSettings(
            autoSwitchForGames: true,
            switchFromOffOnGame: false,
            returnToVpnDelaySeconds: 5,
            gameRules: [GameRule(executable: "cs2_osx64", displayTitle: "CS2", action: .byeDpi)]
        )
        var mode: OperatingMode = .vpn
        var processes: [String] = ["Finder"]
        var now = Date(timeIntervalSince1970: 1000)

        let watcher = GameWatcher(
            settingsProvider: { settings },
            currentModeProvider: { mode },
            switchAction: { target, _, _ in mode = target },
            processNamesProvider: { processes },
            clock: { now },
            pollInterval: 3600
        )

        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .vpn)

        processes = ["Finder", "cs2_osx64"]
        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .byeDpi)

        // Manual override while game runs
        mode = .vpn
        watcher.notifyManualModeChange()
        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .vpn)

        // Exit & re-launch
        processes = ["Finder"]
        await watcher.evaluateOnce()
        processes = ["Finder", "cs2_osx64"]
        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .byeDpi)

        // Exit debounce
        processes = ["Finder"]
        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .byeDpi)
        now = now.addingTimeInterval(6)
        await watcher.evaluateOnce()
        XCTAssertEqual(mode, .vpn)
        settings.autoSwitchForGames = false
    }

    func testAppUpdaterParsingAndChecksum() throws {
        XCTAssertEqual(AppVersion.parse("v1.0.0"), AppVersion(1, 0, 0))
        XCTAssertTrue(AppVersion.parse("v1.2.0")! > AppVersion.parse("1.1.9")!)

        let json: [String: Any] = [
            "tag_name": "v1.2.0",
            "body": "## Changes\n- Added macOS build",
            "html_url": "https://github.com/listentothesoloist/Relay/releases/tag/v1.2.0",
            "assets": [
                [
                    "name": "Relay-v1.2.0-macos-arm64.zip",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.2.0/Relay-v1.2.0-macos-arm64.zip",
                    "size": 5000000
                ],
                [
                    "name": "checksums.txt",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.2.0/checksums.txt",
                    "size": 100
                ]
            ]
        ]
        let rel = try AppUpdater.parseReleaseJson(try JSONSerialization.data(withJSONObject: json), arch: "arm64")
        XCTAssertEqual(rel.tagName, "v1.2.0")
        XCTAssertEqual(rel.assetName, "Relay-v1.2.0-macos-arm64.zip")
        XCTAssertNotNil(rel.checksumsUrl)

        let fakeHash = String(repeating: "a", count: 64)
        let checksums = "\(fakeHash.uppercased())  Relay-v1.2.0-macos-arm64.zip\n"
        XCTAssertEqual(AppUpdater.parseExpectedSha256(checksumsContent: checksums, assetName: "Relay-v1.2.0-macos-arm64.zip"), fakeHash)
    }

    func testSettingsStoreRoundTrip() {
        let tmpURL = FileManager.default.temporaryDirectory
            .appendingPathComponent("relay-settings-test-\(UUID().uuidString)/settings.json")
        defer { try? FileManager.default.removeItem(at: tmpURL.deletingLastPathComponent()) }

        let store = SettingsStore(customSettingsURL: tmpURL)
        var s = AppSettings()
        s.language = .en
        s.byeDpiRoutingMode = .tunViaSingBox
        s.profiles = [VpnProfile(name: "Test", protocolType: .vless, configContent: "vless://test")]
        store.save(s)

        let loaded = store.load()
        XCTAssertEqual(loaded.language, .en)
        XCTAssertEqual(loaded.byeDpiRoutingMode, .tunViaSingBox)
        XCTAssertEqual(loaded.profiles.first?.name, "Test")
    }

    func testMacBinaryDownloaderAssetSelection() throws {
        let relayRelease: [String: Any] = [
            "tag_name": "v1.1.1",
            "assets": [
                [
                    "name": "Relay-v1.1.1-macos-arm64.zip",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.1/Relay-v1.1.1-macos-arm64.zip",
                    "size": 1000000
                ],
                [
                    "name": "amneziawg-go-darwin-arm64.tar.gz",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.1/amneziawg-go-darwin-arm64.tar.gz",
                    "size": 3000000
                ],
                [
                    "name": "amneziawg-go-darwin-amd64.tar.gz",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.1/amneziawg-go-darwin-amd64.tar.gz",
                    "size": 3100000
                ],
                [
                    "name": "ciadpi-darwin-arm64.tar.gz",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.1/ciadpi-darwin-arm64.tar.gz",
                    "size": 150000
                ],
                [
                    "name": "ciadpi-darwin-amd64.tar.gz",
                    "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.1/ciadpi-darwin-amd64.tar.gz",
                    "size": 160000
                ]
            ]
        ]
        let relayData = try JSONSerialization.data(withJSONObject: relayRelease)

        XCTAssertEqual(try AmneziaWgDownloader.selectAsset(from: relayData, arch: "arm64").assetName, "amneziawg-go-darwin-arm64.tar.gz")
        XCTAssertEqual(try AmneziaWgDownloader.selectAsset(from: relayData, arch: "amd64").assetName, "amneziawg-go-darwin-amd64.tar.gz")
        XCTAssertEqual(try ByeDpiDownloader.selectAsset(from: relayData, arch: "arm64").assetName, "ciadpi-darwin-arm64.tar.gz")
        XCTAssertEqual(try ByeDpiDownloader.selectAsset(from: relayData, arch: "amd64").assetName, "ciadpi-darwin-amd64.tar.gz")

        let sbRelease: [String: Any] = [
            "tag_name": "v1.14.13",
            "assets": [
                [
                    "name": "sing-box-1.14.13-darwin-amd64-legacy-macos-10.13.tar.gz",
                    "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.13/sing-box-1.14.13-darwin-amd64-legacy-macos-10.13.tar.gz",
                    "size": 20000000
                ],
                [
                    "name": "sing-box-1.14.13-darwin-arm64.tar.gz",
                    "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.13/sing-box-1.14.13-darwin-arm64.tar.gz",
                    "size": 21000000
                ]
            ]
        ]
        let sbData = try JSONSerialization.data(withJSONObject: sbRelease)
        XCTAssertEqual(try SingBoxDownloader.selectAsset(from: sbData, arch: "arm64").assetName, "sing-box-1.14.13-darwin-arm64.tar.gz")
    }
}
