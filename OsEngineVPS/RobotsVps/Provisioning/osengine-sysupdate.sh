#!/bin/bash
# osengine-sysupdate — updates of the VPS itself (Ubuntu packages, kernel) under working OsEngine terminals.
# The OsEngine build is NOT its job: that is osengine-update.sh / osengine-release.
# Installed as /usr/local/sbin/osengine-sysupdate by OsEngineVPS ("Deploy / repair server", "Update build", "System updates...").
#
# Usage (root):
#   osengine-sysupdate install        installs this file and the two protections below; restarts nothing
#   osengine-sysupdate check          refreshes the package lists and shows what is waiting; changes no package
#   osengine-sysupdate apply          installs the waiting packages; the terminals keep running, nothing is rebooted
#   osengine-sysupdate reboot [--now] planned reboot: starts in the first minutes of a 15-min candle (--now: at once)
#   osengine-sysupdate status         progress / result of the last apply or reboot
# apply and reboot run as a systemd unit of their own, so a lost SSH connection does not interrupt them.
#
# Protections written by "install":
#   1. needrestart (called by apt and by the nightly unattended-upgrades) never restarts the terminals or docker;
#   2. boot queue: after ANY boot of the server the terminals start one by one, not all at once. All of them use one IP;
#      starting together they exceed the Binance request limit and get the IP banned (it happened on 2026-12-13).
#
# Docker packages (docker, containerd, runc), if the server has them, are held back during "apply" and only reported:
# their update restarts the containers.
#
# Progress lines start with "STEP", "OK", "SKIP", "WARN" or "FAIL"; "check" ends with one "STATE key=value ..." line
# read by the client.

set -u
export DEBIAN_FRONTEND=noninteractive LC_ALL=C NEEDRESTART_SUSPEND=1

SELF=/usr/local/sbin/osengine-sysupdate
CONF=/etc/osengine/sysupdate.conf
STATE_DIR="${SYSUPDATE_STATE_DIR:-/var/lib/osengine-sysupdate}"
BACKUPS=/var/backups/osengine-sysupdate
RUN_DIR=/run/osengine-sysupdate
UNIT=sysupdate-run
VERIFY_UNIT=sysupdate-verify
LOG="$STATE_DIR/last.log"
PENDING="$STATE_DIR/reboot.pending"

# defaults; any of them may be changed in /etc/osengine/sysupdate.conf
BOOT_ORDER="osengine"          # these start first, in this order; terminals not listed start after them
BOOT_GAP_SEC=80              # pause between the starts of two terminals
BOOT_WINDOW_MIN=30           # the queue works only this long after a boot; later starts are immediate
BOOT_WEIGHT_MAX=600          # do not start the next terminal while the IP has used more of the Binance limit (2400 per minute)
BOOT_WEIGHT_WAIT_SEC=240     # ... but wait for that no longer than this
BAR_MIN=15                   # candle of the robots, minutes
MIN_FREE_MB=2048
VERIFY_WAIT_MIN=25
# shellcheck disable=SC1090
[ -f "$CONF" ] && . "$CONF"

fail() { echo "FAIL $*"; exit 1; }
need_root() { [ "$(id -u)" = "0" ] || fail "must run as root"; }

# "service|port|keyfile" of every terminal, in the start order
terminals() {
    local f svc ex port key i n
    for f in /etc/systemd/system/osengine*.service; do
        [ -f "$f" ] || continue
        svc=$(basename "$f" .service)
        ex=$(grep '^ExecStart=' "$f")
        port=$(sed -n 's/.*--mcp-port \([0-9]*\).*/\1/p' <<< "$ex")
        key=$(sed -n 's/.*--mcp-key-file \([^ ]*\).*/\1/p' <<< "$ex")
        [ -n "$port" ] || continue
        i=99; n=0
        for s in $BOOT_ORDER; do n=$((n + 1)); [ "$s" = "$svc" ] && i=$n; done
        printf '%02d|%s|%s|%s\n' "$i" "$svc" "$port" "$key"
    done | sort | cut -d'|' -f2-
}

