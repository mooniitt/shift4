#!/usr/bin/env pwsh
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $scriptDir "dist"

Write-Host "==> 清理旧构建..." -ForegroundColor Cyan
if (Test-Path $distDir) {
    Remove-Item -Recurse -Force $distDir
}

Write-Host "==> 发布 Windows x64 单文件 Shift4.exe..." -ForegroundColor Cyan
dotnet publish (Join-Path $scriptDir "Shift4.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $distDir

$exePath = Join-Path $distDir "Shift4.exe"
Write-Host "✅ 构建完成: $exePath" -ForegroundColor Green
