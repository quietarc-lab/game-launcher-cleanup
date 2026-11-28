$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceRoot = Join-Path $projectRoot 'src'
$configRoot = Join-Path $projectRoot 'config'
$distRoot = Join-Path $projectRoot 'dist'
$cscPath = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$gacRoot = Join-Path $env:windir 'Microsoft.NET\assembly\GAC_MSIL'
$uiAutomationClientPath = Get-ChildItem -LiteralPath (Join-Path $gacRoot 'UIAutomationClient') -Filter 'UIAutomationClient.dll' -Recurse -File | Select-Object -First 1 -ExpandProperty FullName
$uiAutomationTypesPath = Get-ChildItem -LiteralPath (Join-Path $gacRoot 'UIAutomationTypes') -Filter 'UIAutomationTypes.dll' -Recurse -File | Select-Object -First 1 -ExpandProperty FullName
$windowsBasePath = Get-ChildItem -LiteralPath (Join-Path $gacRoot 'WindowsBase') -Filter 'WindowsBase.dll' -Recurse -File | Select-Object -First 1 -ExpandProperty FullName

if (-not (Test-Path -LiteralPath $cscPath)) {
    throw "標準C#コンパイラが見つかりません: $cscPath"
}
if ([string]::IsNullOrWhiteSpace($uiAutomationClientPath) -or
    [string]::IsNullOrWhiteSpace($uiAutomationTypesPath) -or
    [string]::IsNullOrWhiteSpace($windowsBasePath)) {
    throw 'UI Automation用の.NET Frameworkアセンブリが見つかりません。'
}

New-Item -ItemType Directory -Force -Path $distRoot | Out-Null
$outputExe = Join-Path $distRoot 'GameSessionLauncher.exe'
$manifestPath = Join-Path $sourceRoot 'GameSessionLauncher.exe.manifest'

$sourceFiles = @(
    (Join-Path $sourceRoot 'AssemblyInfo.cs'),
    (Join-Path $sourceRoot 'GameSessionLauncher.cs'),
    (Join-Path $sourceRoot 'UiAutomationAutoStart.cs')
)

& $cscPath `
    /nologo `
    /target:winexe `
    /platform:anycpu `
    /optimize+ `
    /debug:pdbonly `
    "/out:$outputExe" `
    "/win32manifest:$manifestPath" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Runtime.Serialization.dll `
    /reference:System.Windows.Forms.dll `
    "/reference:$uiAutomationClientPath" `
    "/reference:$uiAutomationTypesPath" `
    "/reference:$windowsBasePath" `
    $sourceFiles

if ($LASTEXITCODE -ne 0) {
    throw "ビルドに失敗しました。"
}

Copy-Item -LiteralPath (Join-Path $configRoot 'profiles.json') `
    -Destination (Join-Path $distRoot 'profiles.json') -Force

Write-Output "Built: $outputExe"
