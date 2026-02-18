#!/usr/bin/env python3
"""Analyze ALL.TXT FT8 log for WM8Q patterns."""
import re
from collections import Counter, defaultdict

MY_CALL = "WM8Q"
MY_GRID = "DN61"

# Counters
total_lines = 0
wm8q_lines = 0
tx_count = 0
rx_count = 0
other_format = 0

band_tx = Counter()
band_rx = Counter()
hour_tx = Counter()
hour_rx = Counter()
callsigns_worked_tx = Counter()  # stations WM8Q called
callsigns_heard_rx = Counter()   # stations that called WM8Q
cq_calls = 0
tx_message_types = Counter()  # last field of TX messages
rx_snr = []  # SNR values for RX lines with WM8Q
tx_dates = set()
rx_dates = set()
grids_received = Counter()  # grid squares from stations calling WM8Q
complete_qsos = []  # track QSO sequences

# For QSO tracking
current_qso = {}

# All unique dates
all_dates = set()

# Message patterns in RX directed at WM8Q
rx_msg_types = Counter()

# Count lines by year
year_counts = Counter()

print("Reading ALL.TXT...")
with open("/home/john/ft8_insights/ALL.TXT", "r", errors="replace") as f:
    for line in f:
        total_lines += 1
        line = line.strip()

        if MY_CALL not in line:
            continue

        wm8q_lines += 1
        parts = line.split()

        if len(parts) < 8:
            other_format += 1
            continue

        ts = parts[0]

        # Check for standard format: YYMMDD_HHMMSS freq Tx/Rx FT8 SNR dt freq_off msg...
        if '_' not in ts:
            other_format += 1
            continue

        try:
            date_part = ts.split('_')[0]
            time_part = ts.split('_')[1]
            hour = time_part[:2]

            # Extract year (2-digit)
            yy = date_part[:2]
            year_counts[yy] += 1
            all_dates.add(date_part)
        except:
            other_format += 1
            continue

        freq = parts[1]
        direction = parts[2]  # Tx or Rx

        if direction == "Tx":
            tx_count += 1
            band_tx[freq] += 1
            hour_tx[hour] += 1
            tx_dates.add(date_part)

            # Message starts at parts[7]
            msg = parts[7:]

            if len(msg) >= 1:
                # Check if CQ call
                if msg[0] == "CQ":
                    cq_calls += 1
                    tx_message_types["CQ"] += 1
                elif msg[0] == MY_CALL and len(msg) >= 2:
                    target = msg[1]
                    callsigns_worked_tx[target] += 1
                    if len(msg) >= 3:
                        last = msg[-1]
                        tx_message_types[last] += 1
                    else:
                        tx_message_types["(call only)"] += 1
                else:
                    tx_message_types["other:" + msg[0]] += 1

        elif direction == "Rx":
            rx_count += 1
            band_rx[freq] += 1
            hour_rx[hour] += 1
            rx_dates.add(date_part)

            try:
                snr = int(parts[4])
                rx_snr.append(snr)
            except:
                pass

            msg = parts[7:]

            if len(msg) >= 2:
                # CQ WM8Q DN61 - WM8Q calling CQ (heard by self)
                if msg[0] == "CQ" and (msg[1] == MY_CALL or (len(msg) > 2 and msg[2] == MY_CALL)):
                    rx_msg_types["CQ_self"] += 1
                # <call> WM8Q <response> - someone calling WM8Q
                elif len(msg) >= 2 and msg[1] == MY_CALL:
                    caller = msg[0]
                    callsigns_heard_rx[caller] += 1
                    if len(msg) >= 3:
                        response = msg[2]
                        rx_msg_types[response] += 1
                        # Collect grids
                        if re.match(r'^[A-Z]{2}\d{2}$', response):
                            grids_received[response] += 1
                    else:
                        rx_msg_types["(call only)"] += 1
                # WM8Q <call> <response> - WM8Q calling someone (heard by self on RX)
                elif msg[0] == MY_CALL:
                    rx_msg_types["self_tx_echo"] += 1
                else:
                    rx_msg_types["other"] += 1
            else:
                rx_msg_types["short"] += 1
        else:
            # "Transmitting" or other format
            other_format += 1

