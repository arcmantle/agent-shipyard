#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TS_VERSION="0.25.0"
TS_GRAMMAR_VERSION="0.23.2"
JS_GRAMMAR_VERSION="0.25.0"
GO_GRAMMAR_VERSION="0.25.0"
CS_GRAMMAR_VERSION="0.23.1"

detect_rid() {
	if [[ -n "${WAYFINDER_RID:-}" ]]; then
		echo "${WAYFINDER_RID}"
		return
	fi
	local os arch
	os="$(uname -s)"
	arch="$(uname -m)"
	case "${os}:${arch}" in
		Darwin:arm64) echo "osx-arm64" ;;
		Darwin:x86_64) echo "osx-x64" ;;
		Linux:x86_64) echo "linux-x64" ;;
		Linux:aarch64|Linux:arm64) echo "linux-arm64" ;;
		*)
			echo "Unsupported host platform: ${os}:${arch}" >&2
			exit 1
			;;
	esac
}

locate_gomodcache() {
	if [[ -n "${GOMODCACHE:-}" ]]; then
		echo "${GOMODCACHE}"
		return
	fi
	if command -v go >/dev/null 2>&1; then
		go env GOMODCACHE 2>/dev/null || true
		return
	fi
	if [[ -d "${HOME}/go/pkg/mod" ]]; then
		echo "${HOME}/go/pkg/mod"
	fi
}

download_tarball() {
	local url="$1"
	local dest="$2"
	local archive="${dest}.tar.gz"
	mkdir -p "${SCRIPT_DIR}/vendor"
	echo "Downloading ${url}..." >&2
	curl -fsSL "${url}" -o "${archive}"
	mkdir -p "${dest}"
	tar -xzf "${archive}" --strip-components=1 -C "${dest}"
	rm -f "${archive}"
}

resolve_ts_src() {
	if [[ -n "${WAYFINDER_TS_SRC:-}" && -d "${WAYFINDER_TS_SRC}" ]]; then
		echo "${WAYFINDER_TS_SRC}"
		return
	fi
	local gomodcache
	gomodcache="$(locate_gomodcache)"
	if [[ -n "${gomodcache}" && -d "${gomodcache}/github.com/tree-sitter/go-tree-sitter@v${TS_VERSION}" ]]; then
		echo "${gomodcache}/github.com/tree-sitter/go-tree-sitter@v${TS_VERSION}"
		return
	fi
	local vendored="${SCRIPT_DIR}/vendor/tree-sitter-v${TS_VERSION}"
	if [[ ! -d "${vendored}" ]]; then
		download_tarball "https://github.com/tree-sitter/tree-sitter/archive/refs/tags/v${TS_VERSION}.tar.gz" "${vendored}"
	fi
	echo "${vendored}"
}

resolve_grammar_src() {
	local env_var="$1"
	local repo="$2"
	local version="$3"
	local override="${!env_var:-}"
	if [[ -n "${override}" && -d "${override}" ]]; then
		echo "${override}"
		return
	fi
	local gomodcache
	gomodcache="$(locate_gomodcache)"
	if [[ -n "${gomodcache}" && -d "${gomodcache}/github.com/tree-sitter/${repo}@v${version}" ]]; then
		echo "${gomodcache}/github.com/tree-sitter/${repo}@v${version}"
		return
	fi
	local vendored="${SCRIPT_DIR}/vendor/${repo}-v${version}"
	if [[ ! -d "${vendored}" ]]; then
		download_tarball "https://github.com/tree-sitter/${repo}/archive/refs/tags/v${version}.tar.gz" "${vendored}"
	fi
	echo "${vendored}"
}

RID="$(detect_rid)"
TS_SRC="$(resolve_ts_src)"
TS_GRAMMAR_SRC="$(resolve_grammar_src WAYFINDER_TS_GRAMMAR_SRC tree-sitter-typescript "${TS_GRAMMAR_VERSION}")"
JS_GRAMMAR_SRC="$(resolve_grammar_src WAYFINDER_JS_GRAMMAR_SRC tree-sitter-javascript "${JS_GRAMMAR_VERSION}")"
GO_GRAMMAR_SRC="$(resolve_grammar_src WAYFINDER_GO_GRAMMAR_SRC tree-sitter-go "${GO_GRAMMAR_VERSION}")"
CS_GRAMMAR_SRC="$(resolve_grammar_src WAYFINDER_CS_GRAMMAR_SRC tree-sitter-c-sharp "${CS_GRAMMAR_VERSION}")"

if [[ -f "${TS_SRC}/lib/src/lib.c" ]]; then
	TS_LIB_C="${TS_SRC}/lib/src/lib.c"
	TS_INCLUDE_DIR="${TS_SRC}/lib/include"
	TS_SRC_DIR="${TS_SRC}/lib/src"
elif [[ -f "${TS_SRC}/src/lib.c" ]]; then
	TS_LIB_C="${TS_SRC}/src/lib.c"
	TS_INCLUDE_DIR="${TS_SRC}/include"
	TS_SRC_DIR="${TS_SRC}/src"
