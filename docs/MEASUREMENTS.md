# Measurements: new C# app against the shipped Python app (2026-11-28)

Owner decision 2026-11-28: measure only when the whole application is written. Same machine (win10 VM, elevated), clean data for both apps, `tools/win10_startup_bench.ps1`, five launches per app, two passes each (Python, C#, Python, C#). Python = the shipped stable v0.8.140 portable build (PyInstaller); C# = the published Dev 2 portable build (`app\ZapretKVN.exe` started directly).

| | Python v0.8.140 | New C# (Dev 2) |
|---|---|---|
| First visible main window (median of 5, both passes) | 787 ms and 720 ms | 511 ms and 497 ms |
| Range of the ten launches | 711 to 820 ms | 421 to 531 ms |
| Memory after 10 s idle (whole process tree) | 179 to 180 MB | 155 to 163 MB |
| Processes | 3 | 1 |
| CPU time in the first 10 s | 1.3 to 1.5 s | 0.8 to 1.5 s (median 0.9 and 1.2) |
| Files / size on disk | 788 files / 423 MB | 673 files / 482 MB |

What this is and is not:
- "Window" is the first top-level window of the process tree with a title, polled every 25 ms from `Start-Process`. It measures when a user sees the app, not when every page is ready.
- Idle app, no subscription, no connection. The C# app is about 35% faster to the window and about 13% lighter in memory with one process instead of three; it is 14% larger on disk because it ships a full .NET runtime and a native WinUI stack (the update by files makes that cost a one-time download).
- NOT measured: connect time and throughput through a tunnel against the Python app. Both apps drive the same native cores with the same kind of config, so the difference there is expected to be small and is dominated by the server and the network; a fair comparison needs the same server imported into both apps and is left as open work.
- The CPU figure of the C# app varies between passes (0.9 and 1.2 s median): ReadyToRun code is compiled on first use, so a launch right after another is not identical.
