param([string]$OutName = "UnoVoid.exe")
$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $dir $OutName
$ico = Join-Path $dir "UnoVoid.ico"
$icoArg = if (Test-Path $ico) { "/win32icon:$ico" } else { $null }

$argsList = @(
  "/nologo", "/target:winexe", "/optimize+", "/debug-", "/platform:x64",
  "/out:$out"
)
if ($icoArg) { $argsList += $icoArg }
$argsList += @(
  "/r:System.dll",
  "/r:System.Core.dll",
  "/r:System.Drawing.dll",
  "/r:System.Management.dll",
  "/r:System.Windows.Forms.dll",
  "/r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll",
  "/r:C:\Windows\System32\WinMetadata\Windows.Foundation.winmd",
  "/r:C:\Windows\System32\WinMetadata\Windows.Media.winmd",
  "/r:C:\Windows\System32\WinMetadata\Windows.Storage.winmd",
  (Join-Path $dir "Native.cs"),
  (Join-Path $dir "ThemeAndSettings.cs"),
  (Join-Path $dir "AppCatalog.cs"),
  (Join-Path $dir "ScreenTimeTracker.cs"),
  (Join-Path $dir "MediaLyricsEngine.cs"),
  (Join-Path $dir "Popups.cs"),
  (Join-Path $dir "SpotlightForm.cs"),
  (Join-Path $dir "MenuBarForm.cs"),
  (Join-Path $dir "DockForm.cs"),
  (Join-Path $dir "WidgetsForm.cs"),
  (Join-Path $dir "GlassHudForm.cs"),
  (Join-Path $dir "SmartNotchForm.cs"),
  (Join-Path $dir "SettingsForm.cs"),
  (Join-Path $dir "Program.cs")
)

& $csc @argsList

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Built: $out"
