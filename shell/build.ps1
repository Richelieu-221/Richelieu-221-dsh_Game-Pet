# Builds GamePet.exe with the .NET Framework C# compiler that ships with
# Windows. No SDK, no NuGet restore, no network: the WebView2 assemblies are
# already in .\lib.
#
#   pwsh -File build.ps1
#   pwsh -File build.ps1 -Run

param(
    [switch]$Run,
    [switch]$Debug,
    [string]$Deploy = ""
)

$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'build'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$pluginAssets = Join-Path (Split-Path -Parent $here) 'dsh-game-pet\web\assets'

if (-not (Test-Path $csc)) { throw "找不到 C# 编译器：$csc" }
if (-not (Test-Path (Join-Path $here 'lib\Microsoft.Web.WebView2.WinForms.dll'))) {
    throw "缺少 .\lib 下的 WebView2 程序集"
}

if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

# The previous build may still be running and holding GamePet.exe open.
Get-Process -Name GamePet -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "停止正在运行的 GamePet (pid $($_.Id))"
    $_.Kill()
    $_.WaitForExit(3000)
}

$sources = Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) { throw "src 下没有源文件" }

$references = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Drawing.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $here 'lib\Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $here 'lib\Microsoft.Web.WebView2.WinForms.dll')
)

$arguments = @(
    '/nologo',
    '/utf8output',
    '/target:winexe',
    '/platform:x64',
    '/warn:4',
    "/out:$out\GamePet.exe",
    "/win32manifest:$here\app.manifest"
)
if ($Debug) {
    $arguments += '/debug+'
    $arguments += '/define:DEBUG'
} else {
    $arguments += '/optimize+'
    $arguments += '/debug-'
}
foreach ($reference in $references) { $arguments += "/r:$reference" }
$arguments += $sources

& $csc $arguments
if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }

# Runtime bits: the WebView2 loader has to sit next to the exe.
Copy-Item (Join-Path $here 'lib\Microsoft.Web.WebView2.Core.dll') $out -Force
Copy-Item (Join-Path $here 'lib\Microsoft.Web.WebView2.WinForms.dll') $out -Force
Copy-Item (Join-Path $here 'lib\WebView2Loader.dll') $out -Force

# Sprites ship beside the exe so they can be swapped without a rebuild.
$sprites = Join-Path $out 'sprites'
if (-not (Test-Path $sprites)) { New-Item -ItemType Directory -Path $sprites | Out-Null }
if (Test-Path $pluginAssets) {
    Copy-Item (Join-Path $pluginAssets 'pet-*.png') $sprites -Force
    Copy-Item (Join-Path $pluginAssets 'pet.ico') $sprites -Force
}
$fallbackIcon = Join-Path $out 'GamePet.ico'
if (Test-Path (Join-Path $sprites 'pet.ico')) { Copy-Item (Join-Path $sprites 'pet.ico') $fallbackIcon -Force }

Write-Host "已生成 $out\GamePet.exe"
Get-ChildItem $out | Select-Object Name, Length | Format-Table -AutoSize

# A copy outside this workspace is the honest way to test: a process started
# from the sandboxed workspace folder is refused DWM window content, so
# PrintWindow returns nothing there and only the screen fallback works.
if ($Deploy -ne "") {
    $target = $Deploy
    if (-not (Test-Path $target)) { New-Item -ItemType Directory -Path $target -Force | Out-Null }
    Copy-Item "$out\*" $target -Recurse -Force
    Remove-Item (Join-Path $target 'data') -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "已部署到 $target"
}

if ($Run) {
    $where = if ($Deploy -ne "") { $Deploy } else { $out }
    Start-Process -FilePath (Join-Path $where 'GamePet.exe') -WorkingDirectory $where
    Write-Host "已启动 $where\GamePet.exe"
}
