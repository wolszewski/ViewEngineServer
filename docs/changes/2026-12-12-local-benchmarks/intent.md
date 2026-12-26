# Compare benchmarks before and after a change, on a local machine

- **Status:** Done
- **Date:** 2026-12-25
- **Findings:** none. Source issue: #65
- **PRs:** #73, #74

## Problem

Performance is this project's primary constraint, but nothing makes a change prove its effect on it.

- `docs/changes/README.md` asks for "Benchmarks for touched hot paths: before and after". No script or
  document says how, and small fixes have no intent, so they never see that checklist.
- `BenchmarkDotNet.Artifacts/` is gitignored and holds no baseline to compare against.
- Nothing asks whether a benchmark covers the changed code. The
  [fieldmask notes](../2026-09-13-fieldmask-dynamic-width/notes.md) record one that never reached the code it
  was named after.
- No record shows how performance has moved from PR to PR.

A single before run and a single after run are not enough. Nine runs of one commit on the desktop
([notes.md](notes.md)) differed by 1-8% in time at 15 iterations and by up to 48% with `--job short`.
Allocations differed by at most 0.02%.

## Goal

One command compares a branch with its baseline and prints a table that can go into a PR. Every PR that
touches a hot path is measured by a benchmark that covers it, and every detected change is logged.

## Non-goals

- **Running benchmarks on GitHub.** They run only on the local machines listed below. CI keeps compiling them.
- **Blocking a PR on a result.** The numbers inform a decision; a regression can be accepted with a reason.
- **Stored baselines.** The baseline is rebuilt for each comparison, so it cannot go stale or come from
  another machine.
- **Measuring the noise on `xps15`.** The thresholds come from `desktop`. If a same-commit comparison is run on the
  XPS at some point, its result can go into `notes.md`.
- **Load tests.** Making the NBomber runs repeatable is separate work (#72).
- **Benchmarks for the outbound path.** Today's engine benchmarks publish to a `NullPublisher`, so encoding,
  queueing and flushing are not measured. Adding those benchmarks is separate work (#71).

## Design

### `scripts/bench.sh compare --filter <pattern>... [--base <ref>]`

1. Resolve the baseline: the merge-base with `main`, or `--base`.
2. Check out the baseline and `HEAD` in two temporary worktrees outside the repository. Uncommitted changes
   are not measured, so the script warns when there are any.
3. Use `HEAD`'s benchmark project on both sides for ordinary comparisons. For .NET upgrades, share `HEAD`'s
   benchmark sources but use and report each side's intended SDK, target framework, and runtime. If the
   benchmark does not compile against the baseline, stop and say so.
4. Build both in Release, then run three alternating pairs (before, after, before, ...) with 15 iterations and
   5 warm-ups. Alternating spreads slow periods of the machine over both sides.
5. Take each run's median, compare the median of the three runs per side, and print a Markdown table with both
   commits, the settings, the machine label, CPU, OS and .NET version.
6. Save each run's raw results in its own subdirectory under a unique comparison directory in the original
   checkout's gitignored `BenchmarkDotNet.Artifacts/` directory. Then remove the temporary worktrees.

`--filter` is required. Three benchmarks take about 6 minutes on the desktop; the full suite would take hours.
The script needs `jq`, as `scripts/board.sh` already does.

### What counts as a change

| Metric | Changed when | Otherwise |
|---|---|---|
| Allocated | differs from a nonzero baseline by more than 1%, or goes from zero to positive (report the increase in bytes per operation instead of a percentage) | no change |
| Time | differs by 10% or more, **and** every after run is outside the range of the before runs | under 10%: no change detected; 10% or more with overlap: inconclusive |

These are starting values from three benchmarks on the desktop. They live in one place in the script.

### Machines

| Label | Machine | Use |
|---|---|---|
| `desktop` | Ryzen 9 7950X3D | Default for timing |
| `xps15` | Dell XPS 15 9510 | Allocations and large timing differences, on mains power |

- Each computer stores its label once: `git config --global viewengine.benchMachine desktop`. The script
  refuses to run without it, and never prints the host name, because this repository is public.
- Both sides of a comparison run on one machine, in one invocation. Results from different machines are
  compared as percentages, never as milliseconds.
- Benchmarks never run on battery. The script checks the power state first and refuses to run on battery. If it
  cannot tell, it stops and asks for `--on-mains`; an agent passes that only after the user confirms the laptop
  is plugged in.
- A timing result from `xps15` that is inconclusive or close
  to the threshold is rerun on `desktop` before it is logged.

### Workflow rule: benchmark first

`docs/agents/workflow.md` gains a step before implementation:

1. Decide whether the change touches a hot path: ingest, indexes, delta propagation, snapshots, or outbound
   encoding and queueing. If not, the PR body says `Performance: not affected`.
2. Find a benchmark that runs the changed code with a workload that would show the difference. Check this in
   the code; a matching name is not evidence.
3. If there is none, add it as the first commit on the branch, before the change.
4. Run the comparison and put its table in the PR body under a `Performance:` line.

A new feature with no earlier version records its first numbers in the PR. Updates to .NET or to packages the
server ships with are compared too, even though they are chores.

### Performance log

`docs/performance-log.md` has one row per changed benchmark, newest first, and only for detected changes:

| Date | PR | Machine | Benchmark | Time | Allocated | Why |
|---|---|---|---|---|---|---|

Improvements and regressions are both logged. A regression's *Why* gives the reason for accepting it.
Inconclusive results stay in the PR. The row is added in the PR that causes it.

### Reminder

`scripts/hooks/pr-opened.sh` adds a warning when a PR changes `src/LiveViewEngine.Core`,
`src/LiveViewEngine.Collections`, `src/LiveViewEngine.TcpProtocol` or `src/LiveViewEngine.WebHost` and its body
has no `Performance:` line. It reminds and never blocks.

### Alternatives rejected

- **GitHub runners:** shared machines whose hardware can differ between runs, so timings are not comparable.
- **Committed baseline files:** they age with every merge and need one set per machine.
- **`--job short`:** the noisiest mode measured, up to 48% between runs of the same commit.
- **Pinning to one CCD of the desktop CPU:** two of three pinned runs were the fastest and nearly identical, but
  the third was 11-18% slower. Unproven, so it is not the default.

## Contract changes

None to the product. The PR and workflow conventions change as described above.

## Acceptance criteria

- [x] `bench.sh compare` on two identical commits reports no change in allocations or time on `desktop`
- [x] A deliberately added allocation and a deliberate slowdown of at least 20% are both reported as changed
- [x] A benchmark that exists only on the branch is measured against the baseline
- [x] A benchmark that does not compile against the baseline stops the run with a clear message
- [x] The script refuses to run without a machine label, and its output contains no host name
- [x] The script refuses to run on battery, and stops when the power state is unknown unless `--on-mains` is given
- [x] `workflow.md`, `docs/changes/README.md`, `CLAUDE.md` and the README describe the rule and the command
- [x] `docs/performance-log.md` exists, and the PR hook reminds about a missing `Performance:` line

## Risks and rollout

- **Noise can still look like a change.** One run in nine was slow throughout for an unknown reason. Alternating
  pairs and the range check reduce this; a surprising result should be rerun before it is logged.
- **Small regressions can add up below the thresholds.** `--base <older commit>` compares across many PRs.
- **The rule adds time to hot-path PRs.** The required filter keeps a run to the benchmarks that matter.
- **Outbound changes have no coverage yet**, so AR-11 (#59) and AR-13 (#44) must add benchmarks first or wait
  for #71.