else
	echo "Unable to locate tree-sitter lib.c under ${TS_SRC}" >&2
	exit 1
fi

CC="${CC:-cc}"
AR="${AR:-ar}"
OUT_DIR="${SCRIPT_DIR}/build/${RID}"
OBJ_DIR="${OUT_DIR}/obj"
mkdir -p "${OBJ_DIR}"

COMMON_CFLAGS=(-O3 -fPIC -std=c11 -DNDEBUG)
if [[ "${RID}" == osx-* ]]; then
	COMMON_CFLAGS+=(-mmacosx-version-min=14.0)
fi

echo "Building wayfinder_treesitter for ${RID}..."
echo "  tree-sitter:            ${TS_SRC}"
echo "  tree-sitter-typescript: ${TS_GRAMMAR_SRC}"
echo "  tree-sitter-javascript: ${JS_GRAMMAR_SRC}"
echo "  tree-sitter-go:         ${GO_GRAMMAR_SRC}"
echo "  tree-sitter-c-sharp:    ${CS_GRAMMAR_SRC}"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_INCLUDE_DIR}" -I"${TS_SRC_DIR}" \
	-c "${TS_LIB_C}" -o "${OBJ_DIR}/ts_lib.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_GRAMMAR_SRC}/typescript/src" \
	-c "${TS_GRAMMAR_SRC}/typescript/src/parser.c" -o "${OBJ_DIR}/ts_parser.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_GRAMMAR_SRC}/typescript/src" \
	-c "${TS_GRAMMAR_SRC}/typescript/src/scanner.c" -o "${OBJ_DIR}/ts_scanner.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_GRAMMAR_SRC}/tsx/src" \
	-c "${TS_GRAMMAR_SRC}/tsx/src/parser.c" -o "${OBJ_DIR}/tsx_parser.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_GRAMMAR_SRC}/tsx/src" \
	-c "${TS_GRAMMAR_SRC}/tsx/src/scanner.c" -o "${OBJ_DIR}/tsx_scanner.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${JS_GRAMMAR_SRC}/src" \
	-c "${JS_GRAMMAR_SRC}/src/parser.c" -o "${OBJ_DIR}/js_parser.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${JS_GRAMMAR_SRC}/src" \
	-c "${JS_GRAMMAR_SRC}/src/scanner.c" -o "${OBJ_DIR}/js_scanner.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${GO_GRAMMAR_SRC}/src" \
	-c "${GO_GRAMMAR_SRC}/src/parser.c" -o "${OBJ_DIR}/go_parser.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${CS_GRAMMAR_SRC}/src" \
	-c "${CS_GRAMMAR_SRC}/src/parser.c" -o "${OBJ_DIR}/cs_parser.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${CS_GRAMMAR_SRC}/src" \
	-c "${CS_GRAMMAR_SRC}/src/scanner.c" -o "${OBJ_DIR}/cs_scanner.o"

"${CC}" "${COMMON_CFLAGS[@]}" -I"${TS_INCLUDE_DIR}" \
	-c "${SCRIPT_DIR}/wayfinder_ts_shim.c" -o "${OBJ_DIR}/wayfinder_ts_shim.o"

OBJS=(
	"${OBJ_DIR}/ts_lib.o"
	"${OBJ_DIR}/ts_parser.o"
	"${OBJ_DIR}/ts_scanner.o"
	"${OBJ_DIR}/tsx_parser.o"
	"${OBJ_DIR}/tsx_scanner.o"
	"${OBJ_DIR}/js_parser.o"
	"${OBJ_DIR}/js_scanner.o"
	"${OBJ_DIR}/go_parser.o"
	"${OBJ_DIR}/cs_parser.o"
	"${OBJ_DIR}/cs_scanner.o"
	"${OBJ_DIR}/wayfinder_ts_shim.o"
)

STATIC_LIB="${OUT_DIR}/libwayfinder_treesitter.a"
rm -f "${STATIC_LIB}"
"${AR}" rcs "${STATIC_LIB}" "${OBJS[@]}"

case "${RID}" in
	osx-*)
		SHARED_LIB="${OUT_DIR}/libwayfinder_treesitter.dylib"
		"${CC}" -mmacosx-version-min=14.0 -dynamiclib -Wl,-install_name,@rpath/libwayfinder_treesitter.dylib \
			-o "${SHARED_LIB}" "${OBJS[@]}"
		;;
	linux-*)
		SHARED_LIB="${OUT_DIR}/libwayfinder_treesitter.so"
		"${CC}" -shared -Wl,-soname,libwayfinder_treesitter.so \
			-o "${SHARED_LIB}" "${OBJS[@]}"
		;;
	*)
		echo "Unsupported RID for Unix build script: ${RID}" >&2
		exit 1
		;;
esac

rm -rf "${OBJ_DIR}"
echo "Built:"
echo "  ${STATIC_LIB}"
echo "  ${SHARED_LIB}"
