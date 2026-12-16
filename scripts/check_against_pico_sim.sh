#!/usr/bin/env bash
# Runs the tag access operations of this client against the Pico reader's LLRP simulator and checks the answers.
#
#   LLRP_SIM_SERVER=/path/to/llrp_sim_server scripts/check_against_pico_sim.sh
#
# Build the simulator from the Pico repository:
#   cmake -S firmware_v2 -B /tmp/llrp_h -G Ninja && cmake --build /tmp/llrp_h --target llrp_sim_server
#   (the binary is then /tmp/llrp_h/tools/llrp/llrp_sim_server)
#
# It starts the simulator and the service itself and stops only those two processes (by pid) when it ends.
# No password is ever printed. Nothing here talks to a real reader.
set -u
cd "$(dirname "$0")/.."

SIM="${LLRP_SIM_SERVER:-}"
if [[ -z "$SIM" || ! -x "$SIM" ]]; then
    echo "Set LLRP_SIM_SERVER to the llrp_sim_server binary (see the top of this script)." >&2
    exit 2
fi

WORK="$(mktemp -d)"
SIM_PID=""
SVC_PID=""
NOTIF_PID=""
cleanup() {
    [[ -n "$NOTIF_PID" ]] && kill "$NOTIF_PID" 2>/dev/null
    [[ -n "$SIM_PID" ]] && kill "$SIM_PID" 2>/dev/null
    [[ -n "$SVC_PID" ]] && kill "$SVC_PID" 2>/dev/null
    rm -rf "$WORK"
}
trap cleanup EXIT

FAILED=0
PASSED=0
check() { # name, python expression over the parsed JSON `j`, json text
    if python3 -B -I -c 'import json,sys; j=json.loads(sys.argv[2]); sys.exit(0 if eval(sys.argv[1]) else 1)' "$2" "$3" 2>/dev/null; then
        PASSED=$((PASSED + 1)); echo "ok   $1"
    else
        FAILED=$((FAILED + 1)); echo "FAIL $1: $3"
    fi
}

dotnet build LlrpClient.sln -v q >"$WORK/build.log" 2>&1 || { cat "$WORK/build.log"; exit 1; }

PORT="$(python3 -B -I -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')"
BASE="http://127.0.0.1:$PORT"
ASPNETCORE_URLS="$BASE" dotnet src/Rfid.Service/bin/Debug/net9.0/Rfid.Service.dll >"$WORK/service.log" 2>&1 &
SVC_PID=$!
for _ in $(seq 1 50); do curl -fs "$BASE/health" >/dev/null 2>&1 && break; sleep 0.2; done
curl -fs "$BASE/health" >/dev/null || { echo "The service did not start:"; cat "$WORK/service.log"; exit 1; }

EPC="A1A1A1A1A1A1A1A1A1A1A1A1"
post() { # reader id, path, body -> prints "<status> <body>"
    curl -s -o "$WORK/body" -w '%{http_code}' -X POST "$BASE/api/readers/$1$2" -H 'Content-Type: application/json' -d "$3"
    echo " $(cat "$WORK/body")"
}
split_status() { STATUS="${1%% *}"; BODY="${1#* }"; }

start_sim() { # reader id, extra simulator arguments...
    local id="$1"; shift
    [[ -n "$SIM_PID" ]] && { kill "$SIM_PID" 2>/dev/null; wait "$SIM_PID" 2>/dev/null; }
    : >"$WORK/sim.out"
    # The simulator's standard input takes lines such as "gpi 3 1"; we keep the write end open as descriptor 7.
    rm -f "$WORK/sim.in"; mkfifo "$WORK/sim.in"; exec 7<>"$WORK/sim.in"
    "$SIM" --port 0 --access --tag-rate 50 --quiet "$@" >"$WORK/sim.out" 2>/dev/null <"$WORK/sim.in" &
    SIM_PID=$!
    local sim_port=""
    for _ in $(seq 1 50); do
        sim_port="$(sed -n 's/^LISTENING //p' "$WORK/sim.out")"
        [[ -n "$sim_port" ]] && break
        sleep 0.1
    done
    [[ -n "$sim_port" ]] || { echo "The simulator did not start."; exit 1; }
    split_status "$(post "$id" /connect "{\"host\":\"127.0.0.1\",\"port\":$sim_port}")"
    [[ "$STATUS" == 200 ]] || { echo "connect: $STATUS $BODY"; exit 1; }
    split_status "$(post "$id" /inventory/start "$INV_BODY")"
    [[ "$STATUS" == 200 ]] || { echo "inventory/start: $STATUS $BODY"; exit 1; }
}

access() { # reader id, accessSpecId, operations json, extra request members
    post "$1" /access "{\"accessSpecId\":$2,\"epc\":\"$EPC\",\"antennaId\":1,\"roSpecId\":1001,$4\"operations\":$3}"
}

