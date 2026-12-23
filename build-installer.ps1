$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

# Any .NET 10 SDK is accepted (global.json rolls forward within 10.0.x).
$sdk = (& dotnet --version).Trim()
if (-not $sdk.StartsWith('10.')) { throw "Requires a .NET 10 SDK (found $sdk)." }

# Version comes from the .csproj only.
[xml]$proj = Get-Content .\VideoRenamer.csproj
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Version not found in VideoRenamer.csproj' }

@('bin','obj','publish') | ForEach-Object { $p = Join-Path $root $_; if (Test-Path $p) { Remove-Item $p -Recurse -Force } }

# ffmpeg is bundled with the app so it never has to be installed separately.
# Downloaded once (static "essentials" build) into .\ffmpeg; delete that folder to get a newer version.
# 1.2 also needs ffprobe (to read each file's tracks); an ffmpeg folder from a 1.x build is refreshed if it lacks it.
$ff = Join-Path $root 'ffmpeg\ffmpeg.exe'
$fp = Join-Path $root 'ffmpeg\ffprobe.exe'
if (!(Test-Path $ff) -or !(Test-Path $fp)) {
  Write-Host 'Downloading ffmpeg...'
  New-Item -ItemType Directory -Force (Join-Path $root 'ffmpeg') | Out-Null
  $zip = Join-Path $env:TEMP 'ffmpeg-release-essentials.zip'
  $x = Join-Path $env:TEMP 'ffmpeg-release-essentials'
  Invoke-WebRequest 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip' -OutFile $zip -UseBasicParsing
  if (Test-Path $x) { Remove-Item $x -Recurse -Force }
  Expand-Archive $zip $x
  $bin = Get-ChildItem $x -Recurse -Filter ffmpeg.exe | Select-Object -First 1
  if (!$bin) { throw 'ffmpeg.exe not found in the download' }
  Copy-Item $bin.FullName $ff -Force
  $probe = Get-ChildItem $x -Recurse -Filter ffprobe.exe | Select-Object -First 1
  if (!$probe) { throw 'ffprobe.exe not found in the download' }
  Copy-Item $probe.FullName $fp -Force
  $lic = Get-ChildItem $x -Recurse -Filter LICENSE | Select-Object -First 1
  if ($lic) { Copy-Item $lic.FullName (Join-Path $root 'ffmpeg\LICENSE.txt') }
}

dotnet restore .\VideoRenamer.csproj; if ($LASTEXITCODE) { throw 'restore failed' }
dotnet publish .\VideoRenamer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o .\publish
if ($LASTEXITCODE) { throw 'publish failed' }

New-Item -ItemType Directory -Force .\publish\ffmpeg | Out-Null
Copy-Item .\ffmpeg\* .\publish\ffmpeg\ -Force
if (!(Test-Path .\publish\ffmpeg\ffmpeg.exe)) { throw 'ffmpeg.exe missing from publish' }
if (!(Test-Path .\publish\ffmpeg\ffprobe.exe)) { throw 'ffprobe.exe missing from publish' }

$paths = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$iscc = $paths | Where-Object { Test-Path $_ } | Select-Object -First 1
if (!$iscc) { $c = Get-Command ISCC.exe -ErrorAction SilentlyContinue; if ($c) { $iscc = $c.Source } }
if (!$iscc) { throw 'ISCC.exe not found. Install Inno Setup 6.3 or newer.' }

# PNG wizard images need Inno Setup 6.3+. ISCC.exe often has no version info, so read it from
# Compil32.exe in the same folder; if no version can be found, warn and let ISCC report any problem.
$ver = $null
foreach ($exe in @((Join-Path (Split-Path $iscc) 'Compil32.exe'), $iscc)) {
  if (Test-Path $exe) {
    $vi = (Get-Item $exe).VersionInfo
    if ($vi.FileMajorPart -gt 0) { $ver = [version]"$($vi.FileMajorPart).$($vi.FileMinorPart)"; break }
  }
}
if ($ver -and $ver -lt [version]'6.3') { throw "Inno Setup 6.3 or newer is required (found $ver)." }
if (-not $ver) { Write-Warning 'Could not read the Inno Setup version; continuing (6.3+ is required).' }

& $iscc "/DMyAppVersion=$version" .\installer\VideoRenamer.iss
if ($LASTEXITCODE) { throw 'installer build failed' }
Write-Host "Built installer for version $version -> installer\output\VideoRenamer-Setup-$version.exe"
