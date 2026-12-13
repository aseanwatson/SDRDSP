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
