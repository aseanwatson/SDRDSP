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

**Decided:** Acquisition supports (a) live SDR samples, (b) an IQ capture file plus manifest, and (c) a manifest describing multiple IQ segments with start times, aligned and superimposed into a logical signal.

**Open:** Precisely how overlapping segments combine, gaps are represented, differing sample rates/frequencies are handled, and non-integral segment alignment is resolved. Also open: whether hardware receivers deliver payloads or include sync/length/CRC metadata, and where they enter packet handling.

## 3. Coordinates and time

### 3.1 Original acquisition clock

**Decided:** All externally meaningful times use **original acquisition sample coordinates**. An ambient acquisition context supplies the acquisition start time and original sample rate. Absolute time is derived from original-clock position and that context. Decimated stages must not silently redefine the meaning of a sample number.

**Proposed:** Track a cumulative rational spacing or decimation ratio, plus an alignment offset, for uniformly sampled intermediate data. For example, after decimation by 10, consecutive output values are spaced 10 original sample periods apart. The original sample rate remains the reference rate. A rational ratio permits future resampling without redesigning coordinates.

**Open:** Exact representation of fractional positions and offsets; how FIR group delay is reported separately from output indexing; whether sample positions are integer, rational, or floating-point internally; how clock changes and discontinuities establish new coordinate contexts. A ratio alone describes spacing, not the initial alignment.

### 3.2 Recovered symbols and bits

**Decided:** The bit slicer outputs `Frame<bool>`. Its `StartSample` anchors the **first recovered bit decision** to the original acquisition clock. The frame contains ordered bit values. **Individual bit timestamps are not mandatory**, and array index does not imply an original-sample increment of one.

**Decided:** Timing recovery may interpolate at fractional input-sample positions, but downstream bits need only the first-bit time anchor. Packet events can carry an original-clock sample interval. Detailed timing information need not travel with every bit.

**Proposed:** Timing recovery optionally emits diagnostic observations: estimated symbol rate, recovered clock variation, timing-loop error, and, when needed, a trace of recovered symbol sampling positions. These are diagnostics rather than mandatory `Frame<bool>` metadata. Timing-loop error must not be equated automatically with transmitter clock jitter.

**Open:** Whether to round the first-bit position to an integer original sample, how precisely to locate packet start/end, and whether packet intervals refer to the RF burst, preamble, sync, or payload. Distinguishing a nominal 40 kbps signal from 39.6 kbps is a motivating diagnostic use case, not a settled precision requirement.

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

**Open:** Precise packet and payload types; whether a hardware receiver's CRC result is trusted or revalidated; how multiple packet sources represent provenance; and how packet interval coordinates are attached to source packets without forcing the ARC analyzer to understand SDR details.

## 7. Events and JSONL

**Decided:** JSONL is a sequence of **events emitted by different stages**, not merely a list of final decoded packets.

**Proposed:** Distinguish the data plane (IQ, float, bit frames, payloads) from the observation plane (burst found, sync found, packet decoded, CRC failure, ARC interpretation, errors, quality metrics). Serialize observations to JSONL rather than automatically dumping every intermediate sample.

**Open:** Event schema and versioning, time coordinates, correlation identifiers, stage and acquisition provenance, ordering by event time versus emission time, diagnostic verbosity, and error representation.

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

1. **Coordinate alignment:** Original-clock index representation, fractional offset, FIR delay, and packet boundary semantics.
2. **Frame invariants:** What `StartSample` guarantees for regular and irregular sequences; whether additional spacing/extent metadata is required.
3. **Frame ownership:** Zero-copy windows/concatenation, pooling, lifetime, and efficient contiguous access.
4. **Stage lifecycle:** Stateful processing, frame boundaries, reset, discontinuity, end-of-stream.
5. **Acquisition manifests:** Segment superposition, gaps, overlap, clock differences, provenance.
6. **Packet-source contracts:** Hardware-framed packets versus SDR-framed packets, CRC provenance.
7. **Event schema:** JSONL types, timestamps, correlation, diagnostic trace policy.
8. **Execution model:** Scheduling, streaming, backpressure, branching, and error propagation.
9. **Migration and compatibility:** Repository-wide audit and regression fixtures before changing behavior.

## 10. Working process and migration

**Proposed:** Resolve architecture one issue at a time in this document. Keep requirements, decisions, proposals, and open questions explicit. Audit current behavior and create regression fixtures from captures before major changes. Introduce data models and stages incrementally, retaining a known-good decoder path until parity is demonstrated. Prefer small, reviewable GitHub Copilot changes over a wholesale rewrite.

**Instructions to coding agents:** Treat **Decided** as requirements; **Proposed** as nonbinding; **Open** as questions to surface rather than silently settle. Preserve existing capabilities unless removal is explicitly approved. Update this file when a decision is made; do not create competing authoritative architecture documents.