INV_BODY='{"roSpecId":1001,"antennaIds":[1]}'
READ='{"kind":"read","opSpecId":1,"bank":"tid","wordPointer":0,"wordCount":2}'
WRITE='{"kind":"write","opSpecId":2,"bank":"user","wordPointer":0,"dataHex":"CAFEBEEF","accessPassword":"00000000"}'
LOCK='{"kind":"lock","opSpecId":3,"locks":[{"field":"user","privilege":"unlock"}],"accessPassword":"00000000"}'
KILL='{"kind":"kill","opSpecId":4,"killPassword":"11111111"}'
CONFIRM='"confirm":true,"confirmKill":true,"confirmEpc":"'"$EPC"'",'

echo "-- every operation succeeds"
start_sim rd1
split_status "$(access rd1 11 "[$READ]" '')"
check "read needs no confirmation, answers the TID words" '(lambda r: r["results"][0]["dataHex"]=="11001101" and r["results"][0]["codeName"]=="success")(j)' "$BODY"
[[ "$STATUS" == 200 ]] || { FAILED=$((FAILED+1)); echo "FAIL read status $STATUS"; }
split_status "$(access rd1 12 "[$WRITE]" '')"
check "write without confirm is refused with 403 and says why" 'j["error"]=="confirmation_required"' "$BODY"
[[ "$STATUS" == 403 ]] || { FAILED=$((FAILED+1)); echo "FAIL unconfirmed write status $STATUS"; }
split_status "$(access rd1 13 "[$KILL]" '"confirm":true,')"
check "kill with confirm but without confirmKill is refused" 'j["error"]=="confirmation_required"' "$BODY"
[[ "$STATUS" == 403 ]] || { FAILED=$((FAILED+1)); echo "FAIL unconfirmed kill status $STATUS"; }
split_status "$(access rd1 14 "[$READ,$WRITE,$LOCK]" '"confirm":true,')"
check "read, write and lock in one AccessSpec: three successes in order" '[r["kind"] for r in j["results"]]==["read","write","lock"] and all(r["code"]==0 for r in j["results"]) and j["results"][1]["words"]==2' "$BODY"
split_status "$(access rd1 15 "[$KILL]" "$CONFIRM")"
check "confirmed kill succeeds" 'j["results"][0]["kind"]=="kill" and j["results"][0]["code"]==0' "$BODY"
split_status "$(access rd1 16 '[{"kind":"read","opSpecId":1,"bank":"tid","wordPointer":0,"wordCount":2,"accessPassword":"DEADBEE"}]' '')"
check "a bad password is a 400 that does not repeat it" '"DEADBEE" not in json.dumps(j)' "$BODY"
[[ "$STATUS" == 400 ]] || { FAILED=$((FAILED+1)); echo "FAIL bad password status $STATUS"; }
split_status "$(post rd1 /tid/read '{"accessSpecId":17,"epc":"'"$EPC"'","antennaId":1,"roSpecId":1001,"opSpecId":1,"wordPointer":0,"wordCount":2}')"
check "the old /tid/read still works" 'j["tid"]=="11001101"' "$BODY"

echo "-- the second operation fails with code 3, the rest do not run"
start_sim rd2 --access-fail-op 2 --access-fail-code 3
split_status "$(access rd2 21 "[$READ,$WRITE,$LOCK]" '"confirm":true,')"
check "read ok, write reports code 3, the lock is not reported" '[r["code"] for r in j["results"]][:2]==[0,3] and len(j["results"])==2 and j["results"][1]["codeName"]=="insufficient power"' "$BODY"

echo "-- the reader refuses a kill when the AccessSpec is added"
start_sim rd3 --access-forbid 8
split_status "$(access rd3 31 "[$KILL]" "$CONFIRM")"
[[ "$STATUS" == 502 ]] && { PASSED=$((PASSED+1)); echo "ok   a refused kill is a 502 with the reader's reason, not a timeout"; } || { FAILED=$((FAILED+1)); echo "FAIL refused kill: $STATUS $BODY"; }
split_status "$(access rd3 32 "[$READ]" '')"
check "the session still works after the refusal" 'j["results"][0]["code"]==0' "$BODY"

echo "-- inputs and outputs (--gpio)"
start_sim rd4 --gpio
get() { curl -s -o "$WORK/body" -w '%{http_code}' "$BASE/api/readers/$1$2"; echo " $(cat "$WORK/body")"; }
split_status "$(get rd4 /gpio)"
check "four inputs low and four outputs off at the start" 'len(j["inputs"])==4 and all(i["state"]=="low" for i in j["inputs"]) and len(j["outputs"])==4 and not any(o["on"] for o in j["outputs"])' "$BODY"
split_status "$(post rd4 /events '{"gpi":true,"rospec":true,"aispec":true}')"
[[ "$STATUS" == 204 ]] && { PASSED=$((PASSED+1)); echo "ok   the reader events can be switched on"; } || { FAILED=$((FAILED+1)); echo "FAIL events: $STATUS $BODY"; }
curl -sN "$BASE/api/readers/rd4/notifications" >"$WORK/notifications" 2>/dev/null &
NOTIF_PID=$!
sleep 0.5
echo "gpi 3 1" >&7
sleep 0.7
split_status "$(get rd4 /gpio)"
check "input 3 is high after 'gpi 3 1'" '[i["state"] for i in j["inputs"]]==["low","low","high","low"]' "$BODY"
if python3 -B -I -c 'import json,sys
for line in open(sys.argv[1]):
    e=json.loads(line).get("events") or []
    if any(x["kind"]=="gpi" and x["port"]==3 and x["high"] for x in e): sys.exit(0)
