#!/usr/bin/env bash
# Out-of-process macOS accessibility audit of the built Showcase application.
#
# Launches the Showcase as a real .app, then runs tools/CocoaAccessibilityAudit against it
# through the same AXUIElement API VoiceOver uses: the whole tree, every tab, the context
# menu, the menu bar with a nested submenu, and a hover ToolTip. Each scenario starts a fresh
# process so a failure cannot leak state into the next one.
#
# Needs: a GUI session and the Accessibility permission (TCC) for the process running this
# script. A missing permission is reported as such (exit 3), never as a product failure.
# Not run in CI: hosted macOS runners are scarce, so this is a local check. --grant-tcc edits the
# system TCC database with sudo (best effort); use it only on a disposable machine.
#
# Usage: eng/progpu-wpf-macos-accessibility.sh [--bundle <app>] [--output <dir>]
#        [--scenario <name>]... [--grant-tcc]
# Scenarios: tree tabs menus tooltip (default: all).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet="dotnet"
[[ -x "${repo_root}/.dotnet/dotnet" ]] && dotnet="${repo_root}/.dotnet/dotnet"

bundle=""
output="${repo_root}/artifacts/accessibility/macos"
grant_tcc=0
scenarios=()
while [[ $# -gt 0 ]]; do
  case "$1" in
    --bundle) bundle="$2"; shift 2 ;;
    --output) output="$2"; shift 2 ;;
    --scenario) scenarios+=("$2"); shift 2 ;;
    --grant-tcc) grant_tcc=1; shift ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
[[ ${#scenarios[@]} -eq 0 ]] && scenarios=(tree tabs menus tooltip)

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "This audit needs macOS." >&2
  exit 2
fi

# Audit flags per scenario. Kept in one place so the workflow and local runs agree.
scenario_flags() {
  case "$1" in
    tree) echo "" ;;
    tabs) echo "--tabs" ;;
    menus) echo "--context-menu --menu-bar --submenu Recent" ;;
    tooltip) echo "--tooltip Refresh" ;;
    *) echo "unknown scenario: $1" >&2; return 1 ;;
  esac
}

mkdir -p "${output}"
output="$(cd "${output}" && pwd)"

grant_accessibility() {
  # Best effort: hosted macOS images let the runner user edit the system TCC database with
  # sudo. The schema differs between releases, so any failure is logged and ignored; the audit
  # itself reports a missing permission precisely.
  local db="/Library/Application Support/com.apple.TCC/TCC.db"
  local clients=("/bin/bash" "/bin/zsh" "/usr/bin/osascript" "$(command -v "${dotnet}" || true)")
  for client in "${clients[@]}"; do
    [[ -n "${client}" ]] || continue
    for service in kTCCServiceAccessibility kTCCServicePostEvent kTCCServiceScreenCapture; do
      sudo sqlite3 "${db}" \
        "INSERT OR REPLACE INTO access VALUES('${service}','${client}',1,2,4,1,NULL,NULL,0,'UNUSED',NULL,0,$(date +%s));" \
        >/dev/null 2>&1 || echo "note: could not grant ${service} to ${client}" >&2
    done
  done
}
[[ "${grant_tcc}" == "1" ]] && grant_accessibility

if [[ -z "${bundle}" ]]; then
  echo "Preparing the Showcase .app bundle..."
  "${repo_root}/tools/XcuiAccessibilityAudit/prepare-app.sh" | tee "${output}/prepare-app.log"
  bundle="${repo_root}/artifacts/xcui-showcase/ProGPU.Wpf.ShowcaseApp.app"
fi
[[ -d "${bundle}" ]] || { echo "bundle not found: ${bundle}" >&2; exit 2; }

echo "Building the audit tool..."
"${dotnet}" build "${repo_root}/tools/CocoaAccessibilityAudit" -c Debug -v:minimal
audit_dll="${repo_root}/artifacts/bin/CocoaAccessibilityAudit/Debug/net10.0/CocoaAccessibilityAudit.dll"
[[ -f "${audit_dll}" ]] || { echo "audit tool missing: ${audit_dll}" >&2; exit 2; }

process_name="$(basename "${bundle}" .app)"
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-LatestMajor}"

stop_app() {
  pkill -f "${process_name}\$" >/dev/null 2>&1 || true
  sleep 2
}
trap stop_app EXIT

failed=0
permission_missing=0
for scenario in "${scenarios[@]}"; do
  flags="$(scenario_flags "${scenario}")"
  log="${output}/${scenario}.audit.txt"
  app_log="${output}/${scenario}.app.log"
  echo "== ${scenario} (${flags:-no extra flags})"

  stop_app
  rm -f "${app_log}" "${log}"
  open -n --stderr "${app_log}" "${bundle}"

  # Wait for the application to publish a readable window: audit exit 3 means the AX tree is
  # not ready yet (or the permission is missing); anything else is a real result. A crash-
  # recovery dialog from an earlier run would be the only "window", so dismiss it by relaunch.
  code=3
  for attempt in $(seq 1 24); do
    sleep 5
    set +e
    # shellcheck disable=SC2086
    AUDIT_SHOT_DIR="${output}" "${dotnet}" "${audit_dll}" "${process_name}" ${flags} >"${log}" 2>&1
    code=$?
    set -e
    if [[ ${code} -ne 3 ]]; then break; fi
    if grep -q "kAXErrorAPIDisabled\|grant Accessibility" "${log}"; then
      break
    fi
  done

  tail -n 4 "${log}" || true
  if [[ ${code} -eq 0 ]]; then
    echo "   PASS"
  elif grep -q "kAXErrorAPIDisabled\|grant Accessibility" "${log}"; then
    # Not a product result: the process may not use the AX API at all.
    echo "   NO PERMISSION (exit ${code})"
    permission_missing=1
  else
    echo "   FAIL (exit ${code})"
    failed=1
    screencapture -x "${output}/${scenario}.failure.png" >/dev/null 2>&1 || true
  fi
done

if [[ ${permission_missing} -eq 1 ]]; then
  echo "The Accessibility permission was not granted to this process; those scenarios are not product evidence." >&2
  echo "Grant it in System Settings > Privacy & Security > Accessibility, or pass --grant-tcc on a runner." >&2
fi
# A real scenario failure wins over a missing permission: it must never be reported as exit 3.
if [[ ${failed} -eq 1 ]]; then exit 1; fi
if [[ ${permission_missing} -eq 1 ]]; then exit 3; fi
exit 0
