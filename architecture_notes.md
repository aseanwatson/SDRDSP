# SDRDSP Refactoring Architecture

**Status:** Draft, architecture exploration  
**Repository:** https://github.com/aseanwatson/SDRDSP  
**Language:** C# / .NET

## 1. Purpose and decision policy

Refactor SDRDSP into reusable acquisition, DSP, packet-framing, and protocol-analysis components. The immediate application is Rollease Acmeda ARC Pulse2 investigation, but generic DSP should not depend on ARC semantics.

This file is the authoritative architectural working specification. **Decided** means explicitly chosen by the project owner; **Proposed** is a recommendation not yet accepted; **Open** requires a decision; **Existing** identifies behavior to audit or preserve. Coding agents must not silently promote proposals to decisions.

## 2. Input paths and pipeline

**Decided:** The ARC analyzer consumes **packet payloads**, independent of their source. Sources include decoded packets from the SDR path, packets received from an Si446x (potentially other receiver chips), and previously captured packet data.

The SDR path has these stages in order:

1. Acquisition
2. DC spike rejection
3. Frequency translation
4. FIR low-pass filtering and decimation
5. Burst detection
6. Demodulation
7. Timing recovery
8. Bit slicing
9. Preamble/sync recognition
10. Bits-to-bytes conversion
11. Packet handling: length, payload, CRC
12. ARC Pulse2 payload interpretation

**Decided:** Acquisition supports (a) live SDR samples, (b) an IQ capture file plus manifest, and (c) a manifest describing multiple IQ segments with start times, aligned and superimposed into a logical signal. Segment overlap is not expected in normal use.

**Decided:** Every IQ capture, continuous or sparse, requires an acquisition context containing **tuned center frequency**, **absolute start time**, and **original acquisition samples per second**. The context defines original sample index zero; sparse segments additionally carry their original-clock starting sample indices. Frequency translation performed later is processing provenance, not a replacement for the tuned center frequency.

For original-clock index `n`, nominal absolute time is `StartTime + n / SampleRateHz`. Capture manifests hold this shared context rather than repeating it on every `Frame<T>`.

### Capture points and replay

**Decided:** Support three principal persistence levels, with distinct tradeoffs:

| Saved data | Main use | Replay capabilities and limitations |
|---|---|---|
| Burst-selected **original IQ** | RF/DSP experimentation without storing all background noise | Re-run DC block, translation, FIR, decimation, demodulation and packet recovery; cannot recover discarded intervals or fully reproduce the original burst-selection decision |
| **Post-decimation IQ** | Smaller RF capture | Re-run downstream demodulation/timing/framing; upstream filtering and discarded bandwidth cannot generally be revisited |
| **Packet observations** | Efficient ARC protocol investigation, including Si446x capture | Re-run ARC interpretation; cannot reconstruct RF measurements absent from the source |

**Decided:** Burst selection may be made using downstream processing while retaining the corresponding **original, unprocessed IQ**. Alternatively, a capture tap may save **post-decimation IQ**. These are different choices; a sparse capture is not automatically a post-DSP checkpoint.

**Proposed:** Treat capture selection and the stage at which samples are saved as independent choices. Store the tap stage and processing parameters in a manifest so replay starts at the correct downstream stage. Retained IQ segments can be placed at their original sample indices in a logical reconstructed stream. Gaps are not actual recorded background noise; synthesizing zeros is a replay policy, not faithful recovery.

**Open:** Gap semantics, filter history and oscillator phase across gaps, padding around bursts, and how revised burst thresholds should behave with missing noise-floor samples. Keep detected-burst and retained-capture intervals distinguishable.

**Open:** Precisely how overlapping segments combine, gaps are represented, differing sample rates/frequencies are handled, and non-integral segment alignment is resolved. Also open: whether hardware receivers deliver payloads or include sync/length/CRC metadata, and where they enter packet handling.

## 3. Coordinates and time

### 3.1 Original acquisition clock and stride

**Decided:** All SDR sample coordinates refer to the **original acquisition clock**. An ambient acquisition context supplies the absolute start time, original sample rate, and tuned center frequency. For original sample index `n`, nominal time is `StartTime + n / OriginalSampleRateHz`.

**Decided:** Use an original-clock sample index (intended representation: `long`) and a **rational original-sample stride** in the ambient processing context. DC blocking, translation, and FIR filtering preserve stride; decimation changes it. Timing recovery also changes the *nominal* stride to symbol spacing. The stride is not a claim that every actual interpolated timing-recovery position is exactly evenly spaced.

**Decided:** `Frame<T>.StartSample` anchors the first value on the original clock. Timing recovery may use fractional positions internally; the bit slicer outputs `Frame<bool>` anchored at the first bit decision. Individual bit timestamps are not required.

**Deferred (not part of this refactor):** An optional operator may later analyze actual inter-symbol sampling intervals to estimate rate, drift, and recovered-clock timing variation.

