#!/usr/bin/env python3
"""Explore QSO patterns to inform ML model design."""
import re
from collections import Counter, defaultdict

MY_CALL = "WM8Q"

# Standard FT8 QSO flow:
# Caller: CQ WM8Q DN61
# Responder: WM8Q K9AVT DM62     (grid = signal report equivalent)
# Caller: K9AVT WM8Q +15          (signal report)
# Responder: WM8Q K9AVT R+15      (roger + signal report)
# Caller: K9AVT WM8Q RR73/RRR     (roger roger 73)
# Responder: WM8Q K9AVT 73        (goodbye)

# What we need to understand:
# 1. What are the distinct message types/states in a QSO?
# 2. What is the state transition graph?
# 3. What features influence success?

msg_patterns = Counter()  # classify each message
qso_sessions = []  # list of (call, [messages]) for WM8Q QSOs
current_partner = None
current_msgs = []

# Track full waterfall context around WM8Q activity
waterfall_context = []  # recent non-WM8Q messages

# QSO outcome tracking
qso_outcomes = Counter()

# Time between messages
response_times = []

# Band conditions: SNR distribution per band per hour
band_hour_snr = defaultdict(list)

# Parse a message into its "type"
def classify_msg(parts):
    """Classify the FT8 message type from message fields."""
    if not parts:
        return "EMPTY"
    if parts[0] == "CQ":
        return "CQ"
    if len(parts) >= 3:
        last = parts[-1]
        if last == "73":
            return "73"
        if last in ("RR73", "RRR"):
            return "RR73"
        if last.startswith("R+") or last.startswith("R-"):
            return "R_REPORT"
        if re.match(r'^[+-]?\d+$', last):
            return "REPORT"
        if re.match(r'^[A-R]{2}\d{2}$', last):
            return "GRID"
    if len(parts) == 2:
        return "CALL_ONLY"
    return "OTHER"

def parse_timestamp(ts):
    """Parse YYMMDD_HHMMSS to seconds-of-day."""
    if '_' not in ts:
        return None
    time_part = ts.split('_')[1]
    try:
        h = int(time_part[0:2])
        m = int(time_part[2:4])
        s = int(time_part[4:6])
        return h * 3600 + m * 60 + s
    except:
        return None

# Track QSO state machine transitions
transitions = Counter()  # (from_type, to_type) pairs within a QSO
prev_type = None
prev_ts = None
prev_partner = None

# Also track: for each QSO attempt, did it complete?
# A QSO starts with CQ (if we're calling) or GRID (if we're responding)
# and completes if 73/RR73 is exchanged

qso_tracker = {}  # partner -> {msgs: [], started: ts, band: freq}
completed_qsos = []
failed_qsos = []

print("Parsing ALL.TXT for QSO patterns...")
line_count = 0
with open("/home/john/ft8_insights/ALL.TXT", "r", errors="replace") as f:
    for line in f:
        line = line.strip()
        line_count += 1

        parts = line.split()
        if len(parts) < 8:
            continue

        ts = parts[0]
        if '_' not in ts:
            continue

        freq = parts[1]
        direction = parts[2]

        if direction not in ("Tx", "Rx"):
            continue

        try:
            snr = int(parts[4])
        except:
            continue

        msg = parts[7:]

        # Track band/hour SNR for ALL messages (propagation context)
        date_part = ts.split('_')[0]
        time_part = ts.split('_')[1]
        hour = time_part[:2]
        band_hour_snr[(freq, hour)].append(snr)

        # Only deep-analyze WM8Q messages
        if MY_CALL not in line:
            continue

        msg_type = classify_msg(msg)
        msg_patterns[msg_type] += 1

        # Determine the partner callsign
        partner = None
        if direction == "Tx":
            # WM8Q is transmitting: WM8Q <partner> <msg>
            if len(msg) >= 2 and msg[0] == MY_CALL:
                partner = msg[1]
            elif msg[0] == "CQ":
                partner = "CQ"
        elif direction == "Rx":
            # Someone calling WM8Q: <partner> WM8Q <msg>
            if len(msg) >= 2 and msg[1] == MY_CALL and msg[0] != "CQ":
                partner = msg[0]
            elif msg[0] == "CQ" and MY_CALL in msg:
                partner = "CQ_SELF"
            elif msg[0] == MY_CALL:
                # Echo of own TX
                if len(msg) >= 2:
                    partner = msg[1]
                continue  # skip self-echoes for QSO tracking

        if partner and partner not in ("CQ", "CQ_SELF"):
            # Track QSO state
            if partner not in qso_tracker:
                qso_tracker[partner] = {
                    "msgs": [],
                    "started_ts": ts,
                    "band": freq,
                    "snrs": []
                }

            qso_tracker[partner]["msgs"].append({
                "ts": ts,
                "dir": direction,
                "type": msg_type,
                "snr": snr,
                "msg": msg
            })
            qso_tracker[partner]["snrs"].append(snr)

            # Check for completion
            if msg_type in ("73", "RR73") and direction == "Tx":
                completed_qsos.append(qso_tracker.pop(partner))
            elif msg_type in ("73", "RR73") and direction == "Rx":
                completed_qsos.append(qso_tracker.pop(partner))

        # Track state transitions
        if partner and partner == prev_partner and prev_type:
            transitions[(prev_type, msg_type)] += 1

        prev_type = msg_type
        prev_partner = partner

