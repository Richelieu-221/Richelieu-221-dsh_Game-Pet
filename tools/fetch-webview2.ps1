# Fetches the WebView2 SDK binaries the shell links against.
#
#   pwsh -File tools\fetch-webview2.ps1
#
# Writes three files into shell\lib\. No SDK, no NuGet client, no MSBuild.

param(
    [string]$Version = '1.0.3351.48',
    [string]$Destination = (Join-Path (Split-Path -Parent $PSScriptRoot) 'shell\lib')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$url = "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$Version"
$temp = Join-Path $env:TEMP "webview2-$Version.nupkg"

if (-not (Test-Path $temp)) {
    Write-Host "下载 $url"
    curl.exe -sSL --max-time 300 -o $temp $url
    if ($LASTEXITCODE -ne 0) { throw '下载失败；检查网络或代理' }
}

if (-not (Test-Path $Destination)) { New-Item -ItemType Directory -Path $Destination -Force | Out-Null }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($temp)
try {
    $map = @{
        'lib/net462/Microsoft.Web.WebView2.Core.dll'      = 'Microsoft.Web.WebView2.Core.dll'
        'lib/net462/Microsoft.Web.WebView2.WinForms.dll'  = 'Microsoft.Web.WebView2.WinForms.dll'
        'runtimes/win-x64/native/WebView2Loader.dll'      = 'WebView2Loader.dll'
    }
    foreach ($entry in $map.Keys) {
        $found = $zip.Entries | Where-Object { $_.FullName -eq $entry }
        if (-not $found) { throw "包内没有 $entry" }
        $target = Join-Path $Destination $map[$entry]
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($found, $target, $true)
        Write-Host "  已取出 $($map[$entry])"
    }
}
finally {
    $zip.Dispose()
}

Write-Host "完成：$Destination"
