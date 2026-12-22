$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$TsVersion = "0.25.0"
$TsGrammarVersion = "0.23.2"
$JsGrammarVersion = "0.25.0"
$GoGrammarVersion = "0.25.0"
$CsGrammarVersion = "0.23.1"
$Rid = if ($env:WAYFINDER_RID) { $env:WAYFINDER_RID } else { "win-x64" }

function Get-GoModCache {
	if ($env:GOMODCACHE) {
		return $env:GOMODCACHE
	}
	$goCmd = Get-Command go -ErrorAction SilentlyContinue
	if ($goCmd) {
		$cache = (& go env GOMODCACHE 2>$null)
		if ($cache) { return $cache.Trim() }
	}
	$defaultCache = Join-Path $HOME "go\pkg\mod"
	if (Test-Path $defaultCache) {
		return $defaultCache
	}
	return $null
}

function Download-Tarball([string]$Url, [string]$Dest) {
	$vendorDir = Join-Path $ScriptDir "vendor"
	New-Item -ItemType Directory -Force -Path $vendorDir | Out-Null
	$archive = "$Dest.tar.gz"
	Write-Host "Downloading $Url..."
	Invoke-WebRequest -Uri $Url -OutFile $archive
	New-Item -ItemType Directory -Force -Path $Dest | Out-Null
	& tar -xzf $archive --strip-components=1 -C $Dest
	if ($LASTEXITCODE -ne 0) { throw "tar extraction failed for $archive" }
	Remove-Item -Force $archive
}

function Resolve-TsSrc {
	if ($env:WAYFINDER_TS_SRC -and (Test-Path $env:WAYFINDER_TS_SRC)) {
		return $env:WAYFINDER_TS_SRC
	}
	$goModCache = Get-GoModCache
	if ($goModCache) {
		$cached = Join-Path $goModCache "github.com\tree-sitter\go-tree-sitter@v$TsVersion"
		if (Test-Path $cached) { return $cached }
	}
	$vendored = Join-Path $ScriptDir "vendor\tree-sitter-v$TsVersion"
	if (-not (Test-Path $vendored)) {
		Download-Tarball "https://github.com/tree-sitter/tree-sitter/archive/refs/tags/v$TsVersion.tar.gz" $vendored
	}
	return $vendored
}

function Resolve-GrammarSrc([string]$EnvVar, [string]$Repo, [string]$Version) {
	$override = [System.Environment]::GetEnvironmentVariable($EnvVar)
	if ($override -and (Test-Path $override)) {
		return $override
	}
	$goModCache = Get-GoModCache
	if ($goModCache) {
		$cached = Join-Path $goModCache "github.com\tree-sitter\$Repo@v$Version"
		if (Test-Path $cached) { return $cached }
	}
	$vendored = Join-Path $ScriptDir "vendor\$Repo-v$Version"
	if (-not (Test-Path $vendored)) {
		Download-Tarball "https://github.com/tree-sitter/$Repo/archive/refs/tags/v$Version.tar.gz" $vendored
	}
	return $vendored
}

$TsSrc = Resolve-TsSrc
$TsGrammarSrc = Resolve-GrammarSrc "WAYFINDER_TS_GRAMMAR_SRC" "tree-sitter-typescript" $TsGrammarVersion
$JsGrammarSrc = Resolve-GrammarSrc "WAYFINDER_JS_GRAMMAR_SRC" "tree-sitter-javascript" $JsGrammarVersion
$GoGrammarSrc = Resolve-GrammarSrc "WAYFINDER_GO_GRAMMAR_SRC" "tree-sitter-go" $GoGrammarVersion
$CsGrammarSrc = Resolve-GrammarSrc "WAYFINDER_CS_GRAMMAR_SRC" "tree-sitter-c-sharp" $CsGrammarVersion

if (Test-Path (Join-Path $TsSrc "lib\src\lib.c")) {
	$TsLibC = Join-Path $TsSrc "lib\src\lib.c"
	$TsIncludeDir = Join-Path $TsSrc "lib\include"
	$TsSrcDir = Join-Path $TsSrc "lib\src"
} elseif (Test-Path (Join-Path $TsSrc "src\lib.c")) {
	$TsLibC = Join-Path $TsSrc "src\lib.c"
	$TsIncludeDir = Join-Path $TsSrc "include"
	$TsSrcDir = Join-Path $TsSrc "src"
} else {
	throw "Unable to locate tree-sitter lib.c under $TsSrc"
}

