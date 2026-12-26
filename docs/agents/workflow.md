# Task workflow

Every task for this repo is a GitHub issue on the private Project board
[View Engine Server](https://github.com/users/wolszewski/projects/1). The board's **Status** says where a
task is; the issue holds what it is and every working note. Change the board only through
`scripts/board.sh` (run it without arguments for its commands).

## Start of a session

1. The session-start hook has already put the board in context: work in flight with its last hand-off
   note, then the top of the **frontier** (Todo items with no open blocker and no assignee, best first).
   Resume in-flight work before starting anything new. `scripts/board.sh list` and `next` show the rest.
2. Read the task: `gh issue view <n> --comments`. The latest comment is usually a hand-off note.

## Pick a path

Decide by the issue's triage label (see [triage-labels.md](triage-labels.md)):

| Label | Path |
|---|---|
| `ready-for-agent` | **Direct**: implement against the issue. Review findings carry *Fix* and *Done when*; those are the acceptance criteria. |
| `needs-triage` | **Intent → spec → tickets**, below. Changes to a contract (wire protocol, public API, options), work across components, and design choices always take this path. |
| `ready-for-human`, `needs-info` | Stop and tell the user what the issue is waiting on. |

### Direct

1. `scripts/board.sh start <n>`: assigns you and sets **In Progress**. Do it before the first commit.
2. If the change touches a hot path, follow **Benchmarks** below: the benchmark comes before the change.
3. Branch, then `/implement #<n>`: `tdd` at the seams the issue names, `code-review` before committing.
4. Open the PR with `Closes #<n>` in the body. A hook on `gh pr create` moves those issues to **In Review**
   and reports what it moved; if it says the PR closes nothing, fix the body and run
   `scripts/board.sh review <n>`.

### Intent → spec → tickets

1. `/grill-with-docs` on the issue until the design tree is resolved. Terms land in `GLOSSARY.md`, hard
   decisions in `docs/adr/`.
2. Write `docs/changes/YYYY-MM-DD-<slug>/intent.md` ([template](../changes/README.md)): the durable *why*,
   the design and the contract changes. List the issue numbers under **Findings**.
3. `/to-spec`: publishes the spec as a `ready-for-agent` issue. Link the intent from it, then make each
   source issue its sub-issue (`scripts/board.sh sub <spec> <n>`) and move them from `needs-triage` to
   `ready-for-agent`.
4. `/to-tickets #<spec>`: **tracer-bullet** tickets as sub-issues of the spec, with native blocking edges
   (`scripts/board.sh block`).
5. Work the frontier ticket by ticket as in **Direct**, or `/implement-spec #<spec>` for the whole spec on one
   branch. Each PR closes its tickets and the source issues it resolves. Close the spec when its last
   ticket closes.

### Chores

Dependency and tooling bumps, CI tweaks, workflow changes (`CLAUDE.md`, `docs/agents/`, `scripts/board.sh`,
`scripts/hooks/`), typo fixes: anything with no change to the product's behaviour or contracts and nothing to
decide. They get no issue and no board entry. Branch, commit with a `chore:`, `build:` or `ci:`
conventional-commit message, and open a PR with the same type in its title and no `Closes` line. If a
chore turns out to need a decision or touches product behaviour, it is a task: create the issue and take a path
above. Updates to .NET or to packages the server ships with stay chores, but are compared as in **Benchmarks**.

## Benchmarks

Hot paths are ingest, indexes, delta propagation, snapshots, and outbound encoding and queueing.

1. Decide whether the change touches one. If not, write `Performance: not affected` in the PR body and stop
   here.
2. Find a benchmark in `src/LiveViewEngine.Core.Benchmarks` that runs the changed code with a workload that
   would show the difference. Check this in the code; a matching name is not evidence.
3. If there is none, add it as the first commit on the branch, before the change.
4. Commit the change, then compare it with its merge-base:

   ```bash
   scripts/bench.sh compare --filter '*.Modify10k_Unfiltered*' '*.Insert10k_SortedOnly*'
   ```

   Expect about 2 minutes per benchmark. Leave the computer idle and run nothing else meanwhile. `--base <ref>`
   compares with another commit.
5. Paste the output into the PR body; it starts with the `Performance:` line. A feature with no earlier version
   records its first numbers instead.
6. If the output reports a change, add a row per changed benchmark to
   [performance-log.md](../performance-log.md) in the same PR. Rerun a surprising result first. Inconclusive
   results stay in the PR.

Benchmarks run only on the user's machines, never in CI. Each computer has a label (`desktop`, `xps15`), set once
with `git config --global viewengine.benchMachine <label>`. If it is missing, ask the user which computer this
is. On `xps15`, rerun a time that is inconclusive or close to the threshold on `desktop` before logging it.
Compare percentages between machines, never milliseconds.

Never run benchmarks or load tests on a laptop that is on battery. Check right before each run:

```bash
powershell.exe -NoProfile -Command "Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus"
```

- `Online`: go ahead.
- `Offline`: don't run them. Tell the user and carry on with work that needs no measurements.
- Anything else, or the command fails: ask the user whether the laptop is plugged in, and wait for the answer.

`scripts/bench.sh` makes this check itself. Pass it `--on-mains` only after the user has confirmed.

## Keeping the board true

| Event | Board | Issue and docs |
|---|---|---|
| New task, bug or idea found mid-work | `scripts/board.sh add <n>` → **Todo** | `gh issue create` with a category (`bug`/`enhancement`), a state (`needs-triage` unless fully specified) and an `area:*` label |
| One task waits on another | `scripts/board.sh block <n> <blocker>` | |
| Work starts | `scripts/board.sh start <n>` → **In Progress** | |
| Session ends with the task unfinished | stays **In Progress** | Hand-off comment: what is done, what is next, open questions, branch name |
| PR opened | **In Review** for every issue the PR closes, set by the `gh pr create` hook | `Closes #<n>` in the PR body; in the same PR, set the review's Status cell to `Done (#<PR>)` and the intent's Status to `Done` |
| Review asks for changes | stays **In Review** while you push fixes to the same PR | |
| PR merged | **Done** via `scripts/board.sh sync` | GitHub closes the issue from `Closes #<n>` |
| PR closed unmerged | `scripts/board.sh status <n> "In Progress"`, or `Todo` and unassign if the work is abandoned | Comment why on the issue |
| Dropped | **Done** | Add `wontfix` and close with the reason; a review finding gets `Won't fix (<reason>)` |

End every session with `scripts/board.sh sync`: it moves closed issues to **Done** and adds any open issue
missing from the board.