# Print results
print(f"\n{'='*60}")
print(f"FT8 LOG ANALYSIS FOR {MY_CALL}")
print(f"{'='*60}")

print(f"\n--- OVERVIEW ---")
print(f"Total lines in file: {total_lines:,}")
print(f"Lines mentioning {MY_CALL}: {wm8q_lines:,}")
print(f"  TX lines: {tx_count:,}")
print(f"  RX lines: {rx_count:,}")
print(f"  Other format: {other_format:,}")

sorted_dates = sorted(all_dates)
if sorted_dates:
    print(f"\nDate range: {sorted_dates[0]} to {sorted_dates[-1]}")
    print(f"Total unique dates active: {len(all_dates)}")
    print(f"  TX dates: {len(tx_dates)}")
    print(f"  RX dates: {len(rx_dates)}")

print(f"\n--- ACTIVITY BY YEAR ---")
for yy in sorted(year_counts.keys()):
    yr = "20" + yy if int(yy) < 50 else "19" + yy
    print(f"  {yr}: {year_counts[yy]:,} lines")

print(f"\n--- BAND USAGE (TX) ---")
for freq, count in band_tx.most_common(15):
    print(f"  {freq} MHz: {count:,} TX")

print(f"\n--- BAND USAGE (RX, heard others mentioning {MY_CALL}) ---")
for freq, count in band_rx.most_common(15):
    print(f"  {freq} MHz: {count:,} RX")

print(f"\n--- HOUR OF DAY (UTC) - TX ---")
for h in sorted(hour_tx.keys()):
    bar = '#' * (hour_tx[h] // 200)
    print(f"  {h}:00 UTC: {hour_tx[h]:>6,}  {bar}")

print(f"\n--- TX MESSAGE TYPES ---")
print(f"  CQ calls: {cq_calls:,}")
print(f"  Top message endings:")
for msg, count in tx_message_types.most_common(20):
    print(f"    {msg}: {count:,}")

print(f"\n--- CONTACTS ---")
print(f"  Unique callsigns {MY_CALL} transmitted to: {len(callsigns_worked_tx)}")
print(f"  Unique callsigns that called {MY_CALL} (RX): {len(callsigns_heard_rx)}")

print(f"\n  Top 25 stations {MY_CALL} called (TX):")
for call, count in callsigns_worked_tx.most_common(25):
    print(f"    {call}: {count}")

print(f"\n  Top 25 stations that called {MY_CALL} (RX):")
for call, count in callsigns_heard_rx.most_common(25):
    print(f"    {call}: {count}")

print(f"\n--- RX MESSAGE TYPES (directed at {MY_CALL}) ---")
for msg, count in rx_msg_types.most_common(20):
    print(f"  {msg}: {count:,}")

print(f"\n--- GRID SQUARES RECEIVED ---")
print(f"  Unique grids: {len(grids_received)}")
print(f"  Top 25 grids:")
for grid, count in grids_received.most_common(25):
    print(f"    {grid}: {count}")

if rx_snr:
    print(f"\n--- SIGNAL REPORTS (SNR on RX lines) ---")
    print(f"  Count: {len(rx_snr):,}")
    print(f"  Min SNR: {min(rx_snr)} dB")
    print(f"  Max SNR: {max(rx_snr)} dB")
    print(f"  Avg SNR: {sum(rx_snr)/len(rx_snr):.1f} dB")

    # SNR distribution
    snr_buckets = Counter()
    for s in rx_snr:
        bucket = (s // 5) * 5
        snr_buckets[bucket] += 1
    print(f"  SNR distribution:")
    for bucket in sorted(snr_buckets.keys()):
        bar = '#' * (snr_buckets[bucket] // 100)
        print(f"    {bucket:>4} to {bucket+4:>4} dB: {snr_buckets[bucket]:>6,}  {bar}")

# Estimate completed QSOs (73 or RR73 sent)
seventy_three_tx = tx_message_types.get("73", 0) + tx_message_types.get("RR73", 0) + tx_message_types.get("RRR", 0)
print(f"\n--- QSO COMPLETION ESTIMATE ---")
print(f"  73/RR73/RRR messages sent (TX): {seventy_three_tx:,}")
print(f"  (This approximates the number of completed QSOs)")
