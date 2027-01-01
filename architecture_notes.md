# SDRDSP Refactoring Architecture

**Status:** Draft / Architecture exploration  
**Repository:** https://github.com/aseanwatson/SDRDSP  
**Primary language:** C# / .NET

## 1. Purpose

Refactor SDRDSP into a modular signal-processing and packet-analysis system.

The architecture should support multiple acquisition sources, reusable DSP stages, independent packet decoding, and structured diagnostic output.

The immediate application is investigating the Rollease Acmeda ARC Pulse2 radio protocol, but the architecture should avoid unnecessarily coupling general-purpose DSP components to that protocol.

This document is the authoritative record of architectural requirements, decisions, proposals, and unresolved questions.

### Decision status

- **Decided:** Explicitly specified requirements or accepted architectural decisions.
- **Proposed:** Suggested approaches that have not been accepted.
- **Open:** Questions requiring further investigation or design.
- **Existing:** Capabilities or behavior identified in the current implementation.

Do not interpret proposed approaches as implementation requirements.

---

## 2. Architectural Principles

### 2.1 Separate acquisition, signal processing, and protocol interpretation

**Status: Decided**

The system should distinguish:

1. Signal acquisition
2. Digital signal processing
3. Packet framing and validation
4. Protocol-specific packet interpretation
5. Diagnostics and event reporting

Different input sources should be able to enter the processing system at appropriate stages.

For example, a hardware packet receiver may bypass the SDR processing pipeline entirely.

### 2.2 Support live and offline processing

**Status: Decided**

The architecture must support both live signal acquisition and processing previously recorded data.

The same downstream processing components should be reusable wherever possible.

### 2.3 Preserve diagnostic information

**Status: Proposed**

Intermediate processing results should remain observable.

This is particularly important because SDRDSP is used to investigate an incompletely understood radio protocol.

Unrecognized packets and unsuccessful decoding attempts may be as interesting as successfully decoded packets.

### 2.4 Avoid premature implementation decisions

**Status: Decided**

Architecture should be developed incrementally before undertaking substantial code changes.

The preferred workflow is:

1. Establish requirements.
2. Resolve architectural questions.
3. Audit the existing implementation.
4. Develop an incremental migration plan.
5. Implement and test changes in manageable phases.

---

## 3. Processing Architecture

### 3.1 SDR processing pipeline

**Status: Decided**

The intended processing stages, in order, are:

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
11. Packet handling:
    - Length
    - Payload
    - CRC validation
12. Protocol-specific packet analysis

The final stage currently analyzes ARC Pulse2 packets.

The packet analyzer should receive packet payloads rather than IQ samples or raw demodulated bits.

### 3.2 Hardware packet receiver path

**Status: Decided**

Packet data may originate from an Si446x receiver or potentially other receiver chips.

These sources should bypass the SDR-specific stages and feed the packet analysis system at the appropriate level.

The exact boundary between hardware packet reception, packet framing, and protocol analysis remains to be defined.

### 3.3 Previously captured packets

**Status: Decided**

Previously captured packet data should also be accepted as input.

This is distinct from replaying recorded IQ samples through the DSP pipeline.

### 3.4 Pipeline composition

**Status: Open**

Questions:

- How are processing stages connected?
- Are stages synchronous, asynchronous, or both?
- Are stages pull-based or push-based?
- Can stages have multiple outputs?
- Can processing branches operate independently?
- How are errors propagated?
- How is backpressure handled during live acquisition?
- Can stages be bypassed or replaced without modifying their neighbors?

No specific pipeline framework has been selected.

---

## 4. Signal Acquisition

### 4.1 Supported acquisition sources

**Status: Decided**

Signal acquisition must support three forms.

#### Live SDR

Read IQ samples directly from an SDR device.

#### Capture file with manifest

Read previously captured IQ samples from a file accompanied by metadata in a manifest.

#### Segment collection with manifest

Read multiple IQ-data segments described by a manifest.

Each segment has an associated start time.

The segments are aligned using their start times and superimposed to construct the logical signal.

### 4.2 Segment composition

**Status: Open**

The precise semantics of superimposing segments need definition.

Questions include:

- How are overlapping segments combined?
- Are overlapping IQ samples summed?
- How are gaps represented?
- Must all segments have the same sample rate?
- Must all segments have the same center frequency?
- What happens when segment start times do not align exactly with sample boundaries?
- How are conflicting or incomplete manifests handled?

### 4.3 Acquisition metadata

**Status: Proposed**

Potential metadata includes:

- Start time
- Sample rate
- Center frequency
- Frequency offset
- Sample format
- Device identity
- Gain settings
- Capture provenance

The required manifest schema has not been decided.

---

## 5. Time Representation

### 5.1 Primary time coordinate

**Status: Decided**

