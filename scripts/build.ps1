[CmdletBinding()]
param(
    [switch]$IncludeCuda,
    [switch]$Portable
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$project = Split-Path -Parent $PSScriptRoot
$build = Join-Path $project '.build'
[xml]$projectFile = Get-Content -LiteralPath (Join-Path $project 'native/HereSprint.csproj') -Raw
$numericVersion = [string]($projectFile.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
$displayVersion = [string]($projectFile.Project.PropertyGroup | ForEach-Object { $_.InformationalVersion } | Where-Object { $_ } | Select-Object -First 1)
if (-not $numericVersion) { throw 'native/HereSprint.csproj is missing a Version value.' }
$version = if ($displayVersion) { $displayVersion } else { $numericVersion }
$release = Join-Path $project "release/v$version"
New-Item -ItemType Directory -Force -Path $build,$release | Out-Null

function Get-RelativePath([string]$Base, [string]$Path) {
    $prefix = [IO.Path]::GetFullPath($Base).TrimEnd('') + ''
    $full = [IO.Path]::GetFullPath($Path)
    if (!$full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Path is outside $Base"
    }
    return $full.Substring($prefix.Length)
}

function Assert-Exited([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step stopped with exit code $LASTEXITCODE." }
}

function Get-Pinned([string]$url, [string]$name, [string]$digest) {
    $path = Join-Path $build $name
    if (!(Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path).Hash -ne $digest) {
        $temporary = "$path.incoming"
        & curl.exe -fLsS --retry 2 --connect-timeout 15 --max-time 750 --output $temporary $url
        Assert-Exited "Download of $name"
        if ((Get-FileHash -LiteralPath $temporary).Hash -ne $digest) { throw "$name failed its checksum." }
        Move-Item -LiteralPath $temporary -Destination $path -Force
    }
    return $path
}

function Get-MicrosoftSetup([string]$url, [string]$name) {
    $destination = Join-Path $build $name
    $valid = $false
    if (Test-Path -LiteralPath $destination) {
        $signature = Get-AuthenticodeSignature -LiteralPath $destination
        $valid = $signature.Status -eq 'Valid' -and $signature.SignerCertificate.Subject -match 'CN=Microsoft Corporation'
    }
    if (!$valid) {
        $temporary = "$destination.incoming.exe"
        & curl.exe -fLsS --retry 1 --connect-timeout 15 --max-time 80 --output $temporary $url
        Assert-Exited "Download of $name"
        $signature = Get-AuthenticodeSignature -LiteralPath $temporary
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation') {
            throw "$name is missing a valid Microsoft signature."
        }
        Move-Item -LiteralPath $temporary -Destination $destination -Force
    }
    return $destination
}

Push-Location $project
try {
    $source = 'https://github.com/ggml-org/llama.cpp/releases/download/b13580'
    $payload = Join-Path $build ('payload-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $payload | Out-Null
    $runtimeArchives = @(
        @('cpu', 'llama-b13580-bin-win-cpu-x64.zip', '227b0c48d9f150eaa96b9fe5f62cd58809cb7075fe365225db90bdf5d8e51159'),
        @('vulkan', 'llama-b13580-bin-win-vulkan-x64.zip', 'e2bae246029461e57577ca994cb8f97f0c28fbd65d27d6bfa61439826c809e8f')
    )
    if ($IncludeCuda) {
        $runtimeArchives += ,@('cuda', 'llama-b13580-bin-win-cuda-12.4-x64.zip', '5fca68d97dca57d267a615b299eef90f10c1350ee08b289b3ef91b4e7ff01afb')
        $runtimeArchives += ,@('cuda', 'cudart-llama-bin-win-cuda-12.4-x64.zip', '8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6')
    }
    foreach ($asset in $runtimeArchives) {
        $kind, $name, $digest = $asset
        $archive = Get-Pinned "$source/$name" $name $digest
        $staging = Join-Path $build ('archive-' + $kind)
        $destination = Join-Path $payload "runtime/$kind"
        New-Item -ItemType Directory -Force -Path $staging,$destination | Out-Null
        & tar.exe -xf $archive -C $staging
        Assert-Exited "Extracting $name"
        $files = Get-ChildItem -LiteralPath $staging -Recurse -File | Where-Object {
            $_.Name -match '^(?:ggml.*\.dll|llama(?:-common|-server-impl)?\.dll|llama-server\.exe|mtmd\.dll|libomp\.dll|cudart64.*\.dll|cublas.*\.dll|LICENSE.*)$'
        }
        foreach ($file in $files) {
            Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
        }
    }

    if (!(Test-Path -LiteralPath 'node_modules/vite')) {
        & npm ci
        Assert-Exited 'Installing frontend dependencies'
    }
    & npm run build
    Assert-Exited 'Building the frontend'
    & dotnet publish 'native/HereSprint.csproj' -c Release -r win-x64 --self-contained true -p:DebugType=None -o $payload
    Assert-Exited 'Building the Windows application'
    Copy-Item -LiteralPath 'dist' -Destination (Join-Path $payload 'ui') -Recurse

    $notices = Join-Path $payload 'Notices'
    New-Item -ItemType Directory -Force $notices | Out-Null
    $llamaLicense = Join-Path $build 'llama-LICENSE.txt'
    & curl.exe -fLsS --retry 1 --max-time 30 'https://raw.githubusercontent.com/ggml-org/llama.cpp/b13580/LICENSE' -o $llamaLicense
    Assert-Exited 'Fetching the upstream license'
    Copy-Item -LiteralPath $llamaLicense -Destination $notices
    Copy-Item -LiteralPath 'docs/THIRD_PARTY.md' -Destination $notices
    Copy-Item -LiteralPath 'LICENSE' -Destination (Join-Path $notices 'HereSprint-LICENSE.txt')
    $skiaLicenses = Join-Path $notices 'SkiaSharp'
    New-Item -ItemType Directory -Force $skiaLicenses | Out-Null
    $assets = Get-Content -LiteralPath 'native/obj/project.assets.json' -Raw | ConvertFrom-Json
    $packageRoots = $assets.packageFolders.PSObject.Properties.Name
    foreach ($license in 'LICENSE.txt','THIRD-PARTY-NOTICES.txt') {
        $file = $packageRoots | ForEach-Object { Join-Path $_ "skiasharp.nativeassets.win32/4.159.0/$license" } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$file) { throw "Missing SkiaSharp notice: $license" }
        Copy-Item -LiteralPath $file -Destination $skiaLicenses
    }
    & curl.exe -fLsS --retry 1 --max-time 30 'https://raw.githubusercontent.com/utelle/SQLite3MultipleCiphers/v2.8.0/LICENSE' -o (Join-Path $notices 'SQLite3MC-LICENSE.txt')
    Assert-Exited 'Fetching the SQLite3 Multiple Ciphers license'
    Get-ChildItem -LiteralPath 'node_modules' -Recurse -File | Where-Object { $_.Name -match '^(?:LICEN[CS]E|COPYING|NOTICE)(?:\.|$)' } |
        ForEach-Object {
            $name = Get-RelativePath (Join-Path $project 'node_modules') $_.FullName
            "--- $name ---"
            Get-Content -LiteralPath $_.FullName -Raw
        } | Set-Content -LiteralPath (Join-Path $notices 'FrontendLicenses.txt')

    $nsis = Get-Pinned 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.11/nsis-3.11.zip' 'nsis-3.11.zip' 'c7d27f780ddb6cFFb4730138cd1591e841f4b7edb155856901cdf5f214394fa1'
    $compiler = Join-Path $build 'nsis-3.11/makensis.exe'
    if (!(Test-Path -LiteralPath $compiler)) {
        & tar.exe -xf $nsis -C $build
        Assert-Exited 'Extracting NSIS'
    }

    $webview = Get-MicrosoftSetup 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' 'MicrosoftEdgeWebview2Setup.exe'
    $vc = Get-MicrosoftSetup 'https://aka.ms/vc14/vc_redist.x64.exe' 'vc_redist.x64.exe'
    $uninstall = Join-Path $build 'uninstall-files.nsh'
    $commands = foreach ($file in Get-ChildItem -LiteralPath $payload -Recurse -File) {
        'Delete "$INSTDIR\' + (Get-RelativePath $payload $file.FullName) + '"'
    }
    $commands += foreach ($folder in Get-ChildItem -LiteralPath $payload -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending) {
        'RMDir "$INSTDIR\' + (Get-RelativePath $payload $folder.FullName) + '"'
    }
    $commands | Set-Content -LiteralPath $uninstall -Encoding utf8
    $suffix = if ($IncludeCuda) { '-CUDA' } else { '' }
    $setup = Join-Path $release "HereSprint-$version-windows-x64$suffix-setup.exe"
    & $compiler /V3 "/DPAYLOAD=$payload" "/DSETUP=$setup" "/DVERSION=$version" "/DNUMVERSION=$numericVersion" "/DWEBVIEW=$webview" "/DVCREDIST=$vc" "/DUNINSTALL_FILES=$uninstall" "/DAPPICON=$(Join-Path $project 'native/HereSprint.ico')" 'installer/HereSprint.nsi'
    Assert-Exited 'Building the installer'

    $artifacts = @($setup)
    if ($Portable) {
        $zip = Join-Path $release "HereSprint-$version-windows-x64$suffix-portable.zip"
        [System.IO.Compression.ZipFile]::CreateFromDirectory($payload, "$zip.incoming", [System.IO.Compression.CompressionLevel]::Fastest, $false)
        Move-Item -LiteralPath "$zip.incoming" -Destination $zip -Force
        $artifacts += $zip
    }
    $checksums = Join-Path $release 'SHA256SUMS.txt'
    $lines = foreach ($artifact in $artifacts) {
        $digest = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
        "$digest  $([IO.Path]::GetFileName($artifact))"
    }
    [IO.File]::WriteAllText($checksums, (($lines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))
    Get-FileHash -LiteralPath $setup
} finally {
    Pop-Location
}