**Open implementation detail:** Exact rational type, rounding fractional first-symbol positions to the original-clock index, and how stride/context travels between stages. These do not reopen the conceptual coordinate model.

### 3.2 FIR input dependencies

**Decided:** The useful FIR concept is the **range of original samples that influence an output**, not just group delay. For a causal `N`-tap FIR, output at input index `n` depends on input indices `n-(N-1)` through `n` (assuming all taps contribute). Decimation retains that dependency for each selected output while changing output stride.

**Decided:** FIR filtering does not change the nominal coordinate of its output sample merely to compensate group delay. Dependency information can inform how much original IQ context to retain around bursts.

**Open implementation detail:** How operators expose dependency ranges and how ranges compose across processing stages. No per-frame dependency metadata is required yet.

### 3.3 Packet, burst, and processing intervals

**Decided:** A packet's **protocol interval** starts at the first sync bit and ends after the final CRC bit. The preamble is not part of that packet boundary. It is acquisition/synchronization context, and its observed length is diagnostic.

**Decided:** A valid sync word, plausible length, complete payload, and valid CRC are sufficient for packet acceptance, even when no minimum alternating preamble was detected. The current `PacketFramer.DecodeFrameFromBits()` first requires `FindPreambleEnd()` and must be changed; preserve preamble diagnostics and unsuccessful packet candidates where useful.

**Decided:** The **processing interval** is different from the protocol interval. SDR decoding may require preamble samples to warm up timing recovery before sync. The exact minimum set of original samples required for successful decoding is difficult to determine and **will not be computed as part of this refactor**. The practical approximation is the RF burst interval, with retained padding as available.

**Proposed:** Preserve distinct original-clock intervals for:

- `DetectedBurst`: RF energy-detection interval.
- `RetainedCapture`: Actual IQ samples saved, possibly including pre/post padding.
- `Packet`: Sync through CRC.

These are related but not interchangeable. An Si446x packet observation need not have SDR burst coordinates; it can carry its own timestamp/provenance.

**Open implementation detail:** Precise inclusive/exclusive endpoint convention and how the packet end is estimated from recovered symbol timing without per-bit timestamps.

## 4. `Frame<T>` interchange

**Decided:** A `Frame<T>` consists conceptually of a **time anchor (`StartSample`) plus a logical read-only sequence of `T`**. It is not intrinsically restricted to regularly spaced samples. Interpretation of subsequent elements depends on the producing stage and its context.

Expected types include IQ samples, floating-point samples, and boolean samples (including segmentation/timing decisions and recovered bits).

**Decided:** A frame can be backed by raw data, be a zero-copy window of another frame, or be a logical concatenation of multiple frames without mandatory materialization. All expose a common logical read-only sequence.

**Proposed:** Keep the logical view immutable; do not conflate read-only access with ownership of mutable or pooled backing storage.

**Open:** Backing-buffer ownership and lifetime, retention by asynchronous consumers, whether spans are available for contiguous cases, how nested composites affect performance, rules for empty/gapped/overlapping concatenations, and whether all frames require a separate extent/end coordinate.

**Important invariant to settle:** `StartSample` alone does not give a precise timestamp for every element in an irregular sequence. This is intentional for `Frame<bool>`; consumers needing per-symbol timing must use optional timing diagnostics rather than assume uniform spacing.

## 5. Processing stage lifecycle

**Open:** Define stage interfaces, composition, push/pull or synchronous/asynchronous execution, branching, backpressure, cancellation, error handling, end-of-stream, and reset/discontinuity behavior.

**Proposed:** Frames are transport batches, not independent DSP computations. Output should be invariant to arbitrary input frame boundaries when the underlying signal is continuous. Stateful stages must retain necessary history:

| Stage | Examples of state |
|---|---|
| DC blocker | Previous input and filter output |
| Frequency translation | Oscillator phase |
| FIR and decimation | Filter history and decimation phase |
| Burst detection | Smoothing, hysteresis, active interval |
| Demodulation | Previous IQ sample |
| Timing recovery | Loop phase and rate |
| Sync recognition | Partial preamble/sync match |
| Packet handling | Partial packet state |

**Open:** Define resets and discontinuities for dropped samples, capture boundaries, device restarts, and clock/rate changes. A new continuous acquisition interval may require a new context rather than pretending a single decimation ratio describes all data.

## 6. Packet framing and protocol interpretation

**Decided:** Keep preamble/sync recognition, bits-to-bytes conversion, packet length/payload/CRC handling, and ARC-specific interpretation as distinct conceptual stages. ARC analysis accepts packet payloads rather than RF samples.

**Proposed:** Preserve CRC failures, unexpected sync, truncated frames, and unknown payloads as useful investigative observations rather than discarding all unsuccessful attempts. Preserve polarity inversion handling and signal-quality diagnostics from the existing decoder.

**Open:** Precise packet and payload types; whether a hardware receiver's CRC result is trusted or revalidated; how multiple packet sources represent provenance; and how packet intervals or hardware timestamps attach to observations without forcing the ARC analyzer to understand SDR details.

