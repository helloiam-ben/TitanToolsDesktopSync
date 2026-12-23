param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'), [switch]$Verify)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $root 'csc.exe'))) {
    $root = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $root 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler is required to build the uploader.' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDirectory).Path
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Security.dll','System.Net.Http.dll','System.Web.Extensions.dll','Microsoft.CSharp.dll') |
    ForEach-Object { '/reference:' + (Join-Path $root $_) }
$sources = @('Program.cs','Setup.cs','RecipeCache.cs','LootCache.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$product = Join-Path $output 'TitanToolsDesktopSync.exe'
$helmetIcon = Join-Path $PSScriptRoot 'TitanHelmet.ico'
$manifest = Join-Path $PSScriptRoot 'App.manifest'
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ ("/out:" + $product) ("/win32icon:" + $helmetIcon) ("/win32manifest:" + $manifest) @refs @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Verify) {
    $test = Join-Path $output 'TitanToolsDesktopSync.Tests.exe'
    & $compiler /nologo /target:exe /platform:anycpu /main:TitanToolsDesktopSync.SecurityChecks ("/out:" + $test) @refs @sources (Join-Path $PSScriptRoot 'SecurityChecks.cs')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $test
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
[PSCustomObject]@{
    File = $product
    Bytes = (Get-Item -LiteralPath $product).Length
    SHA256 = (Get-FileHash -LiteralPath $product -Algorithm SHA256).Hash.ToLowerInvariant()
} | ConvertTo-Json -Compress
