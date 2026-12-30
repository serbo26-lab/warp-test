#Requires -Version 7.2
[CmdletBinding()]
param([string]$CoreArchive)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Build on Windows x64.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
if ($CoreArchive) { $CoreArchive = (Resolve-Path -LiteralPath $CoreArchive).Path }
function Invoke-Sdk {
    & dotnet @args
    if ($LASTEXITCODE) { throw "dotnet $($args[0]) failed" }
}
function Assert-Digest($File,$Hash) {
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Hash) { throw "Unexpected SHA256 for $File" }
}
Push-Location $root
try {
    $out = Join-Path $root 'artifacts'
    $stage = Join-Path $out ([guid]::NewGuid().ToString('N'))
    $app = Join-Path $stage 'portable'
    $qa = Join-Path $stage 'qa'
    $assetsDir = Join-Path $stage 'resources'
    $legal = Join-Path $assetsDir 'licenses'
    New-Item -ItemType Directory -Path $qa,$app,$legal,"$assetsDir\engine" -Force | Out-Null
    if (!$CoreArchive) {
        $CoreArchive = Join-Path $stage 'engine.zip'
        $url = 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.35/mihomo-windows-amd64-compatible-v1.19.35.zip'
        & curl.exe -fsSL --retry 3 -o $CoreArchive $url
        if ($LASTEXITCODE) { throw 'Could not download engine' }
    }
    Assert-Digest $CoreArchive EF7DD4DFD66A3C0F89325B6A69A946CA0962F5419C2E35DF70D64647CDE5DC6A
    [IO.Compression.ZipFile]::ExtractToDirectory($CoreArchive,"$stage\core")
    $core = "$assetsDir\engine\mihomo.exe"
    Copy-Item -LiteralPath "$stage\core\mihomo-windows-amd64-compatible.exe" -Destination $core
    Assert-Digest $core C9FD94DDD922BBF0151D046F3B3DB4F4BE02DA9F8BFC32CF288ACDE0CD507F27

    Invoke-Sdk restore tests --locked-mode
    Invoke-Sdk run --project tests -c Release --no-restore -- --fixture "$qa\test.json" --core $core
    Copy-Item -LiteralPath "$qa\test.json" -Destination "$qa\copy.json"
    & ./analyzer/Merge-Reports.ps1 -InputDirectory $qa -OutputPath "$qa\check.xlsx"
    $book = [IO.Compression.ZipFile]::OpenRead("$qa\check.xlsx")
    try {
        $reader = [IO.StreamReader]::new($book.GetEntry('xl/worksheets/sheet1.xml').Open())
        try { $sheet = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($sheet.worksheet.sheetData.row.Count -ne 5) { throw 'Repeated reports must count only once' }
    } finally { $book.Dispose() }

    Invoke-Sdk restore app --locked-mode
    Invoke-Sdk build app -c Release --no-restore
    Copy-Item -LiteralPath 'docs\START.txt' -Destination $assetsDir
    Copy-Item -LiteralPath 'LICENSE','NOTICE.md' -Destination $legal
    $assets = Get-Content app/obj/project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $packages = @($assets.packageFolders.Keys)[0]
    $runtimeConfig = Get-Content 'app/bin/Release/net10.0-windows/win-x64/Original Network Tester.runtimeconfig.json' -Raw | ConvertFrom-Json
    $runtime = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
    foreach ($pair in @{
        'BouncyCastle.md'='bouncycastle.cryptography\2.7.0\LICENSE.md'
        'Runtime.txt'="microsoft.netcore.app.runtime.win-x64\$runtime\LICENSE.TXT"
        'Desktop.txt'="microsoft.windowsdesktop.app.runtime.win-x64\$runtime\LICENSE"
        'Runtime-Notices.txt'="microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT"
        'DataProtection-Notices.txt'='system.security.cryptography.protecteddata\10.0.0\THIRD-PARTY-NOTICES.TXT'
    }.GetEnumerator()) {
        Copy-Item -LiteralPath (Join-Path $packages $pair.Value) -Destination (Join-Path $legal $pair.Key)
    }
    Invoke-Sdk publish app -c Release --no-restore -o $app "-p:PortableAssets=$assetsDir"
    $exe = 'Original Network Tester.exe'
    if (@(Get-ChildItem -LiteralPath $app -Force).Count -ne 1 -or !(Test-Path -LiteralPath "$app\$exe" -PathType Leaf)) {
        throw 'Expected one portable EXE'
    }
    $check = Start-Process -FilePath "$app\$exe" -ArgumentList '--verify-package' -WorkingDirectory $qa -WindowStyle Hidden -PassThru
    if (!$check.WaitForExit(60000)) { $check.Kill(); throw 'Package check timed out' }
    if ($check.ExitCode -ne 0) { throw 'Packaged engine or documentation missing' }
    $zip = Join-Path $out 'Original-Network-Tester-win-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($app,"$stage\portable.zip")
    [IO.File]::Move("$stage\portable.zip",$zip,$true)
    [IO.File]::Move("$app\$exe","$out\$exe",$true)
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $zip)" | Set-Content -Encoding ascii -LiteralPath "$zip.sha256"
    Write-Host "Ready: $zip"
} finally { Pop-Location }
