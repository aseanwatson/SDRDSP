# SDRDSP Refactoring Architecture

**Status:** Working specification  
**Repository:** https://github.com/aseanwatson/SDRDSP  
**Language:** C# / .NET

## 1. Scope and status

Refactor SDRDSP into reusable acquisition, DSP, packet-framing, and protocol-analysis components. Immediate application: Rollease Acmeda ARC Pulse2, without coupling generic DSP to ARC.

- **Decided:** Agreed requirement or behavior.
- **Open:** Actual unresolved design/implementation contract.
- **Proposed:** Recommendation, not accepted.
- **Deferred:** Deliberately outside this refactor.
- **Existing:** Current behavior to audit, preserve, or intentionally replace.

This file is the authoritative working architecture. Do not silently turn open questions into decisions.

### Governing principle: architectural flexibility is not implementation scope

**Decided:** **Just because the architecture supports something elegantly does not mean it must be implemented.** Acknowledge the flexibility a design buys, but exercise an option only when an explicit current requirement calls for it. Architectural extensibility is not an implementation backlog.

Classify capabilities separately:

- **Required now:** Necessary to deliver the agreed refactoring and preserve required behavior.
- **Supported by design:** A natural future extension; no implementation work is implied.
- **Deferred:** Explicitly out of scope for this refactoring.

Do not build generic operators, generalized frameworks, alternative algorithms, or additional integrations simply because they fit the abstraction. Implement the smallest concrete mechanism that serves an actual pipeline requirement, while avoiding gratuitous barriers to later extensions. Coding agents must not treat examples of possible operators as a to-do list.

## 2. Pipeline and input sources

### 2.1 SDR stages

**Decided:** Stages in order:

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
12. ARC Pulse2 packet interpretation

**Decided:** ARC interpretation accepts packet payloads, independently of acquisition. Inputs may originate from the SDR pipeline, Si446x or other packet receivers, or replayed packet observations. Hardware packet sources bypass SDR-specific processing.

### 2.2 IQ acquisition

**Decided:** Sources include live SDR, a continuous IQ capture with manifest, and multiple IQ segments aligned by their original-clock start indices and superimposed into a logical stream. Segments ordinarily do not overlap.

**Decided:** Every IQ capture, continuous or sparse, has mandatory acquisition context:

- Tuned center frequency (`CenterFrequencyHz`).
- Absolute start time (`StartTime`) corresponding to original sample index zero.
- Original sample rate (`SampleRateHz`).

Sparse segments additionally have original-clock starting indices. Nominal time of original sample `n` is `StartTime + n / SampleRateHz`. Processing frequency translation is distinct from the tuned frequency.

**Decided:** The capture manifest and JSONL event stream share one model: a **preamble record** describes acquisition context, the pipeline stages and their configurations, and stage identifiers. Subsequent records are **stage-emitted events**. When a stage persists frame data, its event references a binary attachment (`cf32`, `f32`, etc.) and carries complete `Frame<T>` metadata: start index, count, rational stride, and dependency interval. The binary attachment holds sample values rather than repeating them in JSON. Replay selects a producing stage and reads its frame events/attachments or packet events as appropriate.

**Open implementation details:** Exact JSONL schema/version, binary layout (endianness and IQ ordering), file references, multi-frame attachments, incomplete writes, handling rare overlap, inconsistent manifests, or non-integral segment alignment. Do not restrict the format to only current CU8/CF32 input formats; implement only formats needed by actual stages.

## 3. Capture levels and sparse reconstruction

### 3.1 Capture points

**Decided:** Support three main persistence levels:

| Level | Use | Replay possibilities |
|---|---|---|
| Burst-selected **original IQ** | Save disk while retaining broad RF/DSP flexibility | Revisit DC block, translation, FIR, decimation, demodulation, timing, framing, ARC interpretation |
| **Post-decimation IQ** | Smaller DSP checkpoint | Revisit downstream stages; cannot recover filtered-out information |
| **Packet observations** | Efficient ARC investigation, including Si446x | Reinterpret protocol, but cannot recover missing RF evidence |

**Decided:** Capture **selection** and **capture stage** are independent. A detector operating on processed IQ can select original unprocessed IQ intervals for storage. Alternatively, capture post-decimation samples. A replayable capture identifies its tap stage and prior processing parameters.

