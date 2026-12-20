# Agent Notes (`SDRDSP`)

Context carried over from bring-up and RF survey sessions that is not obvious from source code alone.

Host-specific paths, installed packages, disk usage, and saved capture inventories for `jtagpi` are stored on that host in `~/SDRDSP_NOTES.md`.

## Test Bench & Hardware Notes

- **RTL-SDR:** Generic RTL2832U / Nooelec NESDR with **Elonics E4000** tuner (max manual gain `42.00 dB`). Note that `rtl_sdr -g 0` enables **automatic gain**, not 0 dB manual gain. In `RtlSdrManager`, `TunerGain` is a `double` in dB (not tenths of dB) and must match `SupportedTunerGains`.
- **Si4463 breakout:** Simplified **mlab ISM03** (30 MHz XTAL, separate RX and TX SMAs, **no built-in RF switch**), wired on `SPI0.0` (`SDN=GPIO17`, `nIRQ=GPIO22`).
- **Closed-loop bench:** Si4463 TX SMA → coax → **42 dB attenuation** (`1+2+3+6+10+20 dB`) → RTL-SDR.
- **Safe TX power & PA mode:** The hub capture's `PA_MODE=0x18, PA_BIAS_CLKDUTY=0xC0` produced no measurable output on the ISM03/Si4463. Switching to Si4463 defaults **`PA_MODE=0x08, PA_BIAS_CLKDUTY=0x00`** lit up the RF path cleanly at **`PA_PWR_LVL=0x04`** (`~47.7 dB` SNR at `gain=10 dB`, `0.0000%` ADC clipping).

## Site Inventory (`aiopulse2`)

Three Automate Pulse v2 hubs (18 blinds total; 13 reported battery readings and matched the 13 active `42D1` nodes in the 1-hour idle survey; 5 reported `battery=None`):

| Hub | IP | Hub ID | Blinds (`ID`: Name, battery if reported) |
|---|---|---|---|
| `Shades Hub 1S` | `192.168.1.9` | `1048781` | `8D9`: Sun E (`10.4`), `JLK`: Living E (`10.7`), `SHN`: Living WS (`—`), `WAI`: Living WN (`—`) |
| `Shade Hub 1N` | `192.168.1.13` | `1158737` | `EPJ`: Dng E (`—`, confirmed dead battery), `HPW`: Kit W (`—`), `JBQ`: Dng N (`10.6`), `JZC`: Kit S (`10.3`), `KCB`: Upstairs Hall (`—`) |
| `Shades Hub 2S` | `192.168.1.147` | `1143674` | `BAI`: Main SW Solar (`7.2`), `BLA`: Main EN BO (`10.7`), `FIA`: Main ES Solar (`12.2`), `FRA`: Main ES BO (`10.4`), `FRM`: Oren E (`10.8`), `KVX`: Main SE Solar (`10.6`), `NOC`: Main E BO (`10.7`), `OHH`: Oren N (`10.6`), `RNW`: Main S BO (`11.3`) |

Note: `192.168.1.21` is on the LAN but refused port `443` (`Errno 111`, not a Pulse v2 hub).

## Deferred Code Review Items (`aseanwatson-code-review-feedback`)

- Share RTL-SDR device setup and notification-wait helper between `Capture.cs` and `LiveSurvey.cs`.
- Switch offline `DecoderPipeline.Process` from full-rate NWaves FIR + downsample to polyphase decimation.
- Add XML docs to `Cf32Buffer`, `Capture`, `LiveSurvey`, `SurveyOptions`, and `SurveyRecord`.
- Replace full sort in `GfskDemodulator.Percentile` with quickselect when profiling warrants it.
- Clean up stale `[2/12]`..`[7-12/12]` stage numbering in `DecoderPipeline` logs.
- Align `Capture.TuningOffset` (`tune = center + offset`) vs `SurveyOptions.OffsetHz` (`tune = center - offset`) sign convention and `/128f` vs `/127.5f` normalization.
- Surface `truncated: true` on `SurveyRecord` JSONL when a burst hits `MaxBurstMs`.
- Add `SurveyStreamProcessor` block-boundary invariance and live/offline parity tests.

## Related Repo Note

- **`NetSi446x`:** Local worktree branch `aseanwatson-si4463-sdr-closed-loop-decode` (commit `deeab5b`, no git remote configured) holds the Si4463 TX driver additions and the Python `scipy` + `liquid-dsp` reference script (`scripts/sdr_decode.py`).
