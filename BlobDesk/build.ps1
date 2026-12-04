$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path (Split-Path $PSScriptRoot) 'dist'
[void][IO.Directory]::CreateDirectory($output)
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warnaserror+ "/win32manifest:$PSScriptRoot\app.manifest" "/win32icon:$PSScriptRoot\BlobDesk.ico" "/out:$output\BlobDesk.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.Linq.dll /r:System.Web.Extensions.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'BlobDesk build failed.' }
Get-Item -LiteralPath (Join-Path $output 'BlobDesk.exe') | Select-Object FullName,Length
