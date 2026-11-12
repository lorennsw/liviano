# Compila la app Liviano con el compilador de C# que trae Windows.
# Resultado: app\dist\Liviano (carpeta lista para usar) y app\dist\Liviano-app.zip

$ErrorActionPreference = 'Stop'
$app = $PSScriptRoot
$repo = Split-Path $app -Parent

# Kit oficial de Microsoft para usar el motor web de Windows (WebView2).
# El hash fija el archivo exacto: si cambia, la compilación se detiene.
$version = '1.0.4314.35'
$sha256 = '90778DEB1B77E36292828B4B5833C9255C27533F40E0DDD55891AE718944EDC4'
$deps = Join-Path $app '.deps'
$kit = Join-Path $deps "webview2-$version"
if (-not (Test-Path (Join-Path $kit 'lib'))) {
  New-Item -ItemType Directory -Force $deps | Out-Null
  $pkg = Join-Path $deps "webview2-$version.zip"
  Write-Host "Bajando Microsoft.Web.WebView2 $version de nuget.org..."
  Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg" -OutFile $pkg
  $hash = (Get-FileHash $pkg -Algorithm SHA256).Hash
  if ($hash -ne $sha256) { Remove-Item $pkg -Force; throw "El kit descargado no coincide con el esperado ($hash)." }
  Expand-Archive $pkg -DestinationPath $kit -Force
  Remove-Item $pkg -Force
}
$core = Join-Path $kit 'lib\net462\Microsoft.Web.WebView2.Core.dll'
$winforms = Join-Path $kit 'lib\net462\Microsoft.Web.WebView2.WinForms.dll'
$loader = Join-Path $kit 'runtimes\win-x64\native\WebView2Loader.dll'

$csc = Get-ChildItem "$env:WINDIR\Microsoft.NET\Framework64" -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
  Where-Object { $_.FullName -match 'v4\.' } | Sort-Object FullName | Select-Object -Last 1
if (-not $csc) { throw 'No se encontro el compilador de C# de .NET Framework 4.' }

$out = Join-Path $app 'dist\Liviano'
# (Remove-Item y no Directory.Delete: en carpetas de OneDrive las subcarpetas
#  quedan marcadas de solo lectura y Directory.Delete falla.)
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $out 'web\inject') | Out-Null

Write-Host 'Compilando...'
& $csc.FullName /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
  "/win32icon:$repo\liviano.ico" "/out:$out\Liviano.exe" `
  "/r:$core" "/r:$winforms" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
  (Join-Path $app 'Liviano.cs')
if ($LASTEXITCODE -ne 0) { throw 'La compilacion fallo.' }

Copy-Item $core, $winforms, $loader $out
Copy-Item (Join-Path $repo 'liviano.ico') $out
Copy-Item (Join-Path $app 'web\*') (Join-Path $out 'web') -Recurse
foreach ($f in 'autoplay.js', 'prefetch.js', 'calm.css') {
  Copy-Item (Join-Path $repo "liviano\content\$f") (Join-Path $out 'web\inject')
}

# La lista de bloqueo es la misma que usa la extension.
$rules = Get-Content (Join-Path $repo 'liviano\rules\trackers.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$domains = $rules | Where-Object { $_.condition.requestDomains } | ForEach-Object { $_.condition.requestDomains }
[IO.File]::WriteAllLines((Join-Path $out 'trackers.txt'), [string[]]$domains)

$zip = Join-Path $app 'dist\Liviano-app.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $out -DestinationPath $zip

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ('Listo: {0} ({1:N1} MB). ZIP: {2:N1} MB' -f $out, ($size / 1MB), ((Get-Item $zip).Length / 1MB))
