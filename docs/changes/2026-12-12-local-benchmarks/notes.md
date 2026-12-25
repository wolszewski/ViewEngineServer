# Same-commit noise measurements

Commit `003bb0d` measured against itself, so every difference is noise.

- **Machine:** `desktop` (Ryzen 9 7950X3D, Windows 11, .NET SDK 11.0.100, projects target `net10.0`), Balanced
  power plan. The machine was in light use during the runs.
- **Modes:** `free` = 15 iterations, 5 warm-ups; `pin` = the same with `--affinity 65535` (logical processors
  0-15); `short` = `--job short`.
- **Order:** free, pin, short, repeated three times on 2026-12-25.

Mean time in ms:

| Benchmark | Mode | Run 1 | Run 2 | Run 3 | Spread (max/min) |
|---|---|---|---|---|---|
| `Insert10k_SortedOnly_10Subscribers` | free | 33.10 | 30.70 | 33.19 | 8.1% |
| | pin | 29.34 | 34.50 | 29.20 | 18.2% |
| | short | 44.67 | 35.42 | 30.17 | 48.0% |
| `Modify10k_SortField_SortedOnly_10Subscribers` | free | 34.16 | 35.06 | 34.35 | 2.6% |
| | pin | 31.86 | 36.22 | 31.87 | 13.7% |
| | short | 35.45 | 35.12 | 30.96 | 14.5% |
| `Modify10k_Unfiltered_10Subscribers` | free | 18.53 | 18.59 | 18.41 | 1.0% |
| | pin | 16.03 | 17.86 | 16.01 | 11.5% |
| | short | 18.68 | 18.35 | 16.26 | 14.9% |

Allocated bytes per operation differed by at most 0.02% in every mode.

Wall time for the three benchmarks together: free 49-74 s, pin 48-65 s, short 29-36 s.

**Reading.** The second pinned run was slower on all three benchmarks, while two of the three had a standard
deviation close to the other pinned runs. A run can therefore look stable and still be shifted as a whole,
which its own error estimate does not show. The cause is unknown. This is why the design repeats and alternates
whole runs instead of adding iterations to one.
