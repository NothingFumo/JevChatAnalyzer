param(
    [switch]$Gpu,
    [switch]$SelfContained,
    [string]$Out = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Out)) {
    $Out = Join-Path $root ($(if ($Gpu) { "publish-gpu" } else { "publish-cpu" }))
}

$cuda = if ($Gpu) { "true" } else { "false" }
$sc = if ($SelfContained) { "true" } else { "false" }
Write-Host "publish: Gpu=$Gpu SelfContained=$SelfContained -> $Out"
dotnet publish (Join-Path $root "src/JevChatAnalyzer.App/JevChatAnalyzer.App.csproj") `
    -c Release -r win-x64 -p:Platform=x64 `
    -p:IncludeCuda=$cuda -p:WindowsAppSDKSelfContained=$sc `
    -o $Out
Write-Host "done: $Out"
