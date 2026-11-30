#!/bin/bash
# Drives the isolated trial instance (unix socket) with the query shapes ReleaseWatcher.BuildQuery builds.
# Output: one block per request: the request line, then the real reply. Nothing here touches production.
S=/tmp/kvn-trial/wait.sock
OUT=/tmp/kvn-trial/captures.txt
: > "$OUT"
ask() { # ip, label, query
  local reply
  reply=$(curl -s --max-time 100 --unix-socket "$S" -H "X-Real-IP: $1" -w ' [http %{http_code}]' "http://x/api/zapret/kvn/wait?$3")
  printf '### %s\nGET /api/zapret/kvn/wait?%s  (client %s)\n%s\n\n' "$2" "$3" "$1" "$reply" >> "$OUT"
}

# Held connections (stay open ~75 s): they are what the site counts as "online".
for spec in \
  "198.51.100.1|dev known 0.9.0.34 window|channel=dev&known=0.9.0.34&hold=75&act=window&run=1&scr=5p" \
  "198.51.100.2|dev known 0.9.0.33 tray|channel=dev&known=0.9.0.33&hold=75&act=tray&run=0&scr=2f" \
  "198.51.100.3|stable known 0.9.0.34 (new app)|channel=stable&known=0.9.0.34&hold=75&act=tray&run=1" \
  "198.51.100.4|stable known 0.8.144 (old app)|channel=stable&known=0.8.144&hold=75&act=tray&run=1&scr=5p" \
  "198.51.100.5|dev busy|channel=dev&known=0.9.0.34&hold=75&busy=1&act=fullscreen&run=1&scr=1b"; do
  IFS='|' read -r ip label q <<< "$spec"
  ask "$ip" "HELD $label" "$q" &
done
sleep 2

# Probes and reports (hold=0), shapes from ReleaseWatcher / UpdateReports.
ask 198.51.100.11 "dev probe" "channel=dev&known=0.9.0.34&hold=0&act=window&run=1&scr=5p"
ask 198.51.100.12 "stable probe, new app version" "channel=stable&known=0.9.0.34&hold=0&act=tray&run=0"
ask 198.51.100.13 "dev success report (via files, 5 MiB)" "channel=dev&known=0.9.0.34&hold=0&prev=0.9.0.33&took=41&via=files&dl=5120"
ask 198.51.100.14 "dev success report (via files, 400 KiB)" "channel=dev&known=0.9.0.34&hold=0&prev=0.9.0.33&took=12&via=files&dl=400"
ask 198.51.100.15 "dev failure report (swap)" "channel=dev&known=0.9.0.33&hold=0&fail=0.9.0.34&why=swap"
ask 198.51.100.16 "stable success report, new app" "channel=stable&known=0.9.0.34&hold=0&prev=0.9.0.33&took=30&via=files&dl=2048"
ask 198.51.100.17 "same report again from the same client (must not double count)" "channel=dev&known=0.9.0.34&hold=0&prev=0.9.0.33&took=41&via=files&dl=5120"
ask 198.51.100.18 "old app stable, behind (known 0.8.143)" "channel=stable&known=0.8.143&hold=0"
ask 198.51.100.19 "dev with a ticket" "channel=dev&known=0.9.0.34&hold=0&ticket=1796000000&run=1"
ask 198.51.100.20 "bad known" "channel=dev&known=0.9.0.34-dev&hold=0"
wait
echo done
