# ARC Pulse2 RF Protocol Observations & Hypotheses

Captured with `SDRDSP` (`decode --live`) on a Raspberry Pi 4 (`jtagpi`) with an Elonics E4000 RTL-SDR at 433.925 MHz (off-center at 433.675 MHz, 1.6 MS/s, 5× decimated to 320 kS/s / 8 sps).

Sources:
- Closed-loop Si4463 TX test (`/tmp/si4463_clean.cu8`, 6/6 decoded)
- Handheld remote capture (`/tmp/remote.cu8`, 12/12 decoded)
- Staggered 18-blind command run (`/tmp/rf_correlate.jsonl`, 166 bursts, 163/166 decoded)
- Isolated move + move-back verification (`/tmp/rf_verify.jsonl`, 217 bursts)
- Idle 1-hour survey (`/home/sean/survey_1h/survey.jsonl`, **1,345 bursts / 1,267 decoded in 3600.1 s, 246 MB, 0 overflows**)
- Single-blind `aiopulse2` command exercise on `8D9` (`/tmp/cmd_test.jsonl`, **59/59 decoded**: `move_down`, `move_stop`, `move_up`, `move_to(25)`, `move_to(0)`)
- Rollease Acmeda ARC RS485 protocol instructions (pages 8–17, supplied by user)

---

## 1. Confirmed / Directly Observed Facts

### Physical & Link Layer
- **Carrier:** 433.925 MHz, **2-GFSK**, ~20 kHz peak deviation, **40 kbps**.
- **On-air sync word:** `2D D4 2D D4` (seen on 535/620 bursts in the idle survey, 151/166 in the command run, and 12/12 on the handheld remote).
  - Note: the Si4463 hub SPI capture wrote `SYNC_BITS = B4 2B B4 2B`; `bit_reverse(0xB4) = 0x2D` and `bit_reverse(0x2B) = 0xD4`, confirming LSB-first byte ordering relative to MSB-first slicing.
- **Preamble lengths:**
  - Short: ~64 bits (8 bytes of `AA`).
  - Long wake-up: ~4,865 bits (handheld remote) and ~5,312–5,313 bits (hub / repeater).
- **Packet length byte:** Field 1 is a 1-byte length field preceding the payload (`13`, `14`, `17`, `18`, `19`, `20`, `21`).
- **Si4463 TX power note (ISM03 breakout):** The hub capture's `PA_MODE=0x18, PA_BIAS_CLKDUTY=0xC0` produced no measurable TX output on the ISM03/Si4463; Si4463 defaults `PA_MODE=0x08, PA_BIAS_CLKDUTY=0x00` transmitted cleanly at `PA_PWR_LVL=0x04`.

### Frame Types (`payload[0..1]`)
| Header | Role | Length | Observed Structure |
|---|---|---:|---|
| `12 E1` / `15 E1` | Command / poll | 17–20 | `hdr[2]` + encrypted/nonce'd bytes + optional trailer (`05 01 20`, `05 02 08`, `05 04 02` on 17-byte frames; `00` / `00 00` on 19/20-byte frames) |
| `12 E2` | Motor status/telemetry (motor → hub) | 21 | `hdr[2]` + encrypted/nonce'd bytes + **3-byte telemetry trailer** (e.g. `00 1E B4`, `20 1D 9D`, `20 1C 7C`; `00 00 00` when idle) |
| `42 D1` / `45 D1` | Status (motor → controller) | 14 | `hdr[2]` + `src_addr[4]` + `dst_addr[4]` + `00 01 00` + `status_byte[1]` |
| `42 C1` / `45 C1` | ACK (controller → motor) | 13 | `hdr[2]` + `src_addr[4]` + `dst_addr[4]` + `00 01 00` |
| `12 C1` | Handheld remote command | 18 | Seen on remote button presses (`SYNC=2DD42DD4`) |

### Repeater Behavior
- **Original (hop 0):** `byte[0]` low nibble is **`2`** (`12 E1`, `42 D1`, `42 C1`).
- **Repeater (hop 1):** `byte[0]` low nibble is **`5`** (`15 E1`, `45 D1`, `45 C1`).
  - Locked CFO cluster: **`-3.2` to `-4.1 kHz`**.
  - Strongest RSSI at the SDR: **`-1.5` to `+0.6 dB`**.
  - Retransmits `12 E1` **~195–205 ms** later with the **exact same ciphertext** (often 3×: long `5313b` → short `65b` → long `5313b`).
  - Retransmits `42 D1` / `42 C1` **~20–27 ms** later.
