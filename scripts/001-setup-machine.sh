#!/usr/bin/env sh
# Runs scripts/001-setup-machine.ps1 on macOS and Linux. PowerShell 7 is installed for the current user
# (no administrator rights) when it is missing.
#
# Usage: 001-setup-machine.sh [--test] [--accept-sql-eula] [--ollama auto|container|native]
#                             [--web-port PORT] [--skip-install] [--dry-run] [--stop]
# The options have the same meaning as the parameters of 001-setup-machine.ps1.
set -eu

powershell_version=7.6.6
script_directory=$(cd "$(dirname "$0")" && pwd)

fail() {
	echo "$1" >&2
	exit 1
}

sha256_of() {
	if command -v sha256sum >/dev/null 2>&1; then
		sha256sum "$1" | cut -d ' ' -f 1
	else
		shasum -a 256 "$1" | cut -d ' ' -f 1
	fi
}

find_powershell() {
	if command -v pwsh >/dev/null 2>&1; then
		command -v pwsh
		return 0
	fi
	candidate="$HOME/.local/share/localrag/powershell/$powershell_version/pwsh"
	if [ -x "$candidate" ]; then
		echo "$candidate"
		return 0
	fi
	return 1
}

# Subshell body, so the temporary directory is removed before the script execs PowerShell.
install_powershell() (
	case "$(uname -s)" in
		Darwin) platform=osx ;;
		Linux) platform=linux ;;
		*) fail "Unsupported operating system: $(uname -s). On Windows run scripts/001-setup-machine.ps1." ;;
	esac
	# SHA-256 values of the pinned release, from its hashes.sha256 asset.
	case "$platform-$(uname -m)" in
		linux-x86_64 | linux-amd64) architecture=x64; expected=ddbc4a2d113bbd46d283cfedcbcd117a70caefd7673f41f2b4e0000badf103bc ;;
		linux-aarch64 | linux-arm64) architecture=arm64; expected=924829e54c983648f6f1419a2dc7f9433c861b2fb5bd57736ff096c24f133729 ;;
		osx-x86_64) architecture=x64; expected=e325ed9f666894eb39a5ea52800b602da2fb4242bbe9747ceddb39cdc66de805 ;;
		osx-arm64) architecture=arm64; expected=6df833d094ebac1c1a74340d7b3437f4aaf5e03ce640484a1c4359f3ce8b3db1 ;;
		*) fail "Unsupported CPU architecture: $(uname -m)." ;;
	esac
	command -v curl >/dev/null 2>&1 || fail 'curl is required to download PowerShell.'

	asset="powershell-$powershell_version-$platform-$architecture.tar.gz"
	work=$(mktemp -d "${TMPDIR:-/tmp}/localrag-setup.XXXXXX")
	trap 'rm -rf "$work"' EXIT
	echo "Installing PowerShell $powershell_version for the current user ($asset)..."
	curl -fsSL "https://github.com/PowerShell/PowerShell/releases/download/v$powershell_version/$asset" -o "$work/$asset"
	actual=$(sha256_of "$work/$asset")
	[ "$actual" = "$expected" ] || fail "SHA-256 mismatch for $asset. Expected $expected; found $actual."

	install_directory="$HOME/.local/share/localrag/powershell/$powershell_version"
	mkdir -p "$install_directory"
	tar -xzf "$work/$asset" -C "$install_directory"
	chmod +x "$install_directory/pwsh"
)

dry_run=0
skip_install=0
for argument in "$@"; do
	shift
	case "$argument" in
		--test) set -- "$@" -Test ;;
		--accept-sql-eula) set -- "$@" -AcceptSqlEula ;;
		--ollama) set -- "$@" -Ollama ;;
		--web-port) set -- "$@" -WebPort ;;
		--skip-install) skip_install=1; set -- "$@" -SkipInstall ;;
		--dry-run) dry_run=1; set -- "$@" -DryRun ;;
		--stop) set -- "$@" -Stop ;;
		-h | --help) sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
		*) set -- "$@" "$argument" ;;
	esac
done

if ! powershell=$(find_powershell); then
	if [ "$skip_install" = 1 ]; then
		fail 'PowerShell is required but was not found, and --skip-install was specified.'
	fi
	if [ "$dry_run" = 1 ]; then
		echo "[dry-run] Install PowerShell $powershell_version for the current user (no administrator rights)"
		echo 'Run again without --dry-run to install PowerShell and print the full plan.'
		exit 0
	fi
	install_powershell
	powershell="$HOME/.local/share/localrag/powershell/$powershell_version/pwsh"
fi

exec "$powershell" -NoProfile -File "$script_directory/001-setup-machine.ps1" "$@"
