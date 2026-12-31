// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "Relay",
    platforms: [
        .macOS(.v13)
    ],
    products: [
        .library(name: "RelayCore", targets: ["RelayCore"]),
        .executable(name: "Relay", targets: ["RelayApp"])
    ],
    targets: [
        .target(
            name: "RelayCore",
            path: "Sources/RelayCore"
        ),
        .executableTarget(
            name: "RelayApp",
            dependencies: ["RelayCore"],
            path: "Sources/RelayApp"
        ),
        .testTarget(
            name: "RelayCoreTests",
            dependencies: ["RelayCore"],
            path: "Tests/RelayCoreTests"
        )
    ]
)
