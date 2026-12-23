#!/bin/bash
# 在 Linux / macOS 上交叉构建 Windows 版（需要 .NET SDK 8+）。输出 dist/OneDriveForceSync.exe
set -euo pipefail
cd "$(dirname "$0")"
dotnet run --project windows/tests/CoreTests.csproj -c Release
dotnet build windows/OneDriveForceSync.csproj -c Release
echo "已生成 dist/OneDriveForceSync.exe"
