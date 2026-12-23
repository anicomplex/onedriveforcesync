# 构建 Windows 版：需要 .NET SDK 8 或更高版本（https://dotnet.microsoft.com/download）
# 输出：dist\OneDriveForceSync.exe（单文件，运行时只需 Windows 自带的 .NET Framework 4.8 与 WebView2）
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet run --project windows\tests\CoreTests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw '核心规则测试未通过' }
dotnet build windows\OneDriveForceSync.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw '构建失败' }
Write-Host "已生成 dist\OneDriveForceSync.exe"