$OutDir = Join-Path $ScriptDir "build\$Rid"
$ObjDir = Join-Path $OutDir "obj"
New-Item -ItemType Directory -Force -Path $ObjDir | Out-Null

$clCmd = Get-Command cl -ErrorAction SilentlyContinue
$clangCmd = Get-Command clang -ErrorAction SilentlyContinue

Write-Host "Building wayfinder_treesitter for $Rid..."
Write-Host "  tree-sitter:            $TsSrc"
Write-Host "  tree-sitter-typescript: $TsGrammarSrc"
Write-Host "  tree-sitter-javascript: $JsGrammarSrc"
Write-Host "  tree-sitter-go:         $GoGrammarSrc"
Write-Host "  tree-sitter-c-sharp:    $CsGrammarSrc"

if ($clCmd) {
	$commonFlags = @("/nologo", "/O2", "/MD", "/std:c11", "/DNDEBUG", "/utf-8", "/c")
	& cl @commonFlags "/I$TsIncludeDir" "/I$TsSrcDir" $TsLibC "/Fo$ObjDir\ts_lib.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile lib.c" }
	& cl @commonFlags "/I$TsGrammarSrc\typescript\src" "$TsGrammarSrc\typescript\src\parser.c" "/Fo$ObjDir\ts_parser.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile typescript parser.c" }
	& cl @commonFlags "/I$TsGrammarSrc\typescript\src" "$TsGrammarSrc\typescript\src\scanner.c" "/Fo$ObjDir\ts_scanner.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile typescript scanner.c" }
	& cl @commonFlags "/I$TsGrammarSrc\tsx\src" "$TsGrammarSrc\tsx\src\parser.c" "/Fo$ObjDir\tsx_parser.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile tsx parser.c" }
	& cl @commonFlags "/I$TsGrammarSrc\tsx\src" "$TsGrammarSrc\tsx\src\scanner.c" "/Fo$ObjDir\tsx_scanner.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile tsx scanner.c" }
	& cl @commonFlags "/I$JsGrammarSrc\src" "$JsGrammarSrc\src\parser.c" "/Fo$ObjDir\js_parser.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile javascript parser.c" }
	& cl @commonFlags "/I$JsGrammarSrc\src" "$JsGrammarSrc\src\scanner.c" "/Fo$ObjDir\js_scanner.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile javascript scanner.c" }
	& cl @commonFlags "/I$GoGrammarSrc\src" "$GoGrammarSrc\src\parser.c" "/Fo$ObjDir\go_parser.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile go parser.c" }
	& cl @commonFlags "/I$CsGrammarSrc\src" "$CsGrammarSrc\src\parser.c" "/Fo$ObjDir\cs_parser.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile c-sharp parser.c" }
	& cl @commonFlags "/I$CsGrammarSrc\src" "$CsGrammarSrc\src\scanner.c" "/Fo$ObjDir\cs_scanner.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile c-sharp scanner.c" }
	& cl @commonFlags "/I$TsIncludeDir" "$ScriptDir\wayfinder_ts_shim.c" "/Fo$ObjDir\wayfinder_ts_shim.obj"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile wayfinder_ts_shim.c" }

	$objs = @(
		"$ObjDir\ts_lib.obj",
		"$ObjDir\ts_parser.obj",
		"$ObjDir\ts_scanner.obj",
		"$ObjDir\tsx_parser.obj",
		"$ObjDir\tsx_scanner.obj",
		"$ObjDir\js_parser.obj",
		"$ObjDir\js_scanner.obj",
		"$ObjDir\go_parser.obj",
		"$ObjDir\cs_parser.obj",
		"$ObjDir\cs_scanner.obj",
		"$ObjDir\wayfinder_ts_shim.obj"
	)

	$StaticLib = Join-Path $OutDir "wayfinder_treesitter.lib"
	$SharedLib = Join-Path $OutDir "wayfinder_treesitter.dll"

	& lib /nologo "/OUT:$StaticLib" @objs
	if ($LASTEXITCODE -ne 0) { throw "Failed to create static library" }
	& link /nologo /DLL "/OUT:$SharedLib" "/IMPLIB:$ObjDir\wayfinder_treesitter.import.lib" @objs
	if ($LASTEXITCODE -ne 0) { throw "Failed to create shared library" }
} elseif ($clangCmd) {
	$commonFlags = @("-O3", "-std=c11", "-DNDEBUG", "-fms-runtime-lib=dll", "-c")
	& clang @commonFlags "-I$TsIncludeDir" "-I$TsSrcDir" $TsLibC -o "$ObjDir\ts_lib.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile lib.c" }
	& clang @commonFlags "-I$TsGrammarSrc\typescript\src" "$TsGrammarSrc\typescript\src\parser.c" -o "$ObjDir\ts_parser.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile typescript parser.c" }
	& clang @commonFlags "-I$TsGrammarSrc\typescript\src" "$TsGrammarSrc\typescript\src\scanner.c" -o "$ObjDir\ts_scanner.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile typescript scanner.c" }
	& clang @commonFlags "-I$TsGrammarSrc\tsx\src" "$TsGrammarSrc\tsx\src\parser.c" -o "$ObjDir\tsx_parser.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile tsx parser.c" }
	& clang @commonFlags "-I$TsGrammarSrc\tsx\src" "$TsGrammarSrc\tsx\src\scanner.c" -o "$ObjDir\tsx_scanner.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile tsx scanner.c" }
	& clang @commonFlags "-I$JsGrammarSrc\src" "$JsGrammarSrc\src\parser.c" -o "$ObjDir\js_parser.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile javascript parser.c" }
	& clang @commonFlags "-I$JsGrammarSrc\src" "$JsGrammarSrc\src\scanner.c" -o "$ObjDir\js_scanner.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile javascript scanner.c" }
	& clang @commonFlags "-I$GoGrammarSrc\src" "$GoGrammarSrc\src\parser.c" -o "$ObjDir\go_parser.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile go parser.c" }
	& clang @commonFlags "-I$CsGrammarSrc\src" "$CsGrammarSrc\src\parser.c" -o "$ObjDir\cs_parser.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile c-sharp parser.c" }
	& clang @commonFlags "-I$CsGrammarSrc\src" "$CsGrammarSrc\src\scanner.c" -o "$ObjDir\cs_scanner.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile c-sharp scanner.c" }
	& clang @commonFlags "-I$TsIncludeDir" "$ScriptDir\wayfinder_ts_shim.c" -o "$ObjDir\wayfinder_ts_shim.o"
	if ($LASTEXITCODE -ne 0) { throw "Failed to compile wayfinder_ts_shim.c" }

	$objs = @(
		"$ObjDir\ts_lib.o",
		"$ObjDir\ts_parser.o",
		"$ObjDir\ts_scanner.o",
		"$ObjDir\tsx_parser.o",
		"$ObjDir\tsx_scanner.o",
		"$ObjDir\js_parser.o",
		"$ObjDir\js_scanner.o",
		"$ObjDir\go_parser.o",
		"$ObjDir\cs_parser.o",
		"$ObjDir\cs_scanner.o",
		"$ObjDir\wayfinder_ts_shim.o"
	)

	$StaticLib = Join-Path $OutDir "wayfinder_treesitter.lib"
	$SharedLib = Join-Path $OutDir "wayfinder_treesitter.dll"

	& llvm-ar rcs $StaticLib @objs
	if ($LASTEXITCODE -ne 0) { throw "Failed to create static library" }
	& clang -shared -o $SharedLib @objs
	if ($LASTEXITCODE -ne 0) { throw "Failed to create shared library" }
} else {
	throw "Neither MSVC cl.exe nor clang.exe was found on PATH."
}

Remove-Item -Recurse -Force $ObjDir
Write-Host "Built:"
Write-Host "  $StaticLib"
Write-Host "  $SharedLib"