sys.exit(1)' "$WORK/notifications"; then PASSED=$((PASSED+1)); echo "ok   the notification stream carries the decoded GPI event"; else FAILED=$((FAILED+1)); echo "FAIL no GPI event in the notifications"; fi
split_status "$(post rd4 /gpo/2 '{"on":true}')"
[[ "$STATUS" == 403 ]] && { PASSED=$((PASSED+1)); echo "ok   switching an output without confirm is refused"; } || { FAILED=$((FAILED+1)); echo "FAIL unconfirmed output: $STATUS $BODY"; }
split_status "$(post rd4 /gpo/2 '{"on":true,"confirm":true}')"
check "output 2 is on after a confirmed write" '[o["on"] for o in j["outputs"]]==[False,True,False,False]' "$BODY"
split_status "$(post rd4 /gpo/5 '{"on":true,"confirm":true}')"
[[ "$STATUS" == 400 ]] && { PASSED=$((PASSED+1)); echo "ok   an output the reader does not have is a 400"; } || { FAILED=$((FAILED+1)); echo "FAIL output 5: $STATUS $BODY"; }

sample_tags() { # seconds -> number of tag lines the stream gave in that time
    curl -sN --max-time "$1" "$BASE/api/readers/$2/tags" 2>/dev/null | grep -c '"epc"'
}

echo "-- an inventory that starts on an input"
INV_BODY='{"roSpecId":1001,"antennaIds":[1],"gpiStart":{"port":2,"high":true}}'
start_sim rd5 --gpio
N="$(sample_tags 1.2 rd5)"
[[ "$N" -eq 0 ]] && { PASSED=$((PASSED+1)); echo "ok   no tags before the input goes high"; } || { FAILED=$((FAILED+1)); echo "FAIL $N tags before the edge"; }
echo "gpi 2 1" >&7
sleep 0.4
N="$(sample_tags 1.2 rd5)"
[[ "$N" -gt 0 ]] && { PASSED=$((PASSED+1)); echo "ok   tags arrive after 'gpi 2 1'"; } || { FAILED=$((FAILED+1)); echo "FAIL no tags after the edge"; }
echo "gpi 2 0" >&7; sleep 0.2; echo "gpi 2 1" >&7; sleep 0.3
N="$(sample_tags 1.2 rd5)"
[[ "$N" -gt 0 ]] && { PASSED=$((PASSED+1)); echo "ok   the inventory keeps running when the input toggles (no stop trigger)"; } || { FAILED=$((FAILED+1)); echo "FAIL the inventory stopped"; }

echo "-- press and hold: start on the rising edge, stop on the falling edge"
INV_BODY='{"roSpecId":1001,"antennaIds":[1],"gpiStart":{"port":3,"high":true},"gpiStop":{"port":3,"high":false}}'
start_sim rd6 --gpio
echo "gpi 3 1" >&7
sleep 0.5
N="$(sample_tags 1.2 rd6)"
[[ "$N" -gt 0 ]] && { PASSED=$((PASSED+1)); echo "ok   reads while the input is held high"; } || { FAILED=$((FAILED+1)); echo "FAIL no tags while held"; }
echo "gpi 3 0" >&7
sleep 0.6
sample_tags 0.8 rd6 >/dev/null   # drain what was buffered
N="$(sample_tags 1.2 rd6)"
[[ "$N" -eq 0 ]] && { PASSED=$((PASSED+1)); echo "ok   no tags after the input is released"; } || { FAILED=$((FAILED+1)); echo "FAIL $N tags after release"; }
echo "gpi 3 1" >&7
sleep 0.5
N="$(sample_tags 1.2 rd6)"
[[ "$N" -gt 0 ]] && { PASSED=$((PASSED+1)); echo "ok   and it starts again on the next press"; } || { FAILED=$((FAILED+1)); echo "FAIL did not restart"; }
INV_BODY='{"roSpecId":1001,"antennaIds":[1]}'
start_sim rd7 --gpio
split_status "$(post rd7 /inventory/start '{"roSpecId":1002,"antennaIds":[1],"gpiStart":{"port":9,"high":true}}')"
[[ "$STATUS" == 400 && "$BODY" == *"no input 9"* ]] && { PASSED=$((PASSED+1)); echo "ok   an input the reader does not have is a 400"; } || { FAILED=$((FAILED+1)); echo "FAIL input 9: $STATUS $BODY"; }
echo
if [[ "$FAILED" -eq 0 ]]; then
    echo "all checks passed ($PASSED)"
else
    echo "$FAILED check(s) failed, $PASSED passed"
    exit 1
fi
