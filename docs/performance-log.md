# Performance log

Changes in performance that `scripts/bench.sh` detected, one row per changed benchmark, newest first. Each row is
added in the pull request that causes it; the rules are under **Benchmarks** in
[agents/workflow.md](agents/workflow.md#benchmarks).

- *Time* and *Allocated* are the change against the pull request's baseline. A dash means no change.
- *Why* says what caused the change. For a regression, it also says why it was accepted.
- Compare percentages between machines, never absolute times.

| Date | PR | Machine | Benchmark | Time | Allocated | Why |
|---|---|---|---|---|---|---|