Time should be represented primarily using a sample index.

An ambient context supplies:

- Start time
- Sample rate

Absolute time can be derived from the sample index and context.

### 5.2 Sample coordinate domains

**Status: Open**

The pipeline changes sample rates.

For example:

- Acquisition operates at one sample rate.
- Decimation produces samples at another rate.
- Timing recovery produces symbol decisions.

The meaning of a sample index must remain unambiguous.

Possible approaches include:

1. Each stage has its own sample coordinate domain.
2. All stages reference original acquisition sample coordinates.
3. Frames carry explicit coordinate transformations.

No approach has been selected.

Important considerations:

- Decimation factors
- FIR group delay
- Timing-recovery offsets
- Fractional sample positions
- Alignment of events emitted by different stages

### 5.3 Discontinuities

**Status: Open**

The system needs defined behavior for:

- Missing samples
- Overlapping samples
- Capture boundaries
- Device resets
- Sample-rate changes
- Frequency changes
- Partial frames

It is not yet decided whether discontinuities should be represented through frame metadata, explicit events, or stage lifecycle operations.

---

## 6. Frame<T> Data Model

### 6.1 General abstraction

**Status: Decided**

The primary interchange representation should be:

`Frame<T>`

A frame contains:

- A starting sample number
- A logical read-only list of `T`

The frame represents an indexed sequence of samples or decisions.

### 6.2 Supported sample types

**Status: Decided**

Expected sample types include:

- IQ samples
- Floating-point samples
- Boolean samples

Boolean samples may represent segmentation decisions or timing decisions.

Other types may be introduced where appropriate.

### 6.3 Frame backing representations

**Status: Decided**

A frame must support three logical representations.

#### Raw data

A frame backed directly by sample data.

#### Window

A frame representing a window into another frame.

Windowing should not require copying the underlying samples.

#### Concatenation

A frame representing the logical concatenation of several frames.

Concatenation should not require materializing a new contiguous sample array.

All representations expose the same logical read-only sample interface.

### 6.4 Frame immutability

**Status: Proposed**

Frames should expose immutable logical contents.

However, logical immutability does not necessarily imply ownership of the underlying storage.

### 6.5 Ownership and lifetime

**Status: Open**

Questions:

- Who owns the underlying sample buffers?
- Can frames reference pooled arrays?
- How long must backing storage remain valid?
- Can frames outlive the processing stage that produced them?
- How does ownership work for windows?
- How does ownership work for concatenated frames?
- Are explicit leases or reference-counted buffers necessary?
- Can frames be retained by asynchronous consumers?

This is especially important for live SDR acquisition, where buffers may be reused.

### 6.6 Contiguous versus logical access

**Status: Open**

A logical read-only list supports indexing but does not guarantee contiguous memory.

Some DSP algorithms benefit from contiguous spans.

Questions:

- Should frames expose contiguous spans when available?
- Should algorithms operate directly on logical views?
- When is materialization acceptable?
- Should processing stages distinguish contiguous and composite frames?
- Is random-access performance acceptable for deeply nested windows and concatenations?

### 6.7 Frame invariants

**Status: Open**

Define:

- Whether empty frames are allowed
- Whether frames can contain gaps
- Whether concatenated frames must have adjacent sample indices
- Whether overlapping frames can be concatenated
- Whether sample indices are signed 64-bit integers
- Whether frames can span coordinate-domain changes

---

## 7. Stateful Processing

**Status: Open**

Frames are units of data interchange.

They are not necessarily independent processing units.

Several processing stages require state across frame boundaries.

Examples:

| Stage | Persistent state |
|---|---|
| DC blocker | Previous input and filter output |
| Frequency translation | Oscillator phase |
| FIR filter | Filter history |
| Decimation | Decimation phase |
| Burst detection | Threshold, smoothing, hysteresis, active burst |
| Demodulation | Previous complex sample |
| Timing recovery | Timing-loop state |
| Preamble recognition | Partial synchronization matches |
| Packet handling | Partially received packet |

Questions:

- What is the processing-stage interface?
- How is state initialized?
- How is state reset?
- How are discontinuities handled?
- How is end-of-stream handled?
- Can stages process frames of arbitrary sizes?
- Can stages process multiple independent streams?
- How are stage configurations changed?

A fundamental requirement to consider is that processing results should not depend on arbitrary input frame boundaries.

---

## 8. Demodulation and Symbol Processing

### 8.1 Demodulation

**Status: Decided**

Demodulation is a distinct processing stage.

The current implementation supports 2-GFSK demodulation.

### 8.2 Timing recovery

**Status: Decided**

Timing recovery follows demodulation.

### 8.3 Bit slicing

**Status: Decided**

Bit slicing follows timing recovery.

### 8.4 Symbol time coordinates

**Status: Open**

