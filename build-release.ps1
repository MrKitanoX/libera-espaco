# Gera os pacotes de distribuição do LiberaEspaço em .\dist:
#   LiberaEspaco-Setup-<versão>.exe       instalador (Inno Setup 6)
#   LiberaEspaco-<versão>-portable.zip     versão portable (não precisa instalar nem ter o .NET)
#   SHA256SUMS.txt                         hashes para colar na release do GitHub
# Uso: .\build-release.ps1 [-SkipInstaller]
param([switch]$SkipInstaller)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

# versão vem do .csproj
[xml]$proj = Get-Content (Join-Path $root "LiberaEspaco.csproj")
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "Version não encontrada no .csproj" }
Write-Host "== LiberaEspaço $version" -ForegroundColor Cyan

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
Remove-Item (Join-Path $dist "*") -Force -ErrorAction SilentlyContinue

# 1) publish self-contained, arquivo único, comprimido (não depende do .NET instalado)
Write-Host "== dotnet publish (self-contained, single-file)" -ForegroundColor Cyan
$publish = Join-Path $root "publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$root\LiberaEspaco.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -nologo -v q -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou" }
$exe = Join-Path $publish "LiberaEspaco.exe"
Write-Host ("   exe: {0:N1} MB" -f ((Get-Item $exe).Length / 1MB))

# 2) portable zip
Write-Host "== portable zip" -ForegroundColor Cyan
$stage = Join-Path $root "obj\portable-stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe $stage
Copy-Item (Join-Path $root "README.md") $stage
Copy-Item (Join-Path $root "installer\LEIA-ME-portable.txt") (Join-Path $stage "LEIA-ME.txt")
Set-Content (Join-Path $stage "portable.txt") "Este arquivo faz o LiberaEspaço guardar logs e backups na pasta .\data em vez de %LOCALAPPDATA%. Apague-o para voltar ao modo normal." -Encoding UTF8
$zip = Join-Path $dist "LiberaEspaco-$version-portable.zip"
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal -Force
Write-Host ("   zip: {0:N1} MB" -f ((Get-Item $zip).Length / 1MB))

# 2b) portable "lite": depende do .NET 8 Desktop Runtime instalado, mas tem menos de 1 MB
Write-Host "== portable lite (framework-dependent)" -ForegroundColor Cyan
$publishLite = Join-Path $root "obj\publish-lite"
if (Test-Path $publishLite) { Remove-Item $publishLite -Recurse -Force }
dotnet publish "$root\LiberaEspaco.csproj" -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -nologo -v q -o $publishLite
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (lite) falhou" }
$stageLite = Join-Path $root "obj\portable-lite-stage"
if (Test-Path $stageLite) { Remove-Item $stageLite -Recurse -Force }
New-Item -ItemType Directory -Force $stageLite | Out-Null
Copy-Item (Join-Path $publishLite "LiberaEspaco.exe") $stageLite
Copy-Item (Join-Path $stage "README.md"), (Join-Path $stage "LEIA-ME.txt"), (Join-Path $stage "portable.txt") $stageLite
Add-Content (Join-Path $stageLite "LEIA-ME.txt") "`r`nVersão LITE: exige o .NET 8 Desktop Runtime (x64) instalado: https://dotnet.microsoft.com/download/dotnet/8.0" -Encoding UTF8
$zipLite = Join-Path $dist "LiberaEspaco-$version-portable-lite.zip"
Compress-Archive -Path (Join-Path $stageLite "*") -DestinationPath $zipLite -CompressionLevel Optimal -Force
Write-Host ("   zip lite: {0:N2} MB" -f ((Get-Item $zipLite).Length / 1MB))

# 3) instalador
if (-not $SkipInstaller) {
  Write-Host "== Inno Setup" -ForegroundColor Cyan
  $iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
  ) | Where-Object { Test-Path $_ } | Select-Object -First 1
  if (-not $iscc) { throw "ISCC.exe (Inno Setup 6) não encontrado. Instale o Inno Setup ou use -SkipInstaller." }
  & $iscc /Q "/DMyAppVersion=$version" (Join-Path $root "installer\LiberaEspaco.iss")
  if ($LASTEXITCODE -ne 0) { throw "ISCC falhou" }
  $setup = Join-Path $root "installer\output\LiberaEspaco-Setup-$version.exe"
  Move-Item $setup (Join-Path $dist "LiberaEspaco-Setup-$version.exe") -Force
  Write-Host ("   setup: {0:N1} MB" -f ((Get-Item (Join-Path $dist "LiberaEspaco-Setup-$version.exe")).Length / 1MB))
}

# 4) hashes
Write-Host "== SHA256" -ForegroundColor Cyan
$sums = Get-ChildItem $dist -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | ForEach-Object {
  "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
}
Set-Content (Join-Path $dist "SHA256SUMS.txt") $sums -Encoding ascii
$sums | ForEach-Object { Write-Host "   $_" }
Write-Host "== pronto: $dist" -ForegroundColor Green
