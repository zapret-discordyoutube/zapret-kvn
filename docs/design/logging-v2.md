# Journal v2: measure, do not just narrate (2026-11-29)

Owner decisions 2026-11-29: «improve the logs and add more so it's clear what's lagging and where»; «in stable we will disable detailed logs to reduce the load»; «Dev will have detailed logs»; «redoing the logs from scratch is correct».

## Two modes
- **Detailed** (Dev builds by default; setting «Подробный журнал» `Settings.DetailedLog`, default `UpdateSettings.Channel == "dev"`): every operation of `detailMs` or more is one line with its time; connection stages carry the time since the attempt began; the start has a timeline; the watchdog reports stalls from 120 ms; the minute summary adds per-core CPU.
- **Quiet** (stable by default): nothing for an ordinary operation. An operation that took `slowMs` (250 ms by default, more for known slow ones) is one WARN line; the watchdog reports stalls from 700 ms; the minute summary (CPU, threads, GC, window answers, the cost of the Clash poll and of drawing) is always written: it is one block a minute.

## Pieces
- `Kvn.Domain.Tracing`: `Begin` (thread-bound, shows up in the stall report), `Timed` (for blocks with `await`: time only), `Detail`, `Mark`/`Ready` (start timeline), `Doing(threadId)` (what a thread has open, read by the watchdog). A span costs a stopwatch read and two field writes, no lock, no allocation; the sink is only called for a line that is written.
- `Kvn.Core.UiWatchdog`: a thread posts a tiny callback to the window queue (4/s detailed, 1/s quiet); when the callback does not run in time it samples the window thread's open operations every 50 ms and writes ONE line when the window answers again.
- Sink -> `MainVM`: lines from any thread go to the file queue and a bounded queue the window drains four times a second into the Logs page.
- Spans on: every view-model post (`Guarded`), every `Cmd` (the lambda's source text names it), start phases, connection stages, core teardown, readiness waits, ping probes, subscription fetch/merge/save, the package scan.
- Minute summary (`MainWindow.StartPerfLog`): `perf` lines: connection-list poll cost (`ProcessTrafficMonitor.TakeSummary`), scene drawing cost (`ConnectionScene.TakeFrameSummary`), GC, memory, threads, handles, watchdog numbers, per-core CPU (detailed), per-thread CPU, process CPU.

## Why
The owner's GPU PC showed 22-31 % of a core connected on Dev 19 although the animation drew almost nothing, and no number said where it went. With these lines the next journal names the cost: the Clash poll (three parses of a possibly huge list every 2 s), drawing, GC, or a thread of ours.