Recovered symbols may not correspond to uniformly spaced integer positions in the original IQ stream.

Questions:

- Should recovered symbols use `Frame<bool>`?
- Should symbol decisions carry individual timing information?
- Should timing recovery produce a new sample coordinate domain?
- How is symbol timing mapped back to the original acquisition?

### 8.5 Signal polarity

**Status: Existing**

The current decoder supports recognition of inverted signal polarity.

The refactored design should preserve this capability.

The responsible stage and representation of polarity information remain to be decided.

---

## 9. Packet Recognition and Framing

### 9.1 Preamble and synchronization

**Status: Decided**

Preamble/sync recognition is a distinct stage.

### 9.2 Bits to bytes

**Status: Decided**

Bits-to-bytes conversion follows preamble/sync recognition.

### 9.3 Packet handling

**Status: Decided**

Packet handling includes:

- Packet length
- Payload extraction
- CRC validation

### 9.4 Packet validity

**Status: Proposed**

The system should preserve information about:

- Successful packets
- CRC failures
- Unexpected sync words
- Truncated packets
- Unrecognized packets
- Failed synchronization attempts

This supports protocol investigation and debugging.

### 9.5 Hardware packet compatibility

**Status: Open**

Different receiver chips may provide different levels of packet processing.

For example, a receiver may already have performed:

- Sync recognition
- Length extraction
- CRC validation

The architecture should define how such inputs enter the packet-processing system without repeating work unnecessarily.

---

## 10. Protocol Analysis

### 10.1 ARC Pulse2 analyzer

**Status: Decided**

The final processing stage analyzes ARC Pulse2 packet payloads.

Its input should be packet payload data, independent of how that data was acquired.

### 10.2 Protocol independence

**Status: Proposed**

General packet framing and protocol-specific interpretation should remain separate.

This would allow additional packet analyzers to be introduced without changing the SDR pipeline.

### 10.3 Unknown packet preservation

**Status: Existing / Proposed**

The current implementation distinguishes recognized ARC packet information from unknown frame information.

The refactoring should preserve the ability to inspect payloads that do not match known protocol structures.

---

## 11. Events and JSONL

### 11.1 Event stream

**Status: Decided**

JSONL output should consist of events produced by different processing stages.

It should not be limited to final decoded packets.

### 11.2 Potential event types

**Status: Proposed**

Possible events include:

- Acquisition started
- Acquisition ended
- Acquisition discontinuity
- Burst detected
- Burst ended
- Signal-quality measurement
- Preamble detected
- Sync recognized
- Packet extracted
- CRC validated or failed
- ARC packet interpreted
- Processing error

This list is illustrative, not final.

### 11.3 Events versus pipeline data

**Status: Proposed**

Distinguish between:

**Pipeline data**

Intermediate sample frames passed between processing stages.

**Observations**

Structured events describing processing results.

JSONL would primarily serialize observations rather than every intermediate sample.

### 11.4 Event schema

**Status: Open**

Questions:

- How are event types identified?
- How are events versioned?
- How are events timestamped?
- How are related events correlated?
- How are burst identifiers assigned?
- How is acquisition provenance represented?
- How are errors represented?
- Should events include stage configuration?
- Should JSONL ordering reflect event time or emission order?

---

## 12. Existing SDRDSP Capabilities

**Status: Existing / Requires comprehensive audit**

The current repository includes the following components.

| Component | Responsibility |
|---|---|
| `DecoderPipeline.cs` | Orchestrates offline decoding and per-burst processing |
| `GfskDemodulator.cs` | GFSK demodulation and timing recovery |
| `BurstSegmenter.cs` | Signal burst detection |
| `PacketFramer.cs` | Preamble, synchronization, and packet framing |
| `ArcPulse2FrameInfo.cs` | ARC Pulse2 packet interpretation |
| `PacketModels.cs` | Packet and decoder data models |
| `IqFileLoader.cs` | IQ capture loading |
| `Capture.cs` | Capture functionality |
| `Cf32Buffer.cs` | CF32 sample buffering |
| `Cf32FileWriter.cs` | CF32 capture output |
| `LiveSurvey.cs` | Live signal surveying |
| `SampleProcessor.cs` | Sample processing |
| `UsbDeviceReset.cs` | USB device recovery |
| `PacketSources/` | Packet acquisition sources |

This inventory is based on the repository structure and a preliminary inspection of `DecoderPipeline.cs`.

It is not yet a comprehensive capability audit.

### 12.1 Existing decoder behavior to preserve

The current decoder includes:

- CU8 and CF32 IQ loading
- DC blocking
- Frequency translation
- FIR low-pass filtering
- Decimation
- RSSI-based burst segmentation
- GFSK demodulation
- CFO estimation
- Gardner timing recovery
- Bit slicing
- Preamble and sync recognition
- Polarity inversion handling
- Packet framing
- CRC-16 validation
- ARC Pulse2 payload interpretation
- Unknown-frame handling
- Signal-quality diagnostics

