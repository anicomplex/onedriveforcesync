// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "OneDriveForceSync",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "OneDriveForceSync", targets: ["OneDriveForceSync"])],
    targets: [
        .executableTarget(name: "OneDriveForceSync", linkerSettings: [.linkedLibrary("sqlite3")])
    ]
)