### 3.2 Sparse replay and padding

**Decided:** Reconstruct a logical original-clock IQ stream by placing retained segments at their recorded positions and representing missing intervals with synthetic **zeros**. This does not recreate discarded background noise. Previously excluded RF signals cannot be recovered; rerunning burst thresholds cannot faithfully reconstruct the original selection.

**Decided:** A stage needing zero padding can construct a constant-zero `Frame<T>` of the required logical length and concatenate it with existing frames. No giant zero-filled allocation or special gap representation is required. The same mechanism represents gaps in sparse replay.

**Decided:** During continuous replay, DSP state evolves through the synthetic zeros and frequency-translation phase advances through the elapsed original-clock interval. This is deterministic but need not match processing discarded background noise.

**Decided:** Keep the detected RF burst interval distinct from the retained capture interval. Retained data may include configurable pre/post padding.

**Open implementation details:** Padding amount/policy and efficient processing of extremely long synthetic gaps, without changing the decided semantics.

## 4. Original-clock coordinates and dependencies

### 4.1 Coordinates and stride

**Decided:** All SDR sample coordinates refer to the **original acquisition clock**. Frame start indices are intended as `long`. Each frame carries a **rational original-sample stride**; ambient acquisition context supplies absolute start time, original sample rate, and tuned frequency.

- Original IQ stride: 1.
- DC rejection, translation, FIR, and demodulation retain stride.
- Decimation changes stride by its factor.
- Timing recovery changes **nominal** stride to the symbol interval expressed in original sample periods.

**Decided:** Timing recovery may interpolate at fractional positions internally. The bit slicer produces `Frame<bool>` anchored to the first recovered bit. Individual bit timestamps are not required. Nominal stride does not imply every actual recovered sampling instant is equally spaced.

**Open implementation details:** Rational numeric representation, rounding or representing the first symbol's fractional position, and association of acquisition context with sources and frames.

**Deferred:** A future operator may analyze actual inter-symbol sampling intervals, recovered bitrate (such as 40 versus 39.6 kbps), drift, and timing variation. Do not implement as part of this refactor.

### 4.2 Input dependency interval

**Decided:** Every `Frame<T>` carries `FirstDependentSample` and `DependentSampleCount`, defining a conservative **bounding interval of original acquisition samples** needed for the frame. This does not imply each sample in that interval contributes to every output.

**Decided (supersedes causal labeling):** For a **symmetric odd-length FIR**, output coordinates are **centered** on the input dependency window. A streaming implementation can compute causally once enough future input has arrived, but labels the output at the center of the contributing samples. For `N=2r+1` taps, an output at original-clock position `n` depends on `[n-r, n+r+1)` in original-clock half-open coordinates. For 101 taps and an output frame covering `[t,t+l)` at unit stride, its dependency bounding interval is `[t-50,t+l+50)`, containing `l+100` input samples. Decimation changes output stride but preserves each selected output's centered dependency. The FIR processing latency is distinct from the logical output coordinate.

**Decided:** Use **odd FIR tap counts** for this refactoring to avoid half-sample centers. Even-length FIR coordinate semantics are not required now.

**Decided:** Timing-recovery dependency begins at the **start of the processing burst** and extends through the last needed input. This includes preamble used for clock acquisition. Do not attempt to compute a mathematically minimal end-to-end processing interval in this refactor.

**Deferred:** A future lock-quality metric might justify a tighter timing-recovery dependency interval.

**Open implementation detail:** Propagating dependency bounding intervals through composite and stateful stages.

### 4.3 Distinct intervals and packet validity

**Decided:** Distinguish:

- **Detected burst:** Energy-detected RF activity.
- **Retained capture:** Saved IQ interval, potentially padded.
- **Packet:** First sync bit through the final CRC bit, excluding preamble.
- **Processing interval:** Practical IQ context for decoding, approximated by the burst plus available padding, not a mathematically minimal dependency.

**Decided:** Preamble is synchronization/warm-up context and a diagnostic, not a mandatory packet-validity condition. Valid sync, plausible length, complete payload, and valid CRC suffice for packet acceptance even if no minimum preamble is detected.