# What a terminal says about itself, over its local MCP API (read-only tools):
# "<answers 0|1> <connectors in Connect> <connectors> <robot/exchange mismatches> <open positions>"; "-" = could not read
terminal_state() {
    python3 -I - "$1" "$2" <<'PY'
import json, sys, urllib.request, urllib.error
port, keyfile = sys.argv[1], sys.argv[2]
url = "http://127.0.0.1:%s/api/v1/mcp" % port
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
try:
    key = open(keyfile).read().strip()
except OSError:
    key = ""

def call(tool, args=None):
    body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": tool, "arguments": args or {}}}).encode()
    request = urllib.request.Request(url, body, {"Content-Type": "application/json", "X-Api-Key": key})
    answer = json.load(opener.open(request, timeout=20))
    result = answer.get("result") or {}
    content = result.get("Content") or result.get("content") or []
    if result.get("IsError") or result.get("isError") or not content:
        raise ValueError("tool error")
    return json.loads(content[0].get("Text") or content[0].get("text") or "null")

def rows(data, name):
    return data if isinstance(data, list) else (data or {}).get(name) or []

answers, connected, total, mismatches, positions = 0, "-", "-", "-", "-"
try:
    servers = rows(call("server_management_get_list"), "servers")
    answers, total = 1, len(servers)
    connected = sum(1 for s in servers if s.get("status") == "Connect")
    mismatches = 0
    for s in servers:
        if s.get("status") != "Connect":
            continue
        data = call("compare_positions_get", {"server_type": s.get("type") or s.get("server_type"), "number": s.get("number") or 0})
        for p in rows(data, "portfolios"):
            mismatches += sum(1 for x in p.get("securities") or [] if not x.get("is_ignored") and x.get("status") not in (None, "", "Normal"))
except urllib.error.HTTPError:
    answers = 1
    mismatches = "-"
except Exception:
    if answers:
        mismatches = "-"
if answers:
    try:
        positions = len(rows(call("bot_journal_get_open_positions", {"limit": 500}), "positions"))
    except Exception:
        pass
print(answers, connected, total, mismatches, positions)
PY
}

# one line per terminal: service|systemd state|main pid|answers|connected|connectors|mismatches|open positions
snapshot() {
    local svc port key state
    while IFS='|' read -r svc port key; do
        state=$(systemctl show "$svc" -p ActiveState --value)
        if [ "$state" = "active" ]; then
            # shellcheck disable=SC2046
            set -- $(terminal_state "$port" "$key" < /dev/null)
        else
            set -- 0 - - - -
        fi
        echo "$svc|$state|$(systemctl show "$svc" -p MainPID --value)|${1:-0}|${2:--}|${3:--}|${4:--}|${5:--}"
    done < <(terminals)
}

# ports from 32768 up are given out at random at every start (containerd and others) and say nothing
listening() { ss -H -tln | awk '{n = split($4, a, ":"); if (a[n] < 32768) print $4}' | sort -u; }
failed_units() { systemctl list-units --failed --plain --no-legend | awk '{print $1}' | sort; }
is_docker_package() { [[ "$1" =~ ^(docker|containerd|runc|moby)([.-]|$) ]]; }

simulate() { apt-get -s -o Debug::NoLocking=1 --with-new-pkgs upgrade 2>&1; }

# packages waiting for an update: "name old new security|updates"
waiting() {
    simulate | sed -n 's/^Inst \([^ ]*\) \(\[\([^]]*\)\] \)\?(\([^ ]*\) \(.*\)$/\1|\3|\4|\5/p' | while IFS='|' read -r name old new origin; do
        case "$origin" in *-security*) kind=security ;; *) kind=updates ;; esac
        echo "$name ${old:-new} $new $kind"
    done
}

# terminals that still use a library file replaced on the disk (an update they get only by a restart)
stale_terminals() {
    local svc pid
    while IFS='|' read -r svc _ _; do
        pid=$(systemctl show "$svc" -p MainPID --value)
        [ "${pid:-0}" != "0" ] && grep -qE '/lib/.*\.so[^ ]* \(deleted\)' "/proc/$pid/maps" 2>/dev/null && echo "$svc"
    done < <(terminals)
}

