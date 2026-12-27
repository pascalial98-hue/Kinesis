#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Dalamud = (Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'),
    [string]$DotNet = 'dotnet',
    [switch]$UpdateFeed
)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $Dalamud = (Resolve-Path -LiteralPath $Dalamud).Path
    if (-not (Test-Path -LiteralPath (Join-Path $Dalamud 'Dalamud.dll') -PathType Leaf)) { throw 'Missing Dalamud SDK.' }
    $meta = Get-Content -Raw -LiteralPath 'Kinesis.json' | ConvertFrom-Json -AsHashtable
    if ($meta.InternalName -ne 'Kinesis' -or $meta.AssemblyVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'Invalid plugin manifest.' }
    $release = "v$($meta.AssemblyVersion)"
    $check = 'artifacts/check'
    New-Item -ItemType Directory -Path $check -Force | Out-Null
    foreach ($project in 'Kinesis','Validation','PanelTests','DeviceTests') {
        $path = if ($project -eq 'Kinesis') { 'Kinesis.csproj' } else { "$project/$project.csproj" }
        & $DotNet build $path -c Release -v:q --nologo "-p:DalamudLibPath=$Dalamud" -p:NuGetAudit=false
        if ($LASTEXITCODE) { throw "Build failed for $project" }
    }
    foreach ($project in 'Validation','PanelTests','DeviceTests') {
        $tfm = if ($project -eq 'Validation') { 'net10.0' } else { 'net10.0-windows7.0' }
        & $DotNet "$project/bin/Release/$tfm/$project.dll" $check
        if ($LASTEXITCODE) { throw "Validation failed for $project" }
    }
    $bin = 'bin/Release/net10.0-windows7.0'
    $dll = (Resolve-Path -LiteralPath "$bin/Kinesis.dll").Path
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($dll)
    if ($assembly.Name -ne 'Kinesis' -or $assembly.Version.ToString() -ne $meta.AssemblyVersion) { throw 'Assembly version mismatch.' }
    $root = 'https://raw.githubusercontent.com/pascalial98-hue/Kinesis/main/'
    foreach ($url in @($meta.IconUrl) + $meta.ImageUrls) {
        if (-not $url.StartsWith($root) -or -not (Test-Path -LiteralPath $url.Substring($root.Length) -PathType Leaf)) { throw "Missing image $url" }
        if ($url -in $meta.ImageUrls) {
            $png = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $url.Substring($root.Length)).Path)
            $width = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png,16))
            $height = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png,20))
            if ($width -notin 1..730 -or $height -notin 1..380) { throw "Preview exceeds 730 x 380 or has invalid dimensions. $url" }
        }
    }
    $files = @($dll, "$bin/Kinesis.deps.json", 'Kinesis.json', 'LICENSE.txt', 'NOTICE.md', 'README.md')
    $output = Join-Path $PSScriptRoot 'artifacts/Kinesis.zip'
    $stream = [IO.File]::Open($output, [IO.FileMode]::Create)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                $src = (Resolve-Path -LiteralPath $file).Path
                $entry = $zip.CreateEntry([IO.Path]::GetFileName($src), [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
                $inputStream = [IO.File]::OpenRead($src)
                try {
                    $targetStream = $entry.Open()
                    try { $inputStream.CopyTo($targetStream) } finally { $targetStream.Dispose() }
                } finally { $inputStream.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
    if ($UpdateFeed) {
        $meta.TestingAssemblyVersion = $meta.AssemblyVersion
        $meta.TestingDalamudApiLevel = $meta.DalamudApiLevel
        $link = "$($meta.RepoUrl)/releases/download/$release/Kinesis.zip"
        $meta.DownloadLinkInstall = $link
        $meta.DownloadLinkUpdate = $link
        $meta.DownloadLinkTesting = $link
        $meta.IsHide = $false
        $meta.IsTestingExclusive = $false
        $meta.LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        ConvertTo-Json -InputObject @($meta) -Depth 10 | Set-Content -Encoding utf8NoBOM -LiteralPath 'repo.json'
    }
    Get-FileHash -LiteralPath $output,$dll | Format-List Hash,Path
} finally { Pop-Location }