- **Hub retries** of `12 E1` change bytes `2..13` on every transmit (suggesting a rolling nonce/counter or encryption), while the repeater echoes the exact bytes it received.

### Hub → 32-bit Controller Address Mappings
Each controller address in `42 D1` / `42 C1` / `45 D1` / `45 C1` frames maps **1:1 to a single Pulse v2 hub** (verified across all 19 nodes in `~/survey/manifest.json`, 2026-12-26):
| Hub | IP | Controller Addr | Node Count |
|---|---|---|---:|
| `Shades Hub 1S` | `192.168.1.9` | `022D45B4` | 6 / 6 |
| `Shade Hub 1N` | `192.168.1.13` | `6C934D3C` | 4 / 4 |
| `Shades Hub 2S` | `192.168.1.147` | `40B79452` | 9 / 9 |

### Confirmed Blind → 32-bit Address Mappings
Confirmed via isolated `move + move-back` tests (`/tmp/rf_verify.jsonl`), handheld remote capture (`~/remote_dining`), and staggered same-position / move tests (`~/survey/manifest.json`, `~/confirm_addr.jsonl`, `~/jzc_moves.jsonl`):
| `aiopulse2` ID | Name | Hub | Controller Addr | 32-bit Node Addr | Status |
|---|---|---|---|---|---|
| `W19` | Sun S | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `78025BF0` | confirmed |
| `8D9` | Sun E | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `D63BCEEF` | confirmed |
| `HT4` | Dining Room E | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `7A19DC6D` | confirmed (`42C1`/`45C1` ACK at `04:28:04.975`) |
| `JLK` | Living E | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `87098F15` | confirmed (`42C1`/`45C1` ACK at `04:28:13.072`; previously misattributed to `JZC`) |
| `SHN` | Living WS | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `DA7C793C` | confirmed (`42C1`/`45C1` ACK at `04:28:29.385`) |
| `WAI` | Living WN | `Shades Hub 1S` (`192.168.1.9`) | `022D45B4` | `8FBE6A07` | confirmed (`42C1`/`45C1` ACK at `04:28:37.014`) |
| `KCB` | Upstairs Hall | `Shade Hub 1N` (`192.168.1.13`) | `6C934D3C` | `45FFB594` | confirmed |
| `JBQ` | Dng N | `Shade Hub 1N` (`192.168.1.13`) | `6C934D3C` | `21ACF1A6` | confirmed |
| `MRN` | Kit W | `Shade Hub 1N` (`192.168.1.13`) | `6C934D3C` | `9AB3B6A7` | confirmed |
| `JZC` | Kit S | `Shade Hub 1N` (`192.168.1.13`) | `6C934D3C` | `45EACB78` | confirmed (post-reboot move test) |
| `KVX` | Main SE Solar | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `732F569E` | confirmed |
| `FIA` | Main ES Solar | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `6D65F079` | confirmed |
| `FRA` | Main ES BO | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `10F5E9DB` | confirmed |
| `NOC` | Main E BO | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `46423BE3` | confirmed |
| `BLA` | Main EN BO | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `89EA5959` | confirmed |
| `FRM` | Oren E | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `D5A795A9` | confirmed |
| `OHH` | Oren N | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `45E50C8E` | confirmed |
| `BAI` | Main SW Solar | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `AF33197C` | confirmed |
| `RNW` | Main S BO | `Shades Hub 2S` (`192.168.1.147`) | `40B79452` | `83EC7C3A` | confirmed (`45D1` status + `42C1`/`45C1` ACK at `04:30:51.410`–`51.717`) |

No literal ASCII blind IDs (`JBQ`, `JZC`, `BAI`, ...) or `int32` hub IDs (`1048781`, `1158737`, `1143674`) appear in any decoded payload.

