# SDRDSP Refactoring Architecture

**Status:** Working specification  
**Repository:** https://github.com/aseanwatson/SDRDSP  
**Language:** C# / .NET

## 1. Scope and decision discipline

Refactor SDRDSP into reusable acquisition, DSP, packet-framing, and protocol-analysis components. The immediate application is Rollease Acmeda ARC Pulse2, but generic stages should not depend on ARC semantics.

- **Decided:** Explicitly agreed behavior or requirement.
- **Open:** An actual architectural choice or implementation contract remains unresolved.
- **Proposed:** A possible design, not yet accepted.
- **Deferred:** Deliberately outside this refactoring.
- **Existing:** Current code behavior to preserve, audit, or change.

The repository specification, not a chat transcript, should be authoritative. Do not silently implement an open choice as though it were decided.

## 2. Pipeline and inputs

### 2.1 SDR pipeline

**Decided:** Stages, in order:

1. Signal acquisition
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
12. ARC Pulse2 packet interpretation

**Decided:** ARC interpretation receives packet payloads, not IQ or demodulated samples. Packet data can arrive through SDR decoding, an Si446x (potentially other packet receiver chips), or replayed packet observations. Hardware packet sources bypass unnecessary SDR stages.

### 2.2 Acquisition sources

**Decided:** IQ acquisition supports:

- Live SDR.
- Continuous IQ capture file plus manifest.
- Multiple IQ segments described by a manifest with original-clock start indices; align and superimpose segments to reconstruct a logical stream. Segment overlap is not expected in ordinary operation.

**Decided:** Every IQ capture, sparse or continuous, requires an acquisition context:

- Tuned center frequency (`CenterFrequencyHz`).
- Absolute acquisition start time (`StartTime`) corresponding to original sample index zero.
- Original acquisition samples per second (`SampleRateHz`).

Sparse segments additionally identify their starting original sample indices. Frequency translation is processing provenance, distinct from the receiver's tuned center frequency. Nominal time of original sample `n` is `StartTime + n / SampleRateHz`.

**Open implementation details:** Capture format and manifest schema, sample-format identification, non-integral segment alignment, handling rare overlapping segments or inconsistent manifests.

## 3. Capture levels, sparse replay, and provenance

### 3.1 Three capture levels

**Decided:** Support these independently selectable persistence points:

| Capture level | Purpose | What can be reprocessed |
|---|---|---|
| Burst-selected **original IQ** | Save disk space while retaining broad RF/DSP flexibility | DC block, translation, FIR, decimation, demodulation, timing, framing, ARC interpretation |
| **Post-decimation IQ** | Smaller intermediate checkpoint | Downstream demodulation, timing, framing, ARC interpretation; cannot recover filtered-out spectrum |
| **Packet observations** | Very compact protocol investigation, including Si446x captures | ARC interpretation; cannot reconstruct missing RF evidence |

**Decided:** Capture **selection** and **capture stage** are different choices. A burst detector operating on processed IQ may select intervals while the saved data is the corresponding **original unprocessed IQ**. Saving post-decimation IQ is a separate choice with reduced upstream reprocessing freedom.

**Decided:** A replayable capture identifies the stage at which its data was saved and the processing already applied, so replay resumes at the appropriate stage. Capture taps are a useful conceptual mechanism; their API remains open.

### 3.2 Sparse IQ reconstruction

**Decided:** Reconstruct sparse original IQ by placing retained segments at their recorded original-clock positions and synthesizing **zeros** in missing intervals for the chosen replay behavior. A logical sparse stream need not allocate a giant zero-filled file. This is a deliberately lossy reconstruction, **not** restoration of discarded background noise.

**Decided:** On continuous replay of the reconstructed stream, stateful filters process the synthetic gaps and frequency-translation phase advances through their original-clock durations. Thus processing is deterministic but may differ from processing the discarded noise. Previously excluded RF activity cannot be recovered; revised burst thresholds cannot faithfully redo the original selection decision.