### 12.2 Supporting capabilities requiring review

The refactoring must account for:

- Live acquisition and surveying
- Capture recording
- Capture-file replay
- Hardware receiver packet sources
- USB device recovery
- Configuration and command-line behavior
- Diagnostic output
- Existing tests and regression coverage

These capabilities may live outside the core DSP pipeline.

### 12.3 Compatibility

**Status: Open**

Determine which existing interfaces, file formats, command-line options, and output schemas must remain compatible.

No compatibility policy has been established.

---

## 13. Cross-Cutting Architectural Questions

The following issues should be resolved before substantial implementation.

### 13.1 Time and coordinate mapping

How do sample indices retain their meaning across decimation, timing recovery, and packet decoding?

### 13.2 Frame ownership

How can windows and concatenated frames remain valid without unnecessary copying or unsafe buffer reuse?

### 13.3 Processing-stage lifecycle

How do stateful stages handle frame boundaries, resets, discontinuities, and end-of-stream?

### 13.4 Pipeline execution

How are stages composed, scheduled, and connected?

### 13.5 Diagnostic event model

How do stages emit structured events without coupling signal processing to JSON serialization?

### 13.6 Multiple acquisition paths

How do SDR, hardware packet receivers, captured IQ, and captured packets converge on shared processing components?

### 13.7 Performance

What are the acceptable tradeoffs among:

- Allocation overhead
- Copying
- Buffer pooling
- Random-access performance
- Streaming latency
- Implementation complexity

No performance targets have yet been established.

---

## 14. Proposed Design Sequence

**Status: Proposed**

Work through architectural questions in the following order.

1. Define time coordinates and sample domains.
2. Define `Frame<T>` semantics and invariants.
3. Resolve frame ownership and lifetime.
4. Define processing-stage interfaces and lifecycle.
5. Define discontinuity handling.
6. Define acquisition interfaces and manifest semantics.
7. Define packet and protocol-analysis interfaces.
8. Define diagnostic events and JSONL serialization.
9. Define pipeline composition and execution.
10. Audit existing functionality against the architecture.
11. Develop the migration plan.

This ordering is intended to resolve foundational abstractions before implementing dependent components.

---

## 15. Migration Strategy

**Status: Proposed**

Prefer incremental refactoring over replacing the existing implementation in one operation.

Potential phases:

1. Establish regression tests using existing captures.
2. Introduce foundational data types.
3. Introduce acquisition abstractions.
4. Extract individual DSP stages.
5. Introduce structured events.
6. Separate packet framing from protocol interpretation.
7. Integrate hardware packet sources.
8. Migrate live processing and capture utilities.
9. Remove superseded implementation paths.

Each phase should preserve observable decoding behavior unless a change is explicitly intended.

---

## 16. Decision Register

| Topic | Status | Decision |
|---|---|---|
| Multiple acquisition sources | Decided | Live SDR, capture file, segment manifest |
| Segment composition | Decided | Align and superimpose segments using start times |
| Primary time representation | Decided | Sample index with ambient start time and sample rate |
| Interchange abstraction | Decided | `Frame<T>` |
| Frame contents | Decided | Starting sample number and logical read-only list |
| Frame backing | Decided | Raw data, window, concatenation |
| Sample types | Decided | IQ, float, bool |
| SDR stage sequence | Decided | Acquisition through packet handling |
| ARC analyzer input | Decided | Packet payload |
| Hardware packet inputs | Decided | Si446x and potentially other receivers |
| Captured packet inputs | Decided | Supported |
| JSONL | Decided | Events emitted by multiple stages |
| Sample coordinate domains | Open | Not selected |
| Frame ownership | Open | Not selected |
| Stage lifecycle | Open | Not selected |
| Pipeline execution model | Open | Not selected |
| Discontinuity representation | Open | Not selected |
| Event schema | Open | Not selected |
| Manifest schema | Open | Not selected |
| Compatibility policy | Open | Not selected |

---

## 17. Instructions for AI-Assisted Development

This document records architectural intent.

When using GitHub Copilot or another coding agent:

1. Treat **Decided** items as requirements.
2. Treat **Proposed** items as suggestions, not requirements.
3. Do not independently resolve **Open** questions through implementation.
4. Identify conflicts between the architecture and existing code.
5. Preserve existing capabilities unless removal is explicitly approved.
6. Prefer small, reviewable changes.
7. Add regression tests before changing established decoding behavior.
8. Update this document when architectural decisions are made.
9. Avoid creating competing architectural specifications.
10. Distinguish observed behavior from assumptions.

The immediate objective is architectural refinement, not wholesale implementation.