### Live Motor Telemetry Discovery (`8D9` / `D63BCEEF`)
- `12 E2` (`LEN=21`) is transmitted by the **motor**, not the hub: its RSSI (`-16.2` to `-16.5 dB`) matches `42 D1` (`-15.9` to `-16.6 dB`) rather than the hub (`-28.2` to `-29.1 dB`).
- Exact handshake order: **`42 D1` (motor) → `12 E2` (motor) → `42 C1` (hub ACK) → `45 C1` (repeater)**.
- While `8D9` moved (`15:32:47.7–48.5`), both `42 D1`'s `status_byte` and `12 E2`'s last 3 bytes stepped in lockstep:
  - `15:32:34.6`: `42D1 sb=106`, `12E2` trailer `00 1E B4` (`7860`)
  - `15:32:47.8`: `42D1 sb=106`, `12E2` trailer `00 1E B4` (`7860`)
  - `15:32:48.2`: `42D1 sb=108`, `12E2` trailer `20 1D 9D` (`7581`, `-279`)
  - `15:32:48.5`: `42D1 sb=110`, `12E2` trailer `20 1C 7C` (`7292`, `-289`)
- **`12 E2` (`LEN=21`) trailer decoded byte-for-byte:**
  - `payload[18]` = `motion_flags` (`0x00` stopped, `0x20` moving)
  - `payload[19]` = `closed_percent` (`0..100`: `0x00`=0%, `0x1C`=28%, `0x1D`=29%, `0x1E`=30%, `0x64`=100%)
  - `payload[20]` = `tilt_degrees` (`0..180°`: `0x00`=0°, `0x7C`=124°, `0x9D`=157°, `0xB4`=180°)
- Confirmed on `JBQ` (Dining N, `21ACF1A6`, controller `6C934D3C`) via handheld remote:
  - Closed limit: `12E2 ... 00 64 B4` (`100%`, `180°`) → `42C1 6C934D3C -> 21ACF1A6`
  - Open limit: `12E2 ... 00 00 00` (`0%`, `0°`) → `42C1 6C934D3C -> 21ACF1A6`
- Handheld remote repeats (`12 C1`, 15–20 packets per press) randomize bytes `2..17` on every repeat, while the repeater (`15 C1`, 3×) replays the exact first packet.

