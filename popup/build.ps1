# Build popup/wb2api-popup.exe from popup/Wb2ApiPopup.cs using Windows' built-in .NET Framework 4 compiler.
$ErrorActionPreference = "Stop"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpf = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\WPF"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not (Test-Path $csc)) {
  throw "C# compiler not found at $csc"
}

& $csc /nologo /optimize+ /target:winexe `
  /out:"$dir\wb2api-popup.exe" `
  /reference:"$wpf\PresentationFramework.dll" `
  /reference:"$wpf\PresentationCore.dll" `
  /reference:"$wpf\WindowsBase.dll" `
  /reference:"System.Xaml.dll" `
  /reference:"System.Windows.Forms.dll" `
  /reference:"System.Web.Extensions.dll" `
  "$dir\Wb2ApiPopup.cs"

if ($LASTEXITCODE -ne 0) {
  exit $LASTEXITCODE
}

$item = Get-Item "$dir\wb2api-popup.exe"
Write-Host "Built $($item.FullName) ($($item.Length) bytes)"
