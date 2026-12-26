#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="/home/runner/work/OneCoolThing/OneCoolThing"
BASH_BIN="$REPO_ROOT/Coolthings/Linux/bash/linuxinfo"
ZSH_BIN="$REPO_ROOT/Coolthings/Linux/zsh/linuxinfo"

assert_contains() {
  local haystack="$1"
  local needle="$2"
  local label="$3"
  if ! grep -Fq "$needle" <<<"$haystack"; then
    echo "FAIL: $label"
    echo "Expected to find: $needle"
    exit 1
  fi
  echo "PASS: $label"
}

assert_no_ansi() {
  local txt="$1"
  local label="$2"
  if grep -Eq '\x1b\[[0-9;]*m' <<<"$txt"; then
    echo "FAIL: $label (found ANSI sequence)"
    exit 1
  fi
  echo "PASS: $label"
}

run_suite() {
  local shell_name="$1"
  local bin="$2"

  echo "Running $shell_name suite..."

  out="$($bin --help)"
  assert_contains "$out" "linuxinfo - Linux Swiss Army Knife utility" "$shell_name help"

  out="$($bin --version)"
  assert_contains "$out" "linuxinfo 1.0.0" "$shell_name version"

  out="$($bin --no-color system)"
  assert_contains "$out" "System Overview" "$shell_name system overview"
  assert_no_ansi "$out" "$shell_name no-color"

  out="$($bin overview)"
  assert_contains "$out" "System Overview" "$shell_name alias overview"

  out="$($bin ram)"
  assert_contains "$out" "Memory" "$shell_name alias ram"

  out="$($bin net dns)"
  assert_contains "$out" "DNS" "$shell_name alias net"

  tmpdir=$(mktemp -d)
  mkdir -p "$tmpdir/dir one/sub"
  touch "$tmpdir/dir one/sub/file one.log"
  touch "$tmpdir/dir one/.hidden"

  out="$($bin tree "$tmpdir/dir one" --depth 3 --files)"
  assert_contains "$out" "file one.log" "$shell_name tree path with spaces"

  out="$($bin find "*.log" "$tmpdir/dir one" --type file)"
  assert_contains "$out" "file one.log" "$shell_name find pattern"

  out="$($bin find --name "*.log" --path "$tmpdir/dir one" --modified 7d --type file)"
  assert_contains "$out" "Find" "$shell_name find modified"

  rm -rf "$tmpdir"

  if "$bin" does-not-exist >/tmp/linuxinfo-invalid.out 2>&1; then
    echo "FAIL: $shell_name invalid command should fail"
    exit 1
  fi
  assert_contains "$(cat /tmp/linuxinfo-invalid.out)" "Unknown command" "$shell_name invalid command"

  out="$($bin --json system)"
  assert_contains "$out" "\"hostname\"" "$shell_name json overview"

  echo "$shell_name suite done"
}

run_suite "bash" "$BASH_BIN"

if command -v zsh >/dev/null 2>&1; then
  run_suite "zsh" "$ZSH_BIN"
else
  echo "SKIP: zsh not installed in environment"
fi

echo "All linuxinfo tests passed"