### Periodic Polling Cycle (Full 1-Hour Idle Survey)
- **Totals:** `1,345` bursts (`1,267` decoded; `1,187` with `SYNC=2DD42DD4`): `681` command (`342× 12E1`, `339× 15E1`), `103× 12E2`, `204` status (`102× 42D1`, `102× 45D1`), `199` ACK (`103× 42C1`, `96× 45C1`), `158` unknown/truncated.
- Each responding blind performs a **14-burst handshake** (`7` original + `7` repeater echoes) every **~15.5–15.9 minutes** (`3–4` cycles captured per node):
  - `12E1` / `15E1` (poll) → `42D1` / `45D1` (status #1) → `12E2` → `42C1` / `45C1` (ACK), repeated twice.
- Observed poll intervals across 4 cycles:
  - `022D45B4` nodes (`8D9`, `JZC`): **`932.0 s`** (`907.2 s` on cycle 2)
  - `40B79452` nodes (9 nodes): **`944.2–945.7 s`** (some `952.5–953.2 s` on cycle 1)
  - `6C934D3C` nodes (2 nodes): **`947.8–948.7 s`** (`914.4–914.7 s` on cycle 3)
- **Active node count:** **13** distinct `42D1` sources (`9` on `40B79452`, `2` on `6C934D3C`, `2` on `022D45B4`), matching the **13 blinds** that reported a battery value in `aiopulse2` (the other 5 reported `battery=None`).
- **Unanswered polls (`52` events):**
  - Periodic `LEN=17` (`05 02 08`) clusters of `n=7` (`4× 12E1` + `3× 15E1`) repeat every ~15.5 min (`14:32`, `14:48`, `15:04`, `15:19`).
  - Periodic `LEN=18` clusters of `n=6` repeat every ~15.5 min (`14:37`, `14:53`, `15:08`, `15:23`).
- **`command_trailer` counts (1-hour idle):** `050208` (`387×`), `050402` (`103×`), `050120` (`42×` — appeared during an idle retry burst at `15:08:36`, not just active moves).

### Observed `42 D1` Trailing `status_byte` Pairs (Full 1-Hour Survey)
Two `42 D1` packets are sent per poll cycle:
| Controller | Node | Alias (if confirmed) | Cycles (`[byte1, byte2]`) |
|---|---|---|---|
| `022D45B4` | `87098F15` | `JLK` (`1S`, previously misattributed to `JZC`) | `[88, 81]`, `[86, 85]`, `[89, 81]`, `[85, 84]` |
| `022D45B4` | `D63BCEEF` | `8D9` (bat `10.4`) | `[104, 105]`, `[104, 106]`, `[105, 106]`, `[105, 106]` |
| `40B79452` | `10F5E9DB` | `FRA` (`2S`) | `[84, 126]`, `[70, 126]`, `[84, 124]`, `[66, 126]` |
| `40B79452` | `45E50C8E` | `OHH` (`2S`) | `[62, 84]`, `[72, 104]`, `[72, 100]`, `[86, 104]` |
| `40B79452` | `46423BE3` | `NOC` (`2S`) | `[70, 158]`, `[60, 154]`, `[66, 152]`, `[58, 158]` |
| `40B79452` | `6D65F079` | `FIA` (`2S`) | `[70, 108]`, `[64, 110]`, `[68, 102]`, `[74, 102]` |
| `40B79452` | `732F569E` | `KVX` (`2S`) | `[78, 128]`, `[70, 128]`, `[74, 128]`, `[70, 128]` |
| `40B79452` | `83EC7C3A` | `RNW` (`2S`) | `[106, 105]`, `[106, 104]`, `[103, 104]` |
| `40B79452` | `89EA5959` | `BLA` (bat `10.7`) | `[82, 106]`, `[82, 110]`, `[86, 108]`, `[84, 110]` |
| `40B79452` | `AF33197C` | `BAI` (bat `7.2`) | `[56, 98]`, `[62, 98]`, `[58, 98]`, `[60, 98]` |
| `40B79452` | `D5A795A9` | `FRM` (`2S`) | `[70, 122]`, `[76, 118]`, `[78, 122]`, `[62, 122]` |
| `6C934D3C` | `21ACF1A6` | `JBQ` (`1N`) | `[64, 114]`, `[74, 114]`, `[68, 114]`, `[64, 114]` |
| `6C934D3C` | `45EACB78` | `JZC` (`1N`) | `[52, 78]`, `[64, 74]`, `[58, 76]`, `[64, 78]` |

### Related RS485 Reference (Pulse Hub UART/Serial Protocol)
- The 3-character ASCII blind IDs (`YYY`, e.g. `8D9`, `JZC`, `BAI`, `BLA`) are **hub-generated local aliases** (pairing feedback `!XXXDYYYA;`, address change `!XXXDYYY@ZZZ;` → `!XXXDZZZA;`), explaining why they never appear on the air.
- Read-only RS485 queries: `N?` (motor parameters), `r?` (current position `rDD1bDD2`), `f?` (preferred/third position), `pSc?` (speed RPM), `pVc?` (voltage), `v?` (device type `T` + version `DD`), `pP?` (limit status `00`/`01`/`03`).
- Motion commands: `o` (open), `c` (close), `s` (stop), `oA`/`cA` (jog), `mDDD` (move %), `bDDD` (rotate %), `f` (favorite).

---

## 2. Theories to Confirm or Deny

1. **`42 D1` / `42 C1` 4-byte `dst_addr` / `src_addr` (`022D45B4`, `6C934D3C`, `40B79452`) — *solved (1:1 with hub)*.**
   - Confirmed across all 19 nodes in `~/survey/manifest.json` (`42D1`/`45D1`/`42C1`/`45C1`):
     - `022D45B4` → `Shades Hub 1S` (`192.168.1.9`, 6/6 nodes)
     - `6C934D3C` → `Shade Hub 1N` (`192.168.1.13`, 4/4 nodes)
     - `40B79452` → `Shades Hub 2S` (`192.168.1.147`, 9/9 nodes)
   - The earlier claim that `022D45B4` was shared across `1S` and `1N` came from misattributing `87098F15` (`JLK` on `1S`) to `JZC`. `JZC` is `45EACB78` on `1N` (`6C934D3C`).

2. **The `42 D1` trailing `status_byte` encodes RSSI, link quality, or battery voltage (in the two-packet sequence).**
   - *For:* Values stay remarkably steady per blind across 15-minute polls (e.g., `10F5E9DB` repeated `126`, `AF33197C` repeated `98`, `D63BCEEF` stayed `104–106`).
   - *Against:* `46423BE3` reported `158`/`154` (too high for `10 × V` on a 12 V blind battery), and `AF33197C` (`BAI`, battery `7.2`) reported `56/98` and `62/98` (neither equals `72`).
   - *Hypothesis to test:* Byte in packet #1 vs packet #2 may be **direction-specific** or **hop-specific RSSI** (or an encrypted/masked battery/position value, or a raw Si4463 `RSSI` register value). Compare `status_byte` against `aiopulse2` battery voltages after charging `BAI` and against changing blind position (`0%` vs `50%` vs `100%`).

3. **The `12 E1` `command_trailer` (`05 01 20`, `05 02 08`, `05 04 02`) — *partially falsified*.**
   - *Earlier hypothesis:* `05 01 20` only appeared on active moves.
   - *Counter-evidence:* In the full 1-hour idle survey, `05 01 20` appeared **`42×`** (e.g. during an idle retry burst at `15:08:36`). It is **not** move-only; it may instead encode a query/retry/routing flag or hop/channel metadata.
   - *Test:* Send distinct commands (`o`, `c`, `s`, `m50`) to a single blind and compare `command_trailer`.

4. **`12 E1` and `12 E2` payloads are encrypted (or whitened/scrambled) with a per-transmission nonce.**
   - *For:* Retries of the same command completely randomize bytes `2..13`, yet the repeater retransmits the exact identical bytes as `15 E1`.
   - *Test:* Capture with `PKT_FIELD_x_CONFIG` whitening verified, and check whether `12 E1` payload entropy is uniform and whether the Si4463 CRC-16-CCITT validates once `PKT_FIELD_2_LENGTH` / whitening is confirmed.

5. **The 5 unanswered polls (`LEN=17`, `4× 12E1 + 3× 15E1`) correspond to the 5 blinds with `battery=None` (`SHN`, `WAI`, `EPJ`, `HPW`, `KCB`).**
   - *Test:* Check whether their count and cadence match the 5 unreachable blinds across the full 1-hour survey.

6. **Remaining `40B79452` / `6C934D3C` candidate mappings — *solved*.**
   - All **19 / 19** nodes across `1S` (`022D45B4`), `1N` (`6C934D3C`), and `2S` (`40B79452`) are now mapped above (`HT4`/`JLK`/`SHN`/`WAI` and `RNW` confirmed via `42C1`/`45C1` ACK frames from the staggered run).

7. **CRC-16 — *solved*.**
   - Validated **1,282 / 1,284 (99.84%)** real captured frames (`survey_1h` + `remote_dining`) with unreflected **CRC-16/IBM** (`poly=0x8005`, `seed=0xFFFF`, `xorout=0x0000`, **big-endian**, **Field 2 payload only — excludes the length byte**).
   - Matches Si4463 `PKT_CRC_CONFIG=0x04` (IBM-16), `PKT_CRC_SEED=0xFFFF`, `PKT_FIELD_1_CRC_CONFIG=0x80` (`CRC_START`), and `PKT_FIELD_2_CRC_CONFIG=0x2A`.

---

## 3. Packet Field Reference (By Frame Type & Length)

All offsets below are **0-based into Field 2 (`payload`)**. On the air, every frame is wrapped as:

| Region | Offset | Length | Value / Meaning |
|---|---:|---:|---|
| `sync_word` | — | 4 | Constant `2D D4 2D D4` (hub SPI `SYNC_BITS = B4 2B B4 2B`, bit-reversed) |
| `length_byte` | — | 1 | Field 2 byte length (`13`–`21`); excluded from CRC |
| `payload` | `0` | `length_byte` | Frame body detailed below |
| `crc16` | — | 2 | Unreflected CRC-16/IBM, big-endian, over `payload[0..length_byte-1]` |

### `02 E1` — Hub Beacon / Boot Frame (`LEN = 14`, `n = 2` in `~/survey/manifest.json`)
Sample: `02E100006C934D3C000000000001` (seen around `1N` hub reboot)
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `02 E1` (`byte[0]` nibble `2` = hop 0) |
| `reserved_0` | 2 | 2 | `00 00` |
| `controller_addr` | 4 | 4 | 32-bit hub/controller address (e.g. `6C 93 4D 3C` = `1N`) |
| `reserved_1` | 8 | 5 | `00 00 00 00 00` |
| `flags_or_type` | 13 | 1 | `01` |

### `12 C1` / `15 C1` — Handheld Remote Command (`LEN = 18`)
Sample: `12C101771E5F0D09B9B49E44E8B40E191508`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 C1` (hop 0) / `15 C1` (hop 1 repeater) |
| `opaque_body` | 2 | 16 | Randomized/encrypted per TX; repeater (`15 C1`) echoes exact bytes |

### `12 E1` / `15 E1` — Command / Poll (`LEN = 17`)
Sample: `12E146FA2AC7F2C593397AEF778F050208`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E1` (hop 0) / `15 E1` (hop 1 repeater) |
| `opaque_body` | 2 | 12 | Randomized/encrypted per TX; repeater echoes exact bytes |
| `trailer_tag` | 14 | 1 | Constant `05` |
| `trailer_flags` | 15 | 2 | Observed: `04 02`, `02 08`, `01 20` (routing/poll/command metadata) |

### `12 E1` / `15 E1` — Command / Poll (`LEN = 18`)
Sample: `12E1DEC38A340FCD71D06CF042474A9DC48F`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E1` (hop 0) / `15 E1` (hop 1 repeater) |
| `opaque_body` | 2 | 16 | Randomized/encrypted per TX; repeater echoes exact bytes |

### `12 E1` / `15 E1` — Command / Poll (`LEN = 19`)
Sample: `12E1BC56A27E363DFE208A15CFA438E5CF1300`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E1` (hop 0) / `15 E1` (hop 1 repeater) |
| `opaque_body` | 2 | 16 | Randomized/encrypted per TX; repeater echoes exact bytes |
| `pad_or_flag` | 18 | 1 | Constant `00` |

### `12 E1` / `15 E1` — Command / Poll (`LEN = 20`)
Sample: `12E16D7225907A6CC8628FFDD7C0B75FED5A0000`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E1` (hop 0) / `15 E1` (hop 1 repeater) |
| `opaque_body` | 2 | 16 | Randomized/encrypted per TX; repeater echoes exact bytes |
| `pad_or_flags` | 18 | 2 | Constant `00 00` |

### `12 E2` — Motor Frame (`LEN = 19`)
Sample: `12E2D3FBA73B0D1C5DD909D822D96D16741530`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E2` (hop 0, motor → hub) |
| `opaque_body` | 2 | 17 | Encrypted/nonce'd payload (no trailing `00` padding observed) |

### `12 E2` / `15 E2` — Motor Telemetry (`LEN = 21`)
Sample: `12E284BE5C412D1296701F3335D9056DBFE10064B4`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `12 E2` (hop 0) / `15 E2` (hop 1 repeater, `n = 2`) |
| `opaque_body` | 2 | 16 | Encrypted/nonce'd motor payload |
| `motion_flags` | 18 | 1 | `0x00` stopped, `0x20` moving (also seen `0x10`) |
| `closed_percent` | 19 | 1 | `0..100` (`0x00` = open, `0x64` = closed) |
| `tilt_degrees` | 20 | 1 | `0..180°` (`0x00` = 0°, `0xB4` = 180°) |

### `42 C1` / `45 C1` — ACK (`LEN = 13`, controller → motor)
Sample: `42C16C934D3C45EACB78000100`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `42 C1` (hop 0) / `45 C1` (hop 1 repeater) |
| `src_addr` | 2 | 4 | 32-bit controller/hub address (`022D45B4`, `6C934D3C`, `40B79452`) |
| `dst_addr` | 6 | 4 | 32-bit blind/motor node address |
| `status_flags` | 10 | 3 | Constant `00 01 00` |

### `42 D1` / `45 D1` — Status (`LEN = 14`, motor → controller)
Sample: `42D1AF33197C40B7945200010032`
| Field (inferred) | Offset | Length | Value |
|---|---:|---:|---|
| `frame_hdr` | 0 | 2 | `42 D1` (hop 0) / `45 D1` (hop 1 repeater) |
| `src_addr` | 2 | 4 | 32-bit blind/motor node address |
| `dst_addr` | 6 | 4 | 32-bit controller/hub address (`022D45B4`, `6C934D3C`, `40B79452`) |
| `status_flags` | 10 | 3 | Constant `00 01 00` |
| `status_byte` | 13 | 1 | Unsigned byte (`0..255`); does **not** track battery voltage (likely link/RSSI metric) |