reboot_required() { [ -f /run/reboot-required ] || [ -f /var/run/reboot-required ]; }
newest_kernel() { find /boot -maxdepth 1 -name 'vmlinuz-*' -printf '%f\n' 2>/dev/null | sed 's/^vmlinuz-//' | sort -V | tail -1; }

queue_installed() {
    local svc
    [ -x "$SELF" ] || return 1
    while IFS='|' read -r svc _ _; do
        [ -f "/etc/systemd/system/$svc.service.d/50-boot-queue.conf" ] || return 1
    done < <(terminals)
}

# ---------------------------------------------------------------- install

cmd_install() {
    need_root
    local svc changed="" conf folder
    if [ "$(readlink -f "$0")" != "$SELF" ]; then
        install -m 755 -o root -g root "$0" "$SELF.new" && mv "$SELF.new" "$SELF" || fail "install $SELF"
    fi
    install -d -m 755 /etc/osengine
    install -d -m 700 "$STATE_DIR"
    if [ ! -f "$CONF" ]; then
        {
            echo "# settings of osengine-sysupdate (shell syntax); the full list of names is at the top of $SELF"
            echo "# order in which the terminals start after a boot of the server"
            echo "BOOT_ORDER=\"$BOOT_ORDER\""
            echo "BOOT_GAP_SEC=$BOOT_GAP_SEC"
        } > "$CONF"
    fi

    # "-": a failure of the queue never prevents the start of a terminal; "+": runs as root
    while IFS='|' read -r svc _ _; do
        folder="/etc/systemd/system/$svc.service.d"
        conf="$folder/50-boot-queue.conf"
        mkdir -p "$folder"
        printf '# written by osengine-sysupdate: after a boot the terminals start one by one\n[Service]\nExecStartPre=-+%s boot-queue %s\nTimeoutStartSec=1800\n' "$SELF" "$svc" > "$conf.new"
        if cmp -s "$conf.new" "$conf"; then rm -f "$conf.new"; else mv "$conf.new" "$conf"; changed="$changed $svc"; fi
    done < <(terminals)

    cat > "/etc/systemd/system/$VERIFY_UNIT.service" <<UNITFILE
# written by osengine-sysupdate: checks the server and the terminals after a planned reboot
[Unit]
Description=Check of the terminals after a planned reboot
After=network-online.target
Wants=network-online.target
ConditionPathExists=$PENDING

[Service]
Type=oneshot
ExecStart=$SELF verify
TimeoutStartSec=3600
[Install]
WantedBy=multi-user.target
UNITFILE
    systemctl daemon-reload
    systemctl enable "$VERIFY_UNIT.service" >/dev/null 2>&1

    if [ -d /etc/needrestart ]; then
        mkdir -p /etc/needrestart/conf.d
        # shellcheck disable=SC2016
        printf '# written by osengine-sysupdate: an update of a library must not restart trading terminals or containers\n$nrconf{override_rc}{qr(^osengine)} = 0;\n$nrconf{override_rc}{qr(^(docker|containerd))} = 0;\n1;\n' \
            > /etc/needrestart/conf.d/osengine.conf
    fi
    echo "OK system update tool installed${changed:+; boot queue set for:$changed}"
}

# ---------------------------------------------------------------- boot queue (ExecStartPre of every terminal)

uptime_sec() { cut -d. -f1 /proc/uptime; }