**Existing limitation to change:** `PacketFramer.DecodeFrameFromBits()` currently gates sync search on `FindPreambleEnd()`. Remove mandatory preamble gating while preserving preamble diagnostics and useful failed candidates.

**Decided:** Sample and interval ranges use half-open notation `[start,end)` with end excluded. **Open implementation detail:** Packet end-time estimation without per-bit timestamps. Non-SDR sources may provide hardware/host timestamps rather than invented SDR sample indices.

## 5. `Frame<T>` data contract

**Decided:** A frame is a time anchor plus a logical read-only sequence of values. It need not represent uniformly spaced actual observations. Required metadata:

| Field | Meaning |
|---|---|
| `StartSample` | Original-clock position of first value |
| `Values` | Logical read-only sequence of `T` |
| `Length` | `ushort` element count, from 0 through 65,535 |
| `SampleStride` | Rational nominal spacing in original sample periods |
| `FirstDependentSample` | First original sample in dependency bounding interval |
| `DependentSampleCount` | Number of original samples in that bounding interval |

**Decided:** Every `Frame<T>` has at most **65,535 elements**. `Length` is a `ushort` and counts logical values, not original-clock samples. This limit applies equally to raw, windowed, concatenated, constant, and computed frames. Any operation producing more than 65,535 elements must split its output into multiple frames; no larger composite-frame exception exists. Frame boundaries do not alter signal semantics.

**Decided:** Express frame extents as **start + length**, not stored start/end pairs. The nominal exclusive end coordinate is `StartSample + Length * SampleStride` (rational original-clock units). `FirstDependentSample` and `DependentSampleCount` remain `long`, because the original-sample dependency interval may exceed the frame's element count. For half-open dependency ranges, the exclusive end is `FirstDependentSample + DependentSampleCount`.

**Decided:** Element types include IQ, `float`, and `bool` (including burst/timing decisions and bit-slicer output).

**Decided:** Frames can be backed by raw data, windows into other frames, logical concatenation, or a constant value (especially zero) over a logical length. These need not copy/materialize data. Processing stages are **not** required to define unique `Frame<T>` subclasses; concrete representations are implementation choices.

**Decided:** `Concat` requires **exact coordinate adjacency** between its constituent frames at their applicable stride. Explicit constant-zero frames fill gaps; overlapping or misaligned frames are rejected rather than silently merged. This is a coordinate-continuity invariant, not a requirement to materialize data.

**Open:** Empty-frame behavior, differing-context validation, efficient composite indexing and contiguous access, and backing-buffer ownership/lifetime.

## 6. Frame operators and allocation policy

### 6.1 Explicit logical operators

**Decided direction:** Prefer explicit logical views and explicit materialization to implicit copying. A small reusable layer of low-level frame operations is an architectural option, not a mandate to implement a full operator library. Implement only operators needed by actual pipeline stages.

| Candidate operator | Meaning | Expected copying |
|---|---|---|
| `Window(start, count)` | Logical subrange, preserving original-clock alignment and dependency metadata | No |
| `Concat(frames)` | Logical concatenation of frames | No |
| `Constant(value, count)` | Constant-valued logical frame, including zero padding/gaps | No |
| `Select(transform)` | Computed view applying a transform to values | No upfront sample copy; may recompute on access |
| `Materialize()` / `ToArrayFrame()` / `ToList()` | Explicitly store values in owned contiguous/list storage | Yes |

**Proposed:** These are illustrative operator names, not settled APIs. `Select` must not be assumed appropriate for stateful transforms or expensive repeated random access. Window/concat operations must preserve or conservatively recompute frame dependency intervals and original-clock coordinates.

### 6.2 Stream-level operators

**Decided direction:** Keep frame-view operations conceptually separate from streaming state and retention operations on `FrameSource<T>`. This separation does not require a general-purpose stream-operator framework.

**Supported by design, not required:** Potential operators include `CircularBuffer(capacity)`, `Retain`, `FanOut`, and `Queue`. Implement only when a concrete stage needs them.

An explicit circular-buffer operator can maintain bounded history across pushed frames and expose logical windows crossing frame boundaries. It may copy incoming samples into reusable storage, but must not overwrite data still referenced by outstanding views. It should coordinate upstream retention leases using original-clock sample indices.

