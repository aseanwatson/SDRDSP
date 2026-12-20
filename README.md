# SDRDSP

SDRDSP captures I/Q samples from the first RTL-SDR using
[RtlSdrManager](https://www.nuget.org/packages/RtlSdrManager/) (GPL-3.0-or-later).
It requires the .NET 10 SDK and the native `librtlsdr` library and device driver.
See the package documentation for platform-specific installation.

```powershell
dotnet build SDRDSP.slnx -c Release
.\capture\bin\Release\net10.0\capture.exe recording.cf32 10
```

The second argument is the duration in whole seconds; the output must not already
exist. The file contains exactly 1,000,000 complex samples per second, as
interleaved little-endian 32-bit floating-point I and Q values, with no header.
Samples are normalized from the device's unsigned 8-bit values by subtracting
127.5 and dividing by 128.

The tuner is set to 434.125 MHz at 1 MHz. A first-order DC blocker
(`y[n] = x[n] - x[n-1] + 0.999*y[n-1]`) removes the tuner DC component
before a +200 kHz complex shift centers 433.925 MHz in the output.
The DC blocker has a startup transient; the shifted full-rate spectrum wraps
at the Nyquist boundary. No channel filter or decimation is applied.
Capture uses the asynchronous raw-buffer reader, with `SamplesAvailable`
signaling the processing thread. `Capture.ToChannel` transfers ownership of
pooled CF32 buffers to the channel reader and completes the writer on success or
failure. Use a single-producer channel in wait mode; consumers must dispose each
buffer, including any queued buffers after a failure.
`Cf32FileWriter` reads and returns the buffers, and flushes them to disk. The
driver uses a bounded channel to limit memory use. Capture fails if the device's
raw buffer fills or no samples arrive for five seconds; hardware or USB losses
may still go undetected. A failed capture may leave a partial file.

## `decode` CLI (2-GFSK Decoder & Continuous RF Survey)

The `decode` project is a self-contained .NET 10 tool (using [NWaves](https://www.nuget.org/packages/NWaves/) for FIR low-pass filter design/filtering and `RtlSdrManager` for live capture — no external native DSP libraries required).

### Offline Decoding (`.cf32` or `.cu8`)

```powershell
dotnet run --project decode -- recording.cf32 -v --jsonl out.jsonl
dotnet run --project decode -- capture.cu8 -v --jsonl out.jsonl
```

Defaults:
- `.cf32` (from `capture.exe`): `1,000,000` S/s, DC blocker and frequency shift skipped (`--preprocessed`).
- `.cu8` (from `rtl_sdr`): `1,600,000` S/s, `+250 kHz` off-center offset (`433.675 MHz` tuned for `433.925 MHz` target).

### Continuous Live RF Survey (`--live`)

Captures continuously from the RTL-SDR via `RtlSdrManager` until `Ctrl+C` (or `--duration <sec>`), saving each detected burst's raw `.cu8` segment (with pre/post padding) and immediately flushing a JSONL record:

```bash
./decode --live --out-dir ~/survey --jsonl ~/survey/survey.jsonl --gain 30 -v
```

### DSP Pipeline

1. **Off-center capture / load** (`.cu8` or `.cf32`)
2. **DC spike removal** (1st-order IIR DC blocker, pole `0.999`)
3. **Frequency translation** back to baseband (`-offset_hz`, complex phasor recurrence in live mode)
4. **FIR low-pass filter** (`NWaves` `DesignFilter.FirWinLp`, default 129 taps, 50 kHz cutoff)
5. **Decimation** (default factor `5` → `320 kS/s`, `8` samples/symbol at `40 kbps`; polyphase in live mode)
6. **RSSI burst segmentation** (sliding-window power, adaptive noise floor, hysteresis `--snr-on-db` / `--snr-off-db`)
7. **FSK demodulation** (quadrature FM discriminator) with **midpoint CFO centering** (`0.5 * (p5 + p95)`)
8. **Gardner timing recovery** (PI loop filter, `--gardner-bw`)
9. **Bit slicing**
10. **Preamble detection** (alternating run, default `>= 16` bits)
11. **Sync word decode** (4 bytes, unfiltered; `--expected-sync` defaults to `2DD42DD4`)
12. **Payload & CRC-16/IBM decode** (1-byte length field + payload + trailing big-endian 2-byte CRC-16/IBM, `poly=0x8005`, `seed=0xFFFF`, payload only)

### JSONL Output Fields

Common fields: `timestamp` (live) / `timestamp_s` (offline), `cu8_file` (live), `sync_word`, `payload` / `payload_hex`, `rssi_db` / `peak_rssi_db`, `snr_db`, `duration_ms`, `cfo_hz`, `preamble_bits`, `length_byte`, `crc_hex`, `crc_ok`, and tuning metadata (`sample_rate`, `tune_freq_hz`, `target_freq_hz`).

Promoted ARC Pulse2 frame fields:

| Field | Description |
|---|---|
| `header_hex` | First 2 payload bytes (e.g. `12E1`, `15E1`, `42D1`, `45D1`, `42C1`, `45C1`) |
| `frame_type` | `command` (`12E1`/`15E1`), `telemetry` (`12E2`/`15E2`), `remote` (`12C1`/`15C1`), `status` (`42D1`/`45D1`), or `ack` (`42C1`/`45C1`) |
| `hop` / `is_repeater` | From low nibble of `byte[0]`: `2` → hop `0` (`false`), `5` → hop `1` (`true`, repeater echo) |
| `src_addr` / `dst_addr` | Clear 32-bit addresses on `status` and `ack` frames (bytes `2..5` and `6..9`) |
| `status_flags` | Bytes `10..12` on `status` and `ack` frames (typically `000100`) |
| `status_byte` | Trailing byte `13` (integer) on `status` frames |
| `command_trailer` | Last 3 bytes on 17-byte `command` frames (e.g. `050120`, `050208`) |
| `motion_flags` | Byte `18` (hex) on 21-byte `telemetry` frames (`00` stopped, `20` moving) |
| `closed_percent` | Byte `19` (`0..100`) on 21-byte `telemetry` frames |
| `tilt_degrees` | Byte `20` (`0..180°`) on 21-byte `telemetry` frames |

### Tests & Self-Contained Raspberry Pi Build

```powershell
dotnet test SDRDSP.slnx
dotnet publish decode\decode.csproj -c Release -r linux-arm64 --self-contained true -p:PublishSingleFile=true -o publish-arm64
scp publish-arm64\decode jtagpi:~/sdrdsp-decode
```

On the Pi, `librtlsdr.so.0` is only needed for `--live` / `capture`.

