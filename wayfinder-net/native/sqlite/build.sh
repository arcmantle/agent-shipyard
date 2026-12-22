#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
VENDOR_DIR="${SCRIPT_DIR}/vendor"
BUILD_DIR="${SCRIPT_DIR}/build"

mkdir -p "${VENDOR_DIR}" "${BUILD_DIR}"

SQLITE_VEC_VERSION="v0.1.7-alpha.2"
GO_MOD_CACHE="${GOMODCACHE:-${HOME}/go/pkg/mod}"

find_sqlite_vec_source() {
	if [ -f "${VENDOR_DIR}/sqlite-vec.c" ] && [ -f "${VENDOR_DIR}/sqlite-vec.h" ]; then
		return 0
	fi
	local candidate="${GO_MOD_CACHE}/github.com/asg017/sqlite-vec-go-bindings@${SQLITE_VEC_VERSION}/cgo"
	if [ -f "${candidate}/sqlite-vec.c" ] && [ -f "${candidate}/sqlite-vec.h" ]; then
		cp "${candidate}/sqlite-vec.c" "${VENDOR_DIR}/sqlite-vec.c"
		cp "${candidate}/sqlite-vec.h" "${VENDOR_DIR}/sqlite-vec.h"
		chmod u+w "${VENDOR_DIR}/sqlite-vec.c" "${VENDOR_DIR}/sqlite-vec.h"
		return 0
	fi
	echo "Downloading sqlite-vec ${SQLITE_VEC_VERSION}..." >&2
	curl -fsSL "https://github.com/asg017/sqlite-vec/releases/download/${SQLITE_VEC_VERSION}/sqlite-vec-${SQLITE_VEC_VERSION#v}-amalgamation.tar.gz" \
		| tar -xz -C "${VENDOR_DIR}"
}

find_sqlite_headers() {
	if [ -f "${VENDOR_DIR}/sqlite3ext.h" ] && { [ -f "${VENDOR_DIR}/sqlite3.h" ] || [ -f "${VENDOR_DIR}/sqlite3-binding.h" ]; }; then
		return 0
	fi
	local header_dir=""
	for candidate in "${GO_MOD_CACHE}"/github.com/arcmantle/go-sqlite3@*; do
		if [ -f "${candidate}/sqlite3ext.h" ] && [ -f "${candidate}/sqlite3-binding.h" ]; then
			header_dir="${candidate}"
		fi
	done
	if [ -n "${header_dir}" ]; then
		cp "${header_dir}/sqlite3ext.h" "${VENDOR_DIR}/sqlite3ext.h"
		cp "${header_dir}/sqlite3-binding.h" "${VENDOR_DIR}/sqlite3-binding.h"
		cp "${header_dir}/sqlite3-binding.h" "${VENDOR_DIR}/sqlite3.h"
		chmod u+w "${VENDOR_DIR}/sqlite3ext.h" "${VENDOR_DIR}/sqlite3-binding.h" "${VENDOR_DIR}/sqlite3.h"
		return 0
	fi
	echo "Downloading SQLite amalgamation headers..." >&2
	local zip_path="${VENDOR_DIR}/sqlite-amalgamation.zip"
	curl -fsSL "https://www.sqlite.org/2025/sqlite-amalgamation-3490100.zip" -o "${zip_path}"
	unzip -qo -j "${zip_path}" "*/sqlite3.h" "*/sqlite3ext.h" -d "${VENDOR_DIR}"
	rm -f "${zip_path}"
}

find_sqlite_vec_source
find_sqlite_headers

OS_NAME="$(uname -s)"
ARCH_NAME="$(uname -m)"
CC="${CC:-cc}"

EXTRA_FLAGS=()
if [ "${ARCH_NAME}" = "arm64" ] || [ "${ARCH_NAME}" = "aarch64" ]; then
	EXTRA_FLAGS+=("-DSQLITE_VEC_ENABLE_NEON")
fi

case "${OS_NAME}" in
	Darwin)
		OUTPUT="${BUILD_DIR}/vec0.dylib"
		"${CC}" -O3 -fPIC -mmacosx-version-min=14.0 -dynamiclib \
			-I"${VENDOR_DIR}" \
			"${EXTRA_FLAGS[@]}" \
			-Wl,-install_name,@rpath/vec0.dylib \
			-o "${OUTPUT}" \
			"${VENDOR_DIR}/sqlite-vec.c" \
			-lm
		;;
	Linux)
		OUTPUT="${BUILD_DIR}/vec0.so"
		"${CC}" -O3 -fPIC -shared \
			-I"${VENDOR_DIR}" \
			"${EXTRA_FLAGS[@]}" \
			-o "${OUTPUT}" \
			"${VENDOR_DIR}/sqlite-vec.c" \
			-lm
		;;
	*)
		echo "Unsupported OS: ${OS_NAME}" >&2
		exit 1
		;;
esac

echo "Built ${OUTPUT}"
