$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$VendorDir = Join-Path $ScriptDir "vendor"
$BuildDir = Join-Path $ScriptDir "build"
$SqliteVecVersion = "v0.1.7-alpha.2"

New-Item -ItemType Directory -Force -Path $VendorDir, $BuildDir | Out-Null

$GoModCache = if ($env:GOMODCACHE) { $env:GOMODCACHE } else { Join-Path $HOME "go/pkg/mod" }

if (-not (Test-Path (Join-Path $VendorDir "sqlite-vec.c")) -or -not (Test-Path (Join-Path $VendorDir "sqlite-vec.h"))) {
	$Candidate = Join-Path $GoModCache "github.com/asg017/sqlite-vec-go-bindings@$SqliteVecVersion/cgo"
	if ((Test-Path (Join-Path $Candidate "sqlite-vec.c")) -and (Test-Path (Join-Path $Candidate "sqlite-vec.h"))) {
		Copy-Item (Join-Path $Candidate "sqlite-vec.c") (Join-Path $VendorDir "sqlite-vec.c") -Force
		Copy-Item (Join-Path $Candidate "sqlite-vec.h") (Join-Path $VendorDir "sqlite-vec.h") -Force
	} else {
		$Archive = Join-Path $VendorDir "sqlite-vec.tar.gz"
		$VerNoV = $SqliteVecVersion.TrimStart("v")
		Invoke-WebRequest -Uri "https://github.com/asg017/sqlite-vec/releases/download/$SqliteVecVersion/sqlite-vec-$VerNoV-amalgamation.tar.gz" -OutFile $Archive
		tar -xzf $Archive -C $VendorDir
		Remove-Item $Archive -Force
	}
}

if (-not (Test-Path (Join-Path $VendorDir "sqlite3ext.h"))) {
	$HeaderDir = Get-ChildItem -Path (Join-Path $GoModCache "github.com/arcmantle") -Directory -Filter "go-sqlite3@*" -ErrorAction SilentlyContinue | Select-Object -Last 1
	if ($HeaderDir -and (Test-Path (Join-Path $HeaderDir.FullName "sqlite3ext.h"))) {
		Copy-Item (Join-Path $HeaderDir.FullName "sqlite3ext.h") (Join-Path $VendorDir "sqlite3ext.h") -Force
		Copy-Item (Join-Path $HeaderDir.FullName "sqlite3-binding.h") (Join-Path $VendorDir "sqlite3-binding.h") -Force
		Copy-Item (Join-Path $HeaderDir.FullName "sqlite3-binding.h") (Join-Path $VendorDir "sqlite3.h") -Force
	} else {
		$ZipPath = Join-Path $VendorDir "sqlite-amalgamation.zip"
		$ExtractDir = Join-Path $VendorDir "sqlite-headers"
		Invoke-WebRequest -Uri "https://www.sqlite.org/2025/sqlite-amalgamation-3490100.zip" -OutFile $ZipPath
		Expand-Archive -Path $ZipPath -DestinationPath $ExtractDir -Force
		Get-ChildItem -Path $ExtractDir -Recurse -Include "sqlite3.h", "sqlite3ext.h" | Copy-Item -Destination $VendorDir -Force
		Remove-Item $ZipPath, $ExtractDir -Recurse -Force
	}
}

$Output = Join-Path $BuildDir "vec0.dll"
$Source = Join-Path $VendorDir "sqlite-vec.c"

if (Get-Command clang -ErrorAction SilentlyContinue) {
	& clang -O3 -shared "-I$VendorDir" -o $Output $Source
} elseif (Get-Command cl -ErrorAction SilentlyContinue) {
	& cl /nologo /O2 /LD "/I$VendorDir" $Source "/Fe:$Output"
} else {
	throw "No C compiler (clang or cl) found in PATH."
}

if ($LASTEXITCODE -ne 0) {
	throw "Failed to compile vec0.dll (exit code $LASTEXITCODE)."
}

Write-Host "Built $Output"