cmd_boot_queue() {
    local svc="${1:-}" position=0 n=0 s last deadline code weight
    [ "$(uptime_sec)" -lt $((BOOT_WINDOW_MIN * 60)) ] || exit 0
    for s in $BOOT_ORDER; do n=$((n + 1)); [ "$s" = "$svc" ] && position=$n; done
    [ "$position" = 0 ] && position=$((n + 1))

    mkdir -p "$RUN_DIR"
    sleep "$position"            # enter the queue in the order of BOOT_ORDER
    exec 9> "$RUN_DIR/queue.lock"
    flock -w 1500 9 || { echo "boot queue: waited too long, starting"; exit 0; }

    last=$(cat "$RUN_DIR/queue.last" 2>/dev/null || true)
    if [ -n "$last" ]; then
        while [ "$(uptime_sec)" -lt $((last + BOOT_GAP_SEC)) ]; do sleep 1; done
    fi

    # Binance tells how much of the limit this IP has used in the current minute; 418 / 429 = banned / limit exceeded
    deadline=$(( $(uptime_sec) + BOOT_WEIGHT_WAIT_SEC ))
    while :; do
        read -r code weight < <(curl -s -m 8 -o /dev/null -D - https://fapi.binance.com/fapi/v1/ping 2>/dev/null | tr -d '\r' \
            | awk 'toupper($1) ~ /^HTTP\// {c=$2} tolower($1)=="x-mbx-used-weight-1m:" {w=$2} END {print c+0, w+0}')
        [ "${code:-0}" = "200" ] && [ "${weight:-0}" -le "$BOOT_WEIGHT_MAX" ] && break
        # no answer at all or a country block: not a reason to hold the terminals
        [ "${code:-0}" != "200" ] && [ "${code:-0}" != "418" ] && [ "${code:-0}" != "429" ] && break
        [ "$(uptime_sec)" -ge "$deadline" ] && { echo "boot queue: Binance limit still busy (HTTP $code, weight $weight), starting anyway"; break; }
        sleep 5
    done
    uptime_sec > "$RUN_DIR/queue.last"
    echo "boot queue: $svc starts at $(uptime_sec) s after the boot (Binance HTTP ${code:-0}, weight ${weight:-0})"
}

# ---------------------------------------------------------------- check

cmd_check() {
    need_root
    . /etc/os-release
    local list total security docker eol days stale reboot=no kernel newest queue=no svc state count name old new kind off=""

    echo "STEP refreshing the package lists"
    if apt-get update -qq -o DPkg::Lock::Timeout=120 >/dev/null 2> "$STATE_DIR/update.err" && ! grep -qE '^(W|E):' "$STATE_DIR/update.err"; then
        echo "OK package lists are fresh"
    else
        sed 's/^/WARN /' "$STATE_DIR/update.err" | head -5
        echo "WARN the package lists were not refreshed — the list below may be incomplete"
    fi

    kernel=$(uname -r); newest=$(newest_kernel)
    echo "OK $PRETTY_NAME, kernel $kernel, up $(($(uptime_sec) / 86400)) days, $(df -h --output=avail / | tail -1 | tr -d ' ') free disk"
    eol=$(awk -F, -v v="${VERSION_ID:-}" 'index($1, v) == 1 {print ($7 != "" ? $7 : $6)}' /usr/share/distro-info/ubuntu.csv 2>/dev/null | head -1)
    if [ -n "$eol" ]; then
        days=$(( ($(date -d "$eol" +%s) - $(date +%s)) / 86400 ))
        if [ "$days" -lt 0 ]; then echo "WARN free security updates of $VERSION_ID ended on $eol"
        elif [ "$days" -lt 240 ]; then echo "WARN free security updates of $VERSION_ID end on $eol ($days days left)"; fi
    fi

    list=$(waiting)
    total=0; security=0; docker=0
    while read -r name old new kind; do
        [ -n "$name" ] || continue
        if is_docker_package "$name"; then
            docker=$((docker + 1))
            echo "WARN $name $old -> $new is a Docker package: not installed by this tool (it restarts the containers)"
            continue
        fi
        total=$((total + 1)); [ "$kind" = security ] && security=$((security + 1))
        echo "  $name $old -> $new$([ "$kind" = security ] && echo '  [security]')"
    done <<< "$list"
    echo "OK waiting: $total packages, $security of them security updates"

    if reboot_required; then
        reboot=yes
        echo "WARN the server waits for a reboot since $(date -u -r /run/reboot-required '+%d.%m.%Y %H:%M' 2>/dev/null) UTC$([ "$kernel" != "$newest" ] && echo ": kernel $kernel works, $newest is installed")"
    fi
    stale=$(stale_terminals | tr '\n' ' ')
    [ -n "$stale" ] && echo "WARN these terminals still use old versions of updated libraries until they are restarted: $stale"

    count=0
    while IFS='|' read -r svc _ _; do
        count=$((count + 1))
        state=$(systemctl is-active "$svc")
        if [ "$state" != "active" ] && systemctl is-enabled --quiet "$svc" 2>/dev/null; then
            off="$off$svc,"
            echo "WARN $svc is stopped now but its autostart is on: a reboot will start it"
        fi
    done < <(terminals)
    if queue_installed; then queue=yes; else echo "WARN the boot queue is not installed: after a reboot all $count terminals would start at once"; fi
    systemctl is-active --quiet unattended-upgrades && echo "OK nightly security updates of Ubuntu are on" || echo "WARN nightly security updates of Ubuntu (unattended-upgrades) are off"
    [ -n "$(dpkg --audit 2>/dev/null)" ] && echo "WARN some packages are half-installed: see dpkg --audit"
    [ -f "$STATE_DIR/result" ] && echo "OK last action: $(cat "$STATE_DIR/result")"

    echo "STATE updates=$total security=$security docker=$docker reboot=$reboot kernel=$kernel newest=${newest:-?} terminals=$count startsafterreboot=${off:--} queue=$queue os=${VERSION_ID:-?} eol=${eol:-?}"
    echo "DONE"
}

