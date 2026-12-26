#!/usr/bin/env bash
# Compares benchmarks before and after a change, on this machine.
# Design and thresholds: docs/changes/2026-12-12-local-benchmarks/intent.md
#
#   scripts/bench.sh compare --filter <pattern>... [--base <ref>] [--on-mains]
#       measure HEAD against its merge-base with main (or <ref>) and print a Markdown table for the PR
#   scripts/bench.sh report <comparison-dir>
#       print the table of an earlier comparison again from its raw results
#
#   --filter    BenchmarkDotNet patterns, e.g. '*.Modify10k_Unfiltered*'. Quote them.
#   --on-mains  the user has confirmed this computer is plugged in; needed only when that can't be detected
#
# Once per computer: git config --global viewengine.benchMachine <label>   (desktop, xps15; not the host name)
# Needs jq. Progress goes to stderr, the table to stdout.
set -euo pipefail

PAIRS=3
ITERATIONS=15
WARMUPS=5
TIME_THRESHOLD=10   # percent, and every after run must fall outside the range of the before runs
ALLOC_THRESHOLD=1   # percent
PROJECT=src/LiveViewEngine.Core.Benchmarks

die() { echo "bench: $*" >&2; exit 1; }
log() { echo "bench: $*" >&2; }
native() { if command -v cygpath >/dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

check_power() {
  local state
  state=$(powershell.exe -NoProfile -Command "Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus" 2>/dev/null | tr -d '\r\n ') || state=
  case "$state" in
    Online) ;;
    Offline) die "this computer is on battery; plug it in before running benchmarks" ;;
    *) [[ -n $ON_MAINS ]] || die "can't tell whether this computer is plugged in; ask the user, then pass --on-mains" ;;
  esac
}

tfm() { # <worktree>: the benchmark project's target framework
  (cd "$1" && dotnet msbuild "$PROJECT" -getProperty:TargetFramework) | tr -d '\r\n '
}

