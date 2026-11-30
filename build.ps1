param(
  [switch]$Dev
)

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
  throw "Windows built-in C# compiler not found at $csc"
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$exeName = if ($Dev) { "GamepadlyLink-dev.exe" } else { "GamepadlyLink.exe" }
$outExe = Join-Path $distDir $exeName
$iconPath = Join-Path $root "assets\gamepadly-link.ico"
$sources = Get-ChildItem (Join-Path $root "src") -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName }

$flags = @(
  "/nologo",
  "/optimize+",
  "/target:winexe",
  "/platform:anycpu",
  "/win32icon:$iconPath",
  "/resource:$iconPath,gamepadly-link.ico",
  "/r:System.Windows.Forms.dll",
  "/r:System.Drawing.dll",
  "/out:$outExe"
)

if ($Dev) {
  $flags += "/define:DEV_ORIGINS"
}

& $csc @flags @sources
if ($LASTEXITCODE -ne 0) {
  throw "csc.exe failed with exit code $LASTEXITCODE"
}

$sizeKb = [Math]::Round((Get-Item $outExe).Length / 1024, 1)
$hash = (Get-FileHash -Algorithm SHA256 $outExe).Hash.ToLowerInvariant()
Write-Output "Built $exeName ($sizeKb KB) -> $outExe"
Write-Output "SHA256: $hash"