# ---------------------------------------------------------------- running in the background

# a oneshot unit is "activating" while it works, so "systemctl is-active" is not enough
running() { [[ "$(systemctl show "$1" -p ActiveState --value)" =~ ^(active|activating|deactivating)$ ]]; }

# Starts "<self> <command>" as its own unit and shows its log until it ends.
launch() {
    need_root
    [ -x "$SELF" ] || fail "not installed: run 'osengine-sysupdate install' first"
    running "$UNIT" && fail "another update is running: osengine-sysupdate status"
    running "$VERIFY_UNIT" && fail "the check after the last reboot is still running: osengine-sysupdate status"
    install -d -m 700 "$STATE_DIR"
    : > "$LOG"; rm -f "$STATE_DIR/exit"
    systemd-run --quiet --collect --unit="$UNIT" --property=Nice=15 --property=IOSchedulingClass=idle \
        --property=CPUWeight=10 "$SELF" run-logged "$@" || fail "systemd-run"
    follow
}

follow() {
    local pid
    pid=$(systemctl show "$UNIT" -p MainPID --value)
    if [ "${pid:-0}" != "0" ]; then tail -n +1 --pid="$pid" -f "$LOG" 2>/dev/null; else cat "$LOG"; fi
    [ -f "$STATE_DIR/exit" ] || { echo "WARN no result yet: osengine-sysupdate status"; return 1; }
    return "$(cat "$STATE_DIR/exit")"
}

cmd_run_logged() {
    local code
    ( "cmd_do_$1" "${2:-}" ) >> "$LOG" 2>&1
    code=$?
    # a started reboot has no result yet: "verify" writes it after the boot
    if [ "$1" = reboot ] && [ "$code" = 0 ]; then echo "$(date -u '+%d.%m.%Y %H:%M') UTC, reboot: started" > "$STATE_DIR/result"; exit 0; fi
    echo "$(date -u '+%d.%m.%Y %H:%M') UTC, $1: $([ $code = 0 ] && echo "done" || echo "FAILED — $(grep '^FAIL' "$LOG" | tail -1 | cut -c6-)")" > "$STATE_DIR/result"
    echo "$code" > "$STATE_DIR/exit"
    exit "$code"
}

cmd_status() {
    if running "$UNIT" || running "$VERIFY_UNIT"; then echo "RUNNING"; fi
    cat "$LOG" 2>/dev/null
    [ -f "$STATE_DIR/result" ] && echo "RESULT $(cat "$STATE_DIR/result")"
    return 0
}

preflight() {
    local free
    [ -z "$(dpkg --audit 2>&1)" ] || fail "some packages are half-installed (dpkg --audit) — repair them by hand first"
    free=$(df -m --output=avail / | tail -1 | tr -d ' ')
    [ "$free" -ge "$MIN_FREE_MB" ] || fail "only $free MB of free disk, at least $MIN_FREE_MB MB is needed"
    if mountpoint -q /boot; then
        free=$(df -m --output=avail /boot | tail -1 | tr -d ' ')
        [ "$free" -ge 200 ] || fail "only $free MB free on /boot — remove old kernels first (apt-get autoremove)"
    fi
}

# ---------------------------------------------------------------- apply