# Remaining uncompleted QSOs
for partner, data in qso_tracker.items():
    if len(data["msgs"]) >= 2:  # At least an exchange happened
        failed_qsos.append(data)

print(f"\nProcessed {line_count:,} lines")

print(f"\n{'='*60}")
print("QSO PATTERN ANALYSIS")
print(f"{'='*60}")

print(f"\n--- MESSAGE TYPE DISTRIBUTION (WM8Q lines) ---")
for mtype, count in msg_patterns.most_common():
    print(f"  {mtype:15s}: {count:,}")

print(f"\n--- STATE TRANSITIONS ---")
for (from_t, to_t), count in transitions.most_common(30):
    print(f"  {from_t:15s} -> {to_t:15s}: {count:,}")

print(f"\n--- QSO OUTCOMES ---")
print(f"  Completed QSOs: {len(completed_qsos)}")
print(f"  Failed/Abandoned QSOs (2+ messages): {len(failed_qsos)}")

# Analyze completed QSO lengths
if completed_qsos:
    lengths = [len(q["msgs"]) for q in completed_qsos]
    print(f"\n  Completed QSO message counts:")
    print(f"    Min: {min(lengths)}, Max: {max(lengths)}, Avg: {sum(lengths)/len(lengths):.1f}")
    len_dist = Counter(lengths)
    for l in sorted(len_dist.keys()):
        print(f"    {l} messages: {len_dist[l]}")

# Analyze what happened in failed QSOs
if failed_qsos:
    fail_last_type = Counter()
    for q in failed_qsos:
        last_msg = q["msgs"][-1]
        fail_last_type[last_msg["type"]] += 1
    print(f"\n  Failed QSO last message type:")
    for mtype, count in fail_last_type.most_common():
        print(f"    {mtype}: {count}")

# SNR analysis for completed vs failed
if completed_qsos and failed_qsos:
    comp_snrs = [snr for q in completed_qsos for snr in q["snrs"]]
    fail_snrs = [snr for q in failed_qsos for snr in q["snrs"]]
    print(f"\n  Avg SNR in completed QSOs: {sum(comp_snrs)/len(comp_snrs):.1f} dB")
    print(f"  Avg SNR in failed QSOs: {sum(fail_snrs)/len(fail_snrs):.1f} dB")

# Band success rates
band_completed = Counter()
band_failed = Counter()
for q in completed_qsos:
    band_completed[q["band"]] += 1
for q in failed_qsos:
    band_failed[q["band"]] += 1

print(f"\n--- BAND SUCCESS RATES ---")
all_bands = set(list(band_completed.keys()) + list(band_failed.keys()))
for band in sorted(all_bands):
    c = band_completed[band]
    f = band_failed[band]
    total = c + f
    rate = c / total * 100 if total > 0 else 0
    print(f"  {band} MHz: {c}/{total} ({rate:.1f}%)")

# Sample a few complete QSO sequences
print(f"\n--- SAMPLE COMPLETED QSOs ---")
for q in completed_qsos[:5]:
    print(f"\n  Band: {q['band']} MHz, Started: {q['started_ts']}")
    for m in q["msgs"]:
        print(f"    {m['ts']} {m['dir']:2s} SNR={m['snr']:>3d} {m['type']:12s} {' '.join(m['msg'])}")

print(f"\n--- SAMPLE FAILED QSOs ---")
for q in failed_qsos[:5]:
    print(f"\n  Band: {q['band']} MHz, Started: {q['started_ts']}")
    for m in q["msgs"]:
        print(f"    {m['ts']} {m['dir']:2s} SNR={m['snr']:>3d} {m['type']:12s} {' '.join(m['msg'])}")

# Waterfall density analysis - how many stations active per time slot
print(f"\n--- PROPAGATION CONTEXT ---")
print(f"  Band/hour SNR samples (top 10 by count):")
band_hour_counts = {k: len(v) for k, v in band_hour_snr.items()}
sorted_bh = sorted(band_hour_counts.items(), key=lambda x: -x[1])[:20]
for (band, hour), count in sorted_bh:
    snrs = band_hour_snr[(band, hour)]
    avg_snr = sum(snrs) / len(snrs)
    print(f"    {band} MHz @ {hour}:00 UTC: {count:>8,} msgs, avg SNR={avg_snr:.1f}")