**Open:** Whether circular buffering is itself a `FrameSource<T>` stage, an internal reusable component, or both; API shape, how it interacts with frame leases and backing ownership, and whether stages can request arbitrary windows.

### 6.3 Performance priorities

**Decided direction:** Optimize first for **avoiding unnecessary sample copies and intermediate materialization**, not for zero allocations of small metadata objects. Allow ordinary short-lived managed allocations for frame descriptors, events, and views. Be cautious with repeated LOH allocations and Gen2 pressure; measure before introducing elaborate pooling.

**Proposed implementation approaches:** Frequency translation may be a computed view if oscillator phase derives from original-clock position; FIR/decimation may use circular history and materialize only decimated outputs; demodulation/timing recovery may use sequential state and materialized outputs. These are examples, **not mandated stage implementations**.

**Open:** Actual performance budget and benchmarks, contiguous access contracts, output-buffer ownership, and whether repeated computed-view access costs more than materialization for particular stages.

## 7. Push pipeline, ownership, and retention

### 7.1 Stage composition and delivery

**Decided:** Processing stages can derive from `FrameSource<TOutput>` and accept upstream `FrameSource<TInput>` instances through their constructors. Each produces `Frame<TOutput>` without requiring a unique output-frame subclass.

**Decided (updated):** **Push-based delivery** is the pipeline execution model. Upstream stages notify/deliver frames to downstream consumers as they become available. The earlier sequential pull/read proposal is superseded. Stages maintain DSP state across arbitrary frame boundaries. Offline replay may adapt its input to the same push pipeline.

**Open:** Exact push subscription/delivery API, synchronous versus asynchronous dispatch, downstream queues, fan-out, cancellation, completion, and error handling. Do not treat a callback on the SDR acquisition thread as an acceptable place for arbitrary blocking DSP work.

### 7.2 Retention leases

**Decided:** Downstream consumers hold upstream retention leases keyed to **minimum original-clock sample indices**, not frame identities. Each consumer advances its minimum retained index monotonically and disposes the lease when finished. Upstream data earlier than the minimum across all active leases becomes eligible for reclamation.

**Decided:** Advancing a lease cannot invalidate an outstanding `Frame<T>` view. Retention eligibility and actual backing-buffer lifetime are distinct. Multiple downstream consumers have independent leases.

**Open:** Whether delivered frames additionally require explicit ownership/leases, how shared windows/concatenations retain backing memory, pooling/reference counts, and when physical buffers may safely be reused. Push delivery does **not** itself settle memory ownership.

### 7.3 Live SDR overflow

**Decided:** Live SDR produces samples at its configured fixed rate and cannot be throttled by downstream backpressure without losing samples. Acquisition has a **configurable bounded capacity of `N` frames**.

**Decided:** **Drop newest** on saturation. Preserve already queued/retained frames. When no frame slot is available, the SDR acquisition path **stops filling new application frames until a slot becomes available**. The SDR hardware/driver still produces samples; incoming samples during this interval are **discarded/drained**, not buffered indefinitely and not treated as a paused sample clock. Once a slot is available, acquisition resumes constructing frames at the current original-clock position.

**Decided:** Report dropped-frame/sample counts and original-clock intervals; subsequent frames retain their true original-clock coordinates, so downstream stages see a discontinuity and do not silently treat them as adjacent. The mechanism for counting partial discarded intervals precisely is an implementation detail.

**Decided:** If loss occurs too frequently, the operator should configure a lower sample rate.

**Deferred:** Automatic/dynamic SDR sample-rate adaptation based on overflow is outside this refactor.

**Open implementation details:** Exact slot ownership, how dropped intervals are surfaced to downstream stages, how stateful stages reset on genuine discontinuities, and how hardware/driver overruns are distinguished from intentional application-level drops.

## 8. JSONL events and replay

**Decided:** JSONL is both a **primary persistent event format** and a **source**. It contains events from different stages, not only decoded packets. A run may begin with live SDR, IQ replay, or selected stage events from JSONL and writes a **new JSONL**. The source remains unchanged.

**Decided:** Replay selects events from one producing stage and resumes compatible downstream processing. Only events carrying sufficient input data are replayable; diagnostic-only events need not be.

