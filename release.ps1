$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Test-Path "node_modules")) { npm install }
npm run build

$zip = Join-Path $PSScriptRoot "host\app.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $PSScriptRoot "dist"), $zip)

$setup = Join-Path $PSScriptRoot "host\webview2-setup.exe"
if (-not (Test-Path $setup) -or (Get-Item $setup).Length -lt 100000) {
  Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $setup
}

if (Test-Path "release") { Remove-Item "release" -Recurse -Force }
dotnet publish "host\ShortDeck.csproj" -c Release -r win-x64 --self-contained true `
  -p:BundleApp=true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -p:PublishReferencesDocumentationFiles=false `
  -o "release"
Get-ChildItem "release\*.xml" -ErrorAction SilentlyContinue | Remove-Item -Force

Get-Item "release\ShortDeck.exe" | Select-Object FullName, Length