**Decided:** Keep the **detected RF burst interval** distinct from the **retained capture interval**. Retained IQ may include configurable pre/post padding to support filter context and timing acquisition.

**Decided:** A stage needing padding can construct a constant-zero `Frame<T>` with a logical length and original-clock start, then concatenate it with existing frames. The same mechanism represents missing intervals in sparse IQ replay. No physical zero-filled array is required, and no special gap storage type is mandated.

**Open implementation details:** Configurable padding amount and efficient handling of extremely long synthetic gaps. These do **not** reopen the agreed zero-frame/concatenation semantics.

## 4. Coordinates and time

### 4.1 Common clock

**Decided:** All SDR coordinates are expressed in the **original acquisition clock**, not renumbered at each processing stage. Use original-clock sample indices (intended C# representation: `long`) and a **rational original-sample stride** carried by each frame. The ambient acquisition context retains original sample rate, start time, and tuned frequency.

- Original IQ stride: 1.
- DC rejection, translation, FIR, and demodulation retain input stride.
- Decimation changes stride by the decimation factor.
- Timing recovery changes the **nominal** stride to the symbol interval expressed in original sample periods.

**Decided:** `Frame<T>.StartSample` anchors the first value to the original acquisition clock. Timing recovery can interpolate at fractional positions internally; a bit-slicer output is `Frame<bool>` anchored to its first recovered bit. Individual bit timestamps are not required. Nominal stride does not claim every recovered sampling instant is exactly equally spaced.

**Open implementation details:** Rational type and arithmetic, how fractional first-symbol positions are rounded or represented at the frame boundary, and how acquisition contexts are associated with sources/frames. These are details of an agreed model, not an invitation to replace original-clock coordinates.

**Deferred:** A separate operator for statistics on actual inter-symbol sampling intervals, recovered bitrate (e.g. distinguishing 40 kbps from 39.6 kbps), drift, and timing variation. Not required for the refactor; avoid preventing it.

### 4.2 FIR dependency range

**Decided:** The useful FIR concept is **which original samples influence an output**, not just group-delay compensation. A causal `N`-tap FIR output at input position `n` depends on `n-(N-1)` through `n` (for nonzero taps). Decimation changes output stride but preserves each selected output's FIR input dependency. Coordinates are not automatically shifted to compensate group delay.

**Decided:** Dependency information can guide burst padding and capture context; exact minimum end-to-end DSP input history is not a refactoring requirement.

**Decided:** Every `Frame<T>` carries a conservative original-clock **dependency bounding interval**, expressed as `FirstDependentSample` and `DependentSampleCount`. It also carries its own rational `SampleStride`. The interval covers all original input samples that may influence the frame; it does not claim every sample influences every output value. FIR stages can calculate finite dependencies from their taps.

**Decided:** For timing recovery, dependency begins at the start of the processing burst and extends through the last input sample needed for the frame. This includes preamble used for timing acquisition, regardless of whether the preamble is included in the decoded packet. A tighter dependency boundary based on a future lock-quality metric is **deferred**, not part of this refactor.

**Open implementation detail:** Precise propagation of dependency bounding intervals through composite and stateful stages; do not reopen the requirement that all frames expose this metadata.

### 4.3 Distinct intervals

**Decided:** Distinguish:

- **Detected burst:** Energy-detected RF activity.
- **Retained capture:** Actual saved IQ interval, potentially with padding.
- **Packet:** First sync bit through final CRC bit, **excluding preamble**.
- **Processing interval:** Practical IQ context needed to decode the packet, approximated by the captured RF burst plus available padding. This is not claimed to be a mathematically minimal dependency interval.

**Decided:** The preamble is acquisition/warm-up context for timing recovery and may be incomplete or damaged. It is diagnostic, not part of the packet's identity or mandatory for packet acceptance.

**Decided:** A recognized sync word, plausible length, complete payload, and valid CRC suffice to accept a packet **even without a detected minimum preamble**. Current `PacketFramer.DecodeFrameFromBits()` gates sync search on `FindPreambleEnd()`; remove that dependency in the refactor while preserving preamble diagnostics and useful failed candidates.

**Open implementation details:** Half-open versus inclusive interval endpoints, and how to estimate packet end position from recovered symbols without mandatory per-bit timestamps. Non-SDR packet sources can use their own timestamps rather than invented SDR sample indices.

## 5. `Frame<T>` interchange

**Decided:** `Frame<T>` is conceptually **a time anchor plus a logical read-only sequence of `T`**. It does not promise that element `i` occurs at `StartSample + i`. Each frame carries its nominal rational original-clock stride where meaningful.

**Decided:** Expected element types include IQ, `float`, and `bool` (including segmentation/timing decisions and bit-slicer output).

**Decided:** A frame may contain raw data, be a logical window of another frame, concatenate multiple frames without mandatory copying, or represent a constant value (notably zero padding) over a logical length. All expose a common logical read-only sequence.

**Decided:** Every frame carries `StartSample`, `Values`, `FirstDependentSample`, `DependentSampleCount`, and rational `SampleStride`. Dependency metadata is an original-clock bounding interval, not a guarantee that every original sample in the interval contributed to every output.

**Decided:** Concrete `Frame<T>` subclasses are storage/implementation choices. A processing stage need not introduce its own frame subclass.

**Decided:** Downstream consumers control upstream retention with **leases on minimum original-clock sample indices**, not frame identities. Each consumer obtains a lease from its upstream `FrameSource<T>`, advances its minimum required sample index monotonically, and disposes the lease when finished. A source may reclaim data earlier than the minimum index across all active leases. Multiple consumers therefore have independent retention positions. Advancing a lease must **not invalidate outstanding `Frame<T>` views**.

**Open:** Mechanism ensuring backing storage survives outstanding views; interaction with pooled buffers; contiguous-span fast paths; composite indexing costs; rules for windowing/concatenating frames with gaps, overlaps, or different contexts; empty-frame behavior. Retention eligibility is distinct from physical buffer lifetime.

**Proposed:** Logical read-only access should not imply that backing storage is physically immutable or independently owned. Keep storage lifetime explicit rather than silently relying on array reuse.

## 6. Stateful processing and execution

**Decided:** Each processing stage may derive from `FrameSource<TOutput>`, accept one or more upstream `FrameSource<TInput>` instances through its constructor, and produce `Frame<TOutput>`. The concrete output frame subtype is an implementation choice. The pipeline is composed by connecting sources; sequential pull-style reading is the current design direction.

**Decided:** Frames are transport/data units; they are not inherently independent DSP computations. Processing must account for state across arbitrary frame boundaries. Each downstream stage can advance its upstream sample-index retention lease when its history requirements change.

| Stage | Example retained state |
|---|---|
| DC blocker | Previous input and filter output |
| Frequency translator | Oscillator phase |
| FIR/decimator | Filter history and decimation phase |
| Burst detector | Smoothing/hysteresis/active burst |
| Demodulator | Previous IQ sample |
| Timing recovery | Loop state |
| Preamble/sync | Partial matches |
| Packet framer | Partial packet |

**Open:** Exact `FrameSource<T>` read signature, synchronous versus asynchronous execution, backpressure, cancellation, branching implementation, error reporting, end-of-stream, and lifecycle reset rules at genuine acquisition discontinuities. Distinguish a known synthetic sparse gap from an unknown device clock discontinuity.

## 7. JSONL event model and replay

**Decided:** JSONL is both a **primary persistent event format** and a **source**. It contains events from different stages, not just decoded ARC packets. A run may start from live SDR, IQ replay, or selected stage events from JSONL, and writes a **new JSONL**. The input remains unchanged.

**Decided:** Replay selects events from a specific producing stage and resumes compatible downstream processing. Only event types containing sufficient data can serve as replay inputs; diagnostic-only events need not be replayable.

**Decided:** Packet observations preserve payload bytes losslessly and are independent of source (SDR, Si446x, etc.). RF measurements such as RSSI, SNR, CFO, estimated bitrate, timing variation, and deviation are **optional** and depend on source capabilities. Missing RF measurements are not errors. A non-SDR packet can have an absolute or source-specific timestamp without an original SDR clock.

**Decided:** Separate raw packet observations from later ARC interpretations so improved protocol analysis can produce a new derived JSONL without rewriting evidence.

**Proposed:** Carry source/capture provenance and correlations between observations and derived interpretations; treat JSONL as an observation stream rather than automatically serializing every IQ sample.

**Open:** Concrete event schema, stage identifiers, schema versioning, timestamp fields, correlation IDs, emission versus event-time ordering, and how multiple related outputs reference their source events.

## 8. Existing code and capability audit

**Existing (preliminary repository inventory, not a complete audit):**

| Component | Responsibility to review |
|---|---|
| `DecoderPipeline.cs` | Decoder orchestration, DC block, translation, FIR/decimation, per-burst decode |
| `GfskDemodulator.cs` | GFSK demodulation, CFO, Gardner timing recovery |
| `BurstSegmenter.cs` | RSSI-based burst segmentation |
| `PacketFramer.cs` | Preamble, sync, length, payload, CRC; preamble-gating limitation |
| `ArcPulse2FrameInfo.cs` | ARC-specific interpretation |
| `PacketModels.cs` | Packet and RF models |
| `IqFileLoader.cs` | CU8/CF32 input |
| `Capture.cs`, `Cf32Buffer.cs`, `Cf32FileWriter.cs` | Capture and storage |
| `LiveSurvey.cs`, `SampleProcessor.cs` | Live processing/survey |
| `UsbDeviceReset.cs` | Device recovery |
| `PacketSources/` | Alternative packet sources |

**Decided:** Preserve existing functional capabilities and useful diagnostics unless explicitly superseded. Keep unknown/invalid observations available for protocol investigation. Do not assume the current decoder's packet-recognition limitations are requirements.

**Open:** Complete method-by-method audit, existing test coverage, CLI and file-format compatibility, USB recovery integration, live survey behavior, and public API stability.

## 9. Remaining decisions, prioritized

The conceptual coordinate model, capture levels, sparse reconstruction, and JSONL-as-source model are **decided**. Do not keep relisting them as unresolved.

1. **`Frame<T>` remaining invariants and ownership:** Backing lifetime after lease advancement, pooling, composite views, fast access, edge cases. Frame metadata, zero frames, and index-based leases are decided.
2. **Stage contracts/lifecycle:** `FrameSource<T>` read API, reset/discontinuity behavior, execution. Stage composition and consumer retention leases are decided.
3. **Capture/manifest contracts:** File schemas, stage provenance, padding configuration, and long-gap performance. Zero-gap frames and concatenation are decided.
4. **JSONL contracts:** Replayable stage-event types, provenance, time and correlation schema.
5. **Packet source contract:** Hardware framing/CRC metadata and timestamp provenance.
6. **Coordinate implementation details:** Rational arithmetic, first-symbol rounding, interval endpoint convention, dependency propagation. Dependency metadata on every frame is decided.
7. **Execution and compatibility:** Streaming/backpressure, audit, tests, migration sequence.

## 10. Working and migration process

**Decided:** Work through design decisions before broad implementation. Keep this one authoritative architecture document updated. Do not create competing specifications.

**Proposed implementation sequence:** Audit existing behavior and capture regression fixtures; introduce foundational data/context models; extract stages incrementally; add capture/replay and JSONL contracts; integrate hardware packet sources; migrate live survey and utilities; remove superseded paths only after parity tests.

**Instructions to coding agents:** Implement **Decided** requirements; do not silently settle **Open** questions; label **Proposed** alternatives as such; leave **Deferred** enhancements out of scope. Preserve observable behavior unless a deliberate change (such as removing mandatory preamble gating) is specified. Prefer small, reviewable, tested changes.

## Sources

- Repository: https://github.com/aseanwatson/SDRDSP
- Preliminary code review: `SDRDSP/DecoderPipeline.cs` and `SDRDSP/PacketFramer.cs` on `master` (repository state inspected during architecture discussion).