use_tfm() { # <worktree> <tfm>: pin the framework in a benchmark project copied from the other side
  local csproj; csproj=$(ls "$1/$PROJECT"/*.csproj)
  if grep -q '<TargetFramework>' "$csproj"; then
    sed -i "s|<TargetFramework>[^<]*</TargetFramework>|<TargetFramework>$2</TargetFramework>|" "$csproj"
  else
    sed -i "s|</Project>|<PropertyGroup><TargetFramework>$2</TargetFramework></PropertyGroup></Project>|" "$csproj"
  fi
}

build() { (cd "$1" && dotnet build -c Release "$PROJECT") >"$2" 2>&1; }

show_errors() { grep -E 'error [A-Z]+[0-9]+' "$1" | sort -u | head -10 >&2 || tail -20 "$1" >&2; }

bench() { # <worktree> <args>...
  local dir=$1; shift
  (cd "$dir" && dotnet run -c Release --no-build --project "$PROJECT" -- "$@")
}

report() { # <comparison-dir>
  local dir=$1 files
  [[ -f $dir/meta.json ]] || die "no comparison in $dir"
  shopt -s nullglob
  files=("$dir"/pair*-*/results/*.json)
  shopt -u nullglob
  (( ${#files[@]} )) || die "no results in $dir"
  jq -nr --slurpfile meta "$dir/meta.json" \
    --argjson timeLimit "$TIME_THRESHOLD" --argjson allocLimit "$ALLOC_THRESHOLD" '
    def median: sort | if length % 2 == 1 then .[(length - 1) / 2] else (.[length / 2 - 1] + .[length / 2]) / 2 end;
    def round2: . * 100 | round / 100;
    def percent: (. * 10 | round / 10) | if . == 0 then "0%" elif . > 0 then "+\(.)%" else "\(.)%" end;
    def time: if . >= 1e9 then "\(. / 1e9 | round2) s" elif . >= 1e6 then "\(. / 1e6 | round2) ms"
      elif . >= 1e3 then "\(. / 1e3 | round2) us" else "\(round2) ns" end;
    def bytes: if . >= 1048576 then "\(. / 1048576 | round2) MB" elif . >= 1024 then "\(. / 1024 | round2) KB"
      else "\(round2) B" end;
    def span: "\(median | time) (\(min | time) to \(max | time))";

    def timeVerdict($before; $after):
      ($before | median) as $b | ($after | median) as $a
      | if $b <= 0 then {state: "inconclusive", text: "too fast to measure"}
        else (($a - $b) / $b * 100) as $delta
        | if ($delta | fabs) < $timeLimit then {state: "same", text: "\($delta | percent), no change"}
          elif all($after[]; . < ($before | min) or . > ($before | max))
          then {state: "changed", text: "**\($delta | percent)**"}
          else {state: "inconclusive", text: "\($delta | percent), inconclusive"} end
        end;
    def allocVerdict($b; $a):
      if $b == 0 and $a == 0 then {state: "same", text: "no change"}
      elif $b == 0 then {state: "changed", text: "**+\($a | bytes)/op**"}
      else (($a - $b) / $b * 100) as $delta
        | if ($delta | fabs) > $allocLimit then {state: "changed", text: "**\($delta | percent)**"}
          else {state: "same", text: "\($delta | percent), no change"} end
      end;

    $meta[0] as $m
    | [inputs | {run: (input_filename | capture("pair(?<pair>[0-9]+)-(?<side>before|after)/results/")),
                 host: .HostEnvironmentInfo, benchmarks: .Benchmarks}] as $files
    | [$files[] | .run as $run | .benchmarks[]
        | {pair: $run.pair, side: $run.side, name: (.FullName | sub("^LiveViewEngine\\.Core\\.Benchmarks\\."; "")),
           time: .Statistics.Median, alloc: .Memory.BytesAllocatedPerOperation}] as $rows
    | ([$rows[] | select(.time == null or .alloc == null) | .name] | unique) as $failed
    | if ($failed | length) > 0 then error("no measurement for \($failed | join(", ")); see run.log") else . end
    | [$rows | group_by(.name)[]
        | .[0].name as $name
        | [.[] | select(.side == "before")] as $before | [.[] | select(.side == "after")] as $after
        | if ($before | length) != $m.pairs or ($after | length) != $m.pairs
          then error("\($name) is missing from some runs; see run.log") else . end
        | {name: $name, before: ($before | map(.time)), after: ($after | map(.time)),
           allocBefore: ($before | map(.alloc) | median), allocAfter: ($after | map(.alloc) | median)}
        | . + {time: timeVerdict(.before; .after), alloc: allocVerdict(.allocBefore; .allocAfter)}] as $table
    | def runtime($side): [$files[] | select(.run.side == $side) | .host.RuntimeVersion] | unique | join(", ");
      def dotnet($side): "\($m[$side].tfm) on \(runtime($side)), SDK \($m[$side].sdk)";
      def count(f): [$table[] | select(f)] | length;
      count(.time.state == "changed" or .alloc.state == "changed") as $changed
    | count(.time.state == "inconclusive") as $inconclusive
    | "Performance: \($changed) of \($table | length) benchmarks changed"
        + (if $inconclusive > 0 then ", \($inconclusive) with inconclusive time" else "" end)
        + " (`\($m.machine)`)",
      "",
      "| Benchmark | Time before | Time after | Time | Allocated before | Allocated after | Allocated |",
      "|---|---|---|---|---|---|---|",
      ($table[] | "| `\(.name | gsub("\\|"; "\\|"))` | \(.before | span) | \(.after | span) | \(.time.text)"
        + " | \(.allocBefore | bytes) | \(.allocAfter | bytes) | \(.alloc.text) |"),
      "",
      "- Commits: `\($m.before.commit)` (before), `\($m.after.commit)` (after)",
      "- Settings: \($m.pairs) alternating pairs, \($m.iterations) iterations, \($m.warmups) warm-ups;"
        + " median of the run medians (fastest to slowest run)",
      "- Machine: `\($m.machine)`, \($files[0].host.ProcessorName), \($files[0].host.OsVersion)",
      (if dotnet("before") == dotnet("after") then "- .NET: \(dotnet("after"))"
       else "- .NET before: \(dotnet("before"))", "- .NET after: \(dotnet("after"))" end)
  ' "${files[@]}" | tr -d '\r'
}

compare() {
  local filters=() base_ref= machine base head
  ON_MAINS=
  while (( $# )); do
    case "$1" in
      --filter) shift; while (( $# )) && [[ $1 != --* ]]; do filters+=("$1"); shift; done ;;
      --base) base_ref=${2:?--base needs a ref}; shift 2 ;;
      --on-mains) ON_MAINS=1; shift ;;
      *) die "unknown argument '$1'" ;;
    esac
  done
  (( ${#filters[@]} )) || die "--filter is required; the full suite takes hours"
  command -v jq >/dev/null || die "jq is missing"
  machine=$(git config viewengine.benchMachine) ||
    die "no label for this computer; set one with: git config --global viewengine.benchMachine <desktop|xps15>"
  check_power

  root=$(git rev-parse --show-toplevel)
  cd "$root"
  head=$(git rev-parse HEAD)
  if [[ -n $base_ref ]]; then
    base=$(git rev-parse --verify --quiet "$base_ref^{commit}") || die "unknown ref '$base_ref'"
  else
    base=$(git merge-base main HEAD) || die "no merge-base with main; pass --base"
    [[ $base != "$head" ]] || die "HEAD has no commits after main; commit the change or pass --base"
  fi
  [[ -z $(git status --porcelain) ]] || log "warning: uncommitted changes are not measured"

  # TMP and root are global, so the EXIT trap still sees them after this function returns.
  TMP=$(mktemp -d)
  trap 'cd "$root"; for t in before after; do git worktree remove --force "$TMP/$t" 2>/dev/null || true; done
        rm -rf "$TMP" || true; git worktree prune' EXIT
  trap 'exit 130' INT TERM
  export MSBUILDDISABLENODEREUSE=1
  git worktree add --quiet --detach "$TMP/before" "$base"
  git worktree add --quiet --detach "$TMP/after" "$head"

  local after_tfm before_tfm
  after_tfm=$(tfm "$TMP/after")
  [[ -n $after_tfm ]] || die "the benchmark project must have a single TargetFramework"
  before_tfm=$after_tfm
  [[ ! -d $TMP/before/$PROJECT ]] || before_tfm=$(tfm "$TMP/before")
  rm -rf "${TMP:?}/before/$PROJECT"
  mkdir -p "$TMP/before/$PROJECT"
  cp -r "$TMP/after/$PROJECT/." "$TMP/before/$PROJECT/"
  [[ $(tfm "$TMP/before") == "$before_tfm" ]] || use_tfm "$TMP/before" "$before_tfm"

  log "building ${base:0:7} (before) and ${head:0:7} (after)"
  local before_build after_build failed=
  build "$TMP/before" "$TMP/before.log" & before_build=$!
  build "$TMP/after" "$TMP/after.log" & after_build=$!
  wait "$after_build" || { show_errors "$TMP/after.log"; failed="HEAD does not build"; }
  wait "$before_build" || [[ -n $failed ]] || {
    show_errors "$TMP/before.log"
    failed="HEAD's benchmarks do not compile against the baseline ${base:0:7}, so there is nothing to compare"
  }
  [[ -z $failed ]] || die "$failed"

  local count
  count=$(bench "$TMP/after" --list flat --filter "${filters[@]}" | grep -c '^LiveViewEngine\.') || true
  (( count )) || die "no benchmark matches: ${filters[*]}"

  local out
  mkdir -p "$root/BenchmarkDotNet.Artifacts"
  out=$(mktemp -d "$root/BenchmarkDotNet.Artifacts/compare-$(date +%Y%m%d-%H%M%S)-XXXX")
  jq -n --arg machine "$machine" --arg base "${base:0:7}" --arg head "${head:0:7}" \
    --arg baseTfm "$before_tfm" --arg headTfm "$after_tfm" \
    --arg baseSdk "$(cd "$TMP/before" && dotnet --version | tr -d '\r')" \
    --arg headSdk "$(cd "$TMP/after" && dotnet --version | tr -d '\r')" \
    --argjson pairs "$PAIRS" --argjson iterations "$ITERATIONS" --argjson warmups "$WARMUPS" \
    '{machine: $machine, pairs: $pairs, iterations: $iterations, warmups: $warmups,
      before: {commit: $base, tfm: $baseTfm, sdk: $baseSdk},
      after: {commit: $head, tfm: $headTfm, sdk: $headSdk}}' >"$out/meta.json"

  log "$count benchmark method(s), $((PAIRS * 2)) runs; keep the computer idle"
  local pair side run
  for (( pair = 1; pair <= PAIRS; pair++ )); do
    for side in before after; do
      check_power
      run=$out/pair$pair-$side
      mkdir "$run"
      log "pair $pair of $PAIRS: $side"
      bench "$TMP/$side" --filter "${filters[@]}" --iterationCount "$ITERATIONS" --warmupCount "$WARMUPS" \
        --memory --exporters json --artifacts "$(native "$run")" >"$run/run.log" 2>&1 ||
        { tail -20 "$run/run.log" >&2; die "the $side run of pair $pair failed; see $run/run.log"; }
    done
  done

  log "raw results: ${out#"$root"/}"
  report "$out"
}

case "${1:-}" in
  compare) shift; compare "$@" ;;
  report) report "${2:?usage: bench.sh report <comparison-dir>}" ;;
  *) sed -n '2,/^set -/{/^#/s/^# \{0,1\}//p}' "$0" ;;
esac