**Decided:** Packet observations preserve payload bytes losslessly and are independent of source (SDR, Si446x, etc.). RF diagnostics (RSSI, SNR, CFO, estimated bitrate, timing variation, deviation) are optional according to source capability. Missing fields are not errors. Hardware packet timestamps need not pretend to use the SDR original clock.

**Decided:** Preserve original packet observations separately from derived ARC interpretations so protocol reinterpretation creates a new JSONL without rewriting evidence.

**Proposed:** Include provenance linking derived observations to original sources/events, and avoid serializing every intermediate IQ sample as JSONL by default.

**Open:** Concrete event schema, stage identifiers, schema versioning, timestamp fields, correlation IDs, event-time versus emission ordering, and replayable-event contracts.

## 9. Existing code and audit

**Existing, preliminary inventory (not a comprehensive audit):**

| Component | Area to review |
|---|---|
| `DecoderPipeline.cs` | Orchestration, DC block, translation, FIR/decimation, per-burst decode |
| `GfskDemodulator.cs` | GFSK, CFO, Gardner timing recovery |
| `BurstSegmenter.cs` | RSSI segmentation |
| `PacketFramer.cs` | Preamble/sync/length/payload/CRC, preamble gating |
| `ArcPulse2FrameInfo.cs` | ARC interpretation |
| `PacketModels.cs` | Packet/RF data models |
| `IqFileLoader.cs` | CU8/CF32 loading |
| `Capture.cs`, `Cf32Buffer.cs`, `Cf32FileWriter.cs` | Capture and storage |
| `LiveSurvey.cs`, `SampleProcessor.cs` | Live processing/survey |
| `UsbDeviceReset.cs` | Device recovery |
| `PacketSources/` | Alternative packet inputs |

**Decided:** Preserve useful existing functionality and diagnostics unless deliberately superseded; keep invalid/unknown observations available for investigation.

**Open:** Full repository audit, tests/regression fixtures, command-line and file compatibility, live survey behavior, USB recovery integration, and public API stability.

## 10. Remaining decisions, prioritized

The original-clock coordinate model, rational stride, frame dependency metadata, zero frames, three capture levels, sparse reconstruction, JSONL replay, **push delivery**, **sample-index retention leases**, and **drop-newest live SDR policy** are decided. Do not repeatedly list them as unresolved.

1. **Frame operators and push/ownership contracts:** Explicit window/concat/materialization API, circular-buffer lifetime, delivery and fan-out API, queue ownership, outstanding frame-view lifetime, backing-buffer reclamation.
2. **Stateful stage lifecycle:** Discontinuities, reset, completion, errors, cancellation.
3. **`Frame<T>` edge cases:** Empty-frame behavior, context compatibility, composite performance; strict adjacency, explicit zero padding, and the 65,535-element limit with splitting are decided.
4. **Capture/manifest contracts:** Precise JSONL/binary serialization, validation, padding policy, long-gap efficiency. Preamble + stage events + frame attachments are decided.
5. **JSONL contracts:** Replayable event schemas, source correlation and timestamps.
6. **Coordinate implementation details:** Rational type, first-symbol rounding, centered dependency propagation. Half-open endpoints and odd-tap centered FIR are decided.
7. **Migration and compatibility:** Audit, regression tests, phased implementation.

## 11. Working and migration process

**Decided:** Maintain one authoritative architecture document. Work through decisions before broad implementation; do not create competing specifications.

**Proposed sequence:** Audit existing behavior and establish capture-based regression fixtures; introduce foundational frames/context and explicit frame operators; extract stages incrementally; implement push delivery/ownership and capture/replay; add JSONL contracts and hardware packet sources; migrate live survey/utilities; remove superseded paths after parity testing.

**Instructions for coding agents:** Treat **Decided** as agreed behavior, but distinguish **Required now** from **Supported by design**; the latter is not an implementation task. Treat **Open** as questions to surface, **Proposed** as nonbinding, and **Deferred** as out of scope. Do not silently reintroduce pull scheduling, mandatory preamble gating, or unbounded SDR buffering. Prefer small, reviewable changes with tests.

## Sources

- Repository: https://github.com/aseanwatson/SDRDSP
- Preliminary review: `SDRDSP/DecoderPipeline.cs` and `SDRDSP/PacketFramer.cs` on `master` during architecture discussion.
