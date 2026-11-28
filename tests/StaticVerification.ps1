$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$distRoot = Join-Path $projectRoot 'dist'
$exePath = Join-Path $distRoot 'GameSessionLauncher.exe'
$configPath = Join-Path $distRoot 'profiles.json'
$sourcePath = Join-Path $projectRoot 'src\GameSessionLauncher.cs'
$autoStartSourcePath = Join-Path $projectRoot 'src\UiAutomationAutoStart.cs'
$manifestPath = Join-Path $projectRoot 'src\GameSessionLauncher.exe.manifest'
$buildPath = Join-Path $projectRoot 'build.ps1'

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "実行ファイルがありません。先にbuild.ps1を実行してください。"
}
if (-not (Test-Path -LiteralPath $configPath)) {
    throw "設定ファイルがありません。先にbuild.ps1を実行してください。"
}

$config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
if ($config.profiles.Count -ne 3) {
    throw "プロファイル数が3ではありません。"
}

$expectedNames = @('bluearchive', 'arknights', 'endfield')
foreach ($name in $expectedNames) {
    $profile = $config.profiles | Where-Object { $_.name -eq $name }
    if ($null -eq $profile) {
        throw "プロファイルがありません: $name"
    }
    if (-not (Test-Path -LiteralPath $profile.launcherPath)) {
        throw "ランチャーが見つかりません: $($profile.launcherPath)"
    }
    if (-not (Test-Path -LiteralPath $profile.gamePath)) {
        throw "ゲーム本体が見つかりません: $($profile.gamePath)"
    }
    foreach ($closePath in $profile.closePaths) {
        if (-not (Test-Path -LiteralPath $closePath)) {
            throw "終了対象が見つかりません: $closePath"
        }
    }
}

$source = Get-Content -LiteralPath $sourcePath -Raw
$autoStartSource = Get-Content -LiteralPath $autoStartSourcePath -Raw
$manifest = Get-Content -LiteralPath $manifestPath -Raw
$build = Get-Content -LiteralPath $buildPath -Raw
if ($source -match '\.Kill\s*\(') {
    throw '強制終了APIが含まれています。'
}
if ($source -notmatch 'WmClose') {
    throw '通常終了要求の実装が見つかりません。'
}
if ($manifest -notmatch 'requireAdministrator') {
    throw '管理者権限マニフェストの設定が見つかりません。'
}
if ($source -notmatch '--auto-start' -or $source -notmatch 'AutoStart') {
    throw '--auto-start の実装が見つかりません。'
}
if ($source -notmatch 'force-renderer-accessibility=complete') {
    throw 'アクセシビリティ強制起動フラグが見つかりません。'
}
if ($autoStartSource -notmatch 'InvokePattern' -or
    $autoStartSource -notmatch 'SetApartmentState\(ApartmentState\.MTA\)' -or
    $autoStartSource -notmatch 'SearchTimeoutMilliseconds = 120000' -or
    $autoStartSource -notmatch 'There is no retry after Invoke') {
    throw 'UIA自動開始の安全境界が見つかりません。'
}
if ($build -notmatch 'UiAutomationAutoStart\.cs' -or
    $build -notmatch 'UIAutomationClient' -or
    $build -notmatch 'UIAutomationTypes') {
    throw 'UIAソースまたは参照のビルド設定が見つかりません。'
}

Write-Output 'Static verification passed.'