HELD=""
unhold() { [ -n "$HELD" ] && apt-mark unhold $HELD >/dev/null; HELD=""; }

cmd_do_apply() {
    local plan before after name old new kind count=0 folder ports_before failed_before bad=0 svc state pid answers rest line

    echo "STEP 1/5 checking"
    preflight
    apt-get update -qq -o DPkg::Lock::Timeout=600 > "$STATE_DIR/update.err" 2>&1 || { sed 's/^/WARN /' "$STATE_DIR/update.err" | head -5; fail "the package lists cannot be refreshed"; }
    trap unhold EXIT
    while read -r name old new kind; do
        [ -n "$name" ] || continue
        is_docker_package "$name" && HELD="$HELD $name"
    done < <(waiting)
    if [ -n "$HELD" ]; then
        # shellcheck disable=SC2086
        apt-mark hold $HELD >/dev/null || fail "hold$HELD"
        echo "SKIP Docker packages stay as they are:$HELD"
    fi
    plan=$(simulate) || { tail -5 <<< "$plan" | sed 's/^/WARN /'; fail "apt cannot build a plan"; }
    if grep -q '^Remv ' <<< "$plan"; then grep '^Remv ' <<< "$plan" | sed 's/^/WARN /'; fail "the update wants to remove packages — nothing was changed"; fi
    count=$(grep -c '^Inst ' <<< "$plan")
    if [ "$count" = 0 ]; then echo "OK nothing to install"; echo "DONE"; return 0; fi
    echo "OK $count packages to install, none is removed"

    echo "STEP 2/5 remembering the present state"
    folder="$BACKUPS/$(date -u +%Y%m%dT%H%M%SZ)"
    install -d -m 700 "$BACKUPS" "$folder"
    # shellcheck disable=SC2016
    dpkg-query -W -f '${Package} ${Version}\n' > "$folder/packages.txt"
    tar czf "$folder/etc.tgz" -C / etc 2>/dev/null || [ $? = 1 ] || fail "backup of /etc"
    ls -dt "$BACKUPS"/*/ | tail -n +6 | xargs -r rm -rf
    before=$(snapshot); ports_before=$(listening); failed_before=$(failed_units)
    echo "$before" > "$folder/terminals.txt"
    echo "OK versions of all packages and /etc saved in $folder"

    echo "STEP 3/5 downloading"
    apt-get -y -qq -o DPkg::Lock::Timeout=600 --with-new-pkgs -d upgrade >/dev/null 2> "$STATE_DIR/apt.err" || { tail -5 "$STATE_DIR/apt.err" | sed 's/^/WARN /'; fail "download — nothing was changed"; }
    echo "OK downloaded"

    echo "STEP 4/5 installing (the terminals keep running)"
    if apt-get -y -o DPkg::Lock::Timeout=600 -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold --with-new-pkgs upgrade > "$folder/apt.log" 2>&1; then
        echo "OK $count packages installed, full log: $folder/apt.log"
    else
        tail -8 "$folder/apt.log" | sed 's/^/WARN /'
        echo "WARN apt ended with an error, trying to finish the installation"
        if dpkg --configure -a --force-confdef --force-confold >> "$folder/apt.log" 2>&1 && apt-get -y -f --no-remove install >> "$folder/apt.log" 2>&1; then
            echo "OK the installation is complete"
        else
            bad=1; echo "WARN packages are left half-installed, see $folder/apt.log"
        fi
    fi
    apt-get clean

    echo "STEP 5/5 checking the server and the terminals"
    after=$(snapshot)
    while IFS='|' read -r svc state pid rest; do
        [ -n "$svc" ] || continue
        line=$(grep "^$svc|" <<< "$after")
        if [ "$state" = active ] && [ "$(cut -d'|' -f2 <<< "$line")" != active ]; then
            echo "WARN $svc stopped during the update — starting it"
            systemctl start "$svc"; bad=1
        elif [ "$pid" != "$(cut -d'|' -f3 <<< "$line")" ]; then
            echo "WARN $svc was restarted during the update"; bad=1
        elif [ "$state" = active ]; then
            answers=$(cut -d'|' -f4 <<< "$line")
            if [ "$answers" = 1 ] || [ "$(cut -d'|' -f1 <<< "$rest")" != 1 ]; then echo "OK $svc works without a restart"
            else echo "WARN $svc does not answer over MCP"; bad=1; fi
        fi
    done <<< "$before"
    compare_server "$ports_before" "$failed_before" || bad=1
    reboot_required && echo "WARN a reboot is needed to finish: kernel $(uname -r) works, $(newest_kernel) is installed"
    [ "$bad" = 0 ] || fail "the update is installed, but something needs attention — see the WARN lines"
    echo "DONE"
}

# listening ports, failed services, firewall and SSH: the same as before?
compare_server() {
    local gone new bad=0
    gone=$(comm -23 <(echo "$1") <(listening))
    new=$(comm -13 <(echo "$2") <(failed_units))
    [ -n "$gone" ] && { echo "WARN not listening any more: $(tr '\n' ' ' <<< "$gone")"; bad=1; }
    [ -n "$new" ] && { echo "WARN failed services: $(tr '\n' ' ' <<< "$new")"; bad=1; }
    sshd -t 2>/dev/null || { echo "WARN the SSH server configuration has an error (sshd -t) — do not reboot"; bad=1; }
    if command -v ufw >/dev/null; then ufw status | grep -q 'Status: active' || { echo "WARN the firewall (ufw) is not active"; bad=1; }; fi
    [ "$bad" = 0 ] && echo "OK ports, services, firewall and SSH are as before"
    return "$bad"
}

# ---------------------------------------------------------------- reboot

cmd_do_reboot() {
    local kernel second wait before services count
    echo "STEP 1/3 checking that the server will boot and the terminals will come back"
    preflight
    queue_installed || fail "the boot queue is not installed: run 'osengine-sysupdate install'"
    sshd -t 2>/dev/null || fail "the SSH server configuration has an error (sshd -t): after a reboot the server would be unreachable"
    systemctl is-enabled --quiet ssh 2>/dev/null || systemctl is-enabled --quiet ssh.socket 2>/dev/null || fail "autostart of the SSH server is off"
    kernel=$(newest_kernel)
    if [ -n "$kernel" ]; then
        [ -s "/boot/initrd.img-$kernel" ] || fail "kernel $kernel has no initrd — run update-initramfs -c -k $kernel"
        [ ! -f /boot/grub/grub.cfg ] || grep -q "vmlinuz-$kernel" /boot/grub/grub.cfg || fail "kernel $kernel is not in the boot menu — run update-grub"
    fi
    before=$(snapshot)
    count=$(grep -c '|active|' <<< "$before")
    while IFS='|' read -r svc state _; do
        [ "$state" = active ] || continue
        systemctl is-enabled --quiet "$svc" || fail "$svc works, but its autostart is off: it would not come back after the reboot"
    done <<< "$before"
    echo "OK kernel $kernel is ready, $count terminals work and will come back"

    if [ "${1:-}" != "--now" ] && [ "$count" -gt 0 ]; then
        # candles close at multiples of BAR_MIN; robots act within the first minute after that (shift up to 45 s)
        second=$(( $(date +%s) % (BAR_MIN * 60) ))
        if [ "$second" -lt 75 ]; then wait=$((75 - second)); elif [ "$second" -le 180 ]; then wait=0; else wait=$((BAR_MIN * 60 - second + 75)); fi
        if [ "$wait" -gt 0 ]; then
            echo "STEP 2/3 waiting $((wait / 60)) min $((wait % 60)) s for the beginning of a candle"
            sleep "$wait"
        fi
    fi

    before=$(snapshot)
    {
        echo "kernel=$(uname -r)"
        echo "bootid=$(cat /proc/sys/kernel/random/boot_id)"
        echo "started=$(date +%s)"
        while IFS= read -r line; do echo "terminal=$line"; done <<< "$before"
        while IFS= read -r line; do echo "port=$line"; done < <(listening)
        while IFS= read -r line; do [ -n "$line" ] && echo "failed=$line"; done < <(failed_units)
    } > "$PENDING"

    echo "STEP 3/3 stopping the terminals"
    services=$(grep '|active|' <<< "$before" | cut -d'|' -f1 | tr '\n' ' ')
    # shellcheck disable=SC2086
    [ -z "$services" ] || systemctl stop $services || echo "WARN not every terminal stopped cleanly"
    echo "OK stopped, the server reboots now; the terminals start one by one, $BOOT_GAP_SEC s apart"
    sync
    systemctl reboot || { rm -f "$PENDING"; [ -z "$services" ] || systemctl start $services; fail "systemctl reboot"; }
}

# after the boot (sysupdate-verify.service)
cmd_verify() {
    local bad=0 deadline left svc state _pid answers connected total mism positions now line ports failed started
    [ -f "$PENDING" ] || exit 0
    if grep -q "^bootid=$(cat /proc/sys/kernel/random/boot_id)$" "$PENDING"; then exit 0; fi
    exec >> "$LOG" 2>&1
    started=$(sed -n 's/^started=//p' "$PENDING")
    echo "OK the server is back after $(( $(date +%s) - started )) s, kernel $(sed -n 's/^kernel=//p' "$PENDING") -> $(uname -r)"
    [ "$(uname -r)" = "$(newest_kernel)" ] || echo "WARN the newest installed kernel is $(newest_kernel), the server booted another one"

    deadline=$(( $(uptime_sec) + VERIFY_WAIT_MIN * 60 ))
    left=$(sed -n 's/^terminal=//p' "$PENDING" | grep '|active|')
    while [ -n "$left" ]; do
        now=""
        while IFS='|' read -r svc state _pid answers connected total mism positions; do
            [ -n "$svc" ] || continue
            line=$(terminals | grep "^$svc|")
            # shellcheck disable=SC2046
            set -- $(terminal_state "$(cut -d'|' -f2 <<< "$line")" "$(cut -d'|' -f3 <<< "$line")" < /dev/null)
            # ready: answers, as many connectors are connected as before, no new robot/exchange mismatches
            if [ "${1:-0}" = 1 ] && { [ "$connected" = - ] || { [ "${2:--}" != - ] && [ "$2" -ge "$connected" ]; }; } \
                && { [ "$mism" = - ] || { [ "${4:--}" != - ] && [ "$4" -le "$mism" ]; }; }; then
                echo "OK $svc: works since $(systemctl show "$svc" -p ActiveEnterTimestamp --value | cut -d' ' -f3) UTC, connectors $2 (before: $connected), open positions $5 (before: $positions), mismatches $4"
            else
                now="$now$svc|$state|$_pid|$answers|$connected|$total|$mism|$positions"$'\n'
                [ "$(uptime_sec)" -lt "$deadline" ] || echo "WARN $svc: $(systemctl is-active "$svc"), answers ${1:-0}, connectors ${2:--} (before: $connected), mismatches ${4:--} (before: $mism)"
            fi
        done <<< "$left"
        left="${now%$'\n'}"
        [ "$(uptime_sec)" -lt "$deadline" ] || break
        [ -z "$left" ] || sleep 10
    done
    [ -z "$left" ] || bad=1

    ports=$(sed -n 's/^port=//p' "$PENDING"); failed=$(sed -n 's/^failed=//p' "$PENDING")
    compare_server "$ports" "$failed" || bad=1
    rm -f "$PENDING"
    if [ "$bad" = 0 ]; then echo "DONE"; else echo "FAIL the server is back, but something needs attention — see the WARN lines"; fi
    echo "$(date -u '+%d.%m.%Y %H:%M') UTC, reboot: $([ $bad = 0 ] && echo "done" || echo 'FAILED — see osengine-sysupdate status')" > "$STATE_DIR/result"
    echo "$bad" > "$STATE_DIR/exit"
}

case "${1:-}" in
    install) cmd_install ;;
    check) install -d -m 700 "$STATE_DIR"; cmd_check ;;
    apply) launch apply ;;
    reboot) launch reboot "${2:-}" ;;
    status) cmd_status ;;
    boot-queue) cmd_boot_queue "${2:-}" ;;
    run-logged) cmd_run_logged "${2:-}" "${3:-}" ;;
    verify) cmd_verify ;;
    *) sed -n '2,13p' "$0" | sed 's/^# \?//'; exit 2 ;;
esac