## 7. Events and JSONL

**Decided:** JSONL is a sequence of **events emitted by different stages**, not merely a list of final decoded packets. It is also a **primary persistent source format**, alongside live SDR and recorded IQ.

**Decided:** A replay run reads an existing JSONL, selects events from a particular producing stage, resumes compatible downstream processing, and writes a **new JSONL**. The source remains unchanged. An SDR run likewise writes a new JSONL. For example, Si446x packet observations can be replayed through an improved ARC analyzer without RF recapture.

**Decided:** Packet observations are source-independent and preserve payload bytes for lossless protocol reanalysis. RF fields are optional: SDR decoding may supply SNR, RSSI, CFO, estimated bitrate, timing variation, and deviation estimates; Si446x or other packet receivers may provide only a subset. Missing RF measurements are not errors. Hardware packet timestamps need not use SDR sample coordinates; they need a source-appropriate time reference.

**Proposed:** Preserve raw observations separately from derived ARC interpretations and include provenance linking derived events to source events. For replay to start at a stage, its selected event type must carry sufficient stage input data; not every diagnostic event is replayable.

**Proposed:** Distinguish the data plane (IQ, float, bit frames, payloads) from the observation plane (burst found, sync found, packet decoded, CRC failure, ARC interpretation, errors, quality metrics). Serialize observations to JSONL rather than automatically dumping every intermediate sample.

**Open:** Event schema and versioning, time coordinates for SDR and non-SDR sources, correlation identifiers, stage and acquisition provenance, ordering by event time versus emission time, diagnostic verbosity, replayable-event contracts, and error representation.

## 8. Existing implementation and preservation audit

**Existing, preliminary inventory:**

| Component | Area to audit |
|---|---|
| `DecoderPipeline.cs` | Offline/per-burst orchestration, DC block, translation, FIR, decimation, decoding |
| `GfskDemodulator.cs` | GFSK demodulation, CFO and Gardner timing recovery |
| `BurstSegmenter.cs` | RSSI segmentation |
| `PacketFramer.cs` | Preamble, sync, framing, CRC |
| `ArcPulse2FrameInfo.cs` | ARC-specific interpretation |
| `PacketModels.cs` | Decoded packet and RF diagnostics |
| `IqFileLoader.cs` | CU8/CF32 loading |
| `Capture.cs`, `Cf32Buffer.cs`, `Cf32FileWriter.cs` | Capture and storage |
| `LiveSurvey.cs`, `SampleProcessor.cs` | Live processing/survey |
| `UsbDeviceReset.cs` | Device recovery |
| `PacketSources/` | Alternative packet sources |

The main decoder currently includes DC blocking, frequency translation, FIR filtering/decimation, RSSI segmentation, GFSK demodulation, CFO estimation, Gardner timing recovery, bit slicing, preamble/sync detection, polarity inversion, CRC validation, unknown-frame handling, and diagnostic output. **A complete repository-wide capability audit has not yet been performed.** Do not assume the inventory is exhaustive.

**Open:** CLI and file-format compatibility, manifest conventions, live survey behavior, capture recording, USB recovery, existing tests, and which public interfaces must remain stable.

## 9. Open decisions, prioritized

1. **Coordinate implementation details (conceptual model decided):** Rational stride representation, first-bit rounding, inclusive/exclusive interval endpoints, and optional operator dependency APIs.
2. **Frame invariants:** What `StartSample` guarantees for regular and irregular sequences; whether additional spacing/extent metadata is required.
3. **Frame ownership:** Zero-copy windows/concatenation, pooling, lifetime, and efficient contiguous access.
4. **Stage lifecycle:** Stateful processing, frame boundaries, reset, discontinuity, end-of-stream.
5. **Acquisition manifests and capture taps:** Required tuned frequency/start time/sample rate; segment superposition, gaps, overlap, clock differences, and processing provenance.
6. **Packet-source contracts:** Hardware-framed packets versus SDR-framed packets, CRC provenance.
7. **Event schema:** JSONL source/replay contracts, timestamps, stage selection, correlation, and diagnostic trace policy.
8. **Execution model:** Scheduling, streaming, backpressure, branching, and error propagation.
9. **Migration and compatibility:** Repository-wide audit and regression fixtures before changing behavior.

## 10. Working process and migration

**Proposed:** Resolve architecture one issue at a time in this document. Keep requirements, decisions, proposals, and open questions explicit. Audit current behavior and create regression fixtures from captures before major changes. Introduce data models and stages incrementally, retaining a known-good decoder path until parity is demonstrated. Prefer small, reviewable GitHub Copilot changes over a wholesale rewrite.

**Instructions to coding agents:** Treat **Decided** as requirements; **Proposed** as nonbinding; **Open** as questions to surface rather than silently settle. Preserve existing capabilities unless removal is explicitly approved. Update this file when a decision is made; do not create competing authoritative architecture documents.
