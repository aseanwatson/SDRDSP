using System.Globalization;
using System.Text.Json;
using SDRDSP;
using SDRDSP.PacketSources;

string? inputPath = null;
string? surveyDir = null;
string? jsonlPath = null;
string outDir = "survey";
bool liveMode = false;
double? gainDb = 30.0;
bool useAgc = false;
int ppm = 0;
int freqHz = Capture.CenterFrequency;
double durationSeconds = 0.0;
double maxBurstMs = 500.0;
double? sampleRate = null;
double? offsetHz = null;
int decimation = 5;
double symbolRate = 40_000.0;
double deviationHz = 20_000.0;
double lpfCutoffHz = 50_000.0;
int lpfTaps = 129;
double snrOnDb = 15.0;
double snrOffDb = 10.0;
double gardnerBw = 0.03;
string expectedSync = "2DD42DD4";
bool verbose = false;
bool skipPreprocess = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--live":
            liveMode = true;
            break;
        case "--out-dir" when i + 1 < args.Length:
            outDir = args[++i];
            break;
        case "--gain" when i + 1 < args.Length:
            gainDb = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--agc":
            useAgc = true;
            break;
        case "--ppm" when i + 1 < args.Length:
            ppm = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--freq-hz" when i + 1 < args.Length:
            freqHz = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--duration" when i + 1 < args.Length:
            durationSeconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--max-burst-ms" when i + 1 < args.Length:
            maxBurstMs = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--input" when i + 1 < args.Length:
            inputPath = args[++i];
            break;
        case "--survey-dir" when i + 1 < args.Length:
            surveyDir = args[++i];
            break;
        case "--jsonl" when i + 1 < args.Length:
            jsonlPath = args[++i];
            break;
        case "--sample-rate" when i + 1 < args.Length:
            sampleRate = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--offset-hz" when i + 1 < args.Length:
            offsetHz = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--decimation" when i + 1 < args.Length:
            decimation = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--symbol-rate" when i + 1 < args.Length:
            symbolRate = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--deviation-hz" when i + 1 < args.Length:
            deviationHz = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--lpf-cutoff-hz" when i + 1 < args.Length:
            lpfCutoffHz = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--lpf-taps" when i + 1 < args.Length:
            lpfTaps = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--snr-on-db" when i + 1 < args.Length:
            snrOnDb = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--snr-off-db" when i + 1 < args.Length:
            snrOffDb = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--gardner-bw" when i + 1 < args.Length:
            gardnerBw = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--expected-sync" when i + 1 < args.Length:
            expectedSync = args[++i];
            break;
        case "-v" or "--verbose":
            verbose = true;
            break;
        case "--preprocessed":
            skipPreprocess = true;
            break;
        case "-h" or "--help":
            PrintUsage();
            return 0;
        default:
            if (inputPath is null && !args[i].StartsWith('-'))
                inputPath = args[i];
            else
            {
                Console.Error.WriteLine($"Unknown argument: {args[i]}");
                PrintUsage();
                return 2;
            }
            break;
    }
}

if (liveMode)
{
    double liveRate = sampleRate ?? 1_600_000.0;
    double liveOffset = offsetHz ?? 250_000.0;
    string liveJsonl = string.IsNullOrEmpty(jsonlPath) ? Path.Combine(outDir, "survey.jsonl") : jsonlPath;

    var surveyOptions = new SurveyOptions
    {
        OutputDirectory = outDir,
        JsonlPath = liveJsonl,
        CenterFrequencyHz = freqHz,
        SampleRate = (int)Math.Round(liveRate),
        OffsetHz = (int)Math.Round(liveOffset),
        GainDb = useAgc ? null : gainDb,
        FrequencyCorrectionPpm = ppm,
        MaxBurstMs = maxBurstMs,
        DurationSeconds = durationSeconds,
        Decoder = new DecoderOptions
        {
            SampleRate = liveRate,
            OffsetHz = liveOffset,
            SkipDcAndTranslate = false,
            LpfTaps = lpfTaps,
            LpfCutoffHz = lpfCutoffHz,
            Decimation = decimation,
            SymbolRate = symbolRate,
            DeviationHz = deviationHz,
            SnrOnDb = snrOnDb,
            SnrOffDb = snrOffDb,
            PadMs = 0.5,
            GardnerLoopBw = gardnerBw,
            ExpectedSyncHex = expectedSync,
            Verbose = verbose,
        },
    };

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        Console.WriteLine("Stopping survey...");
        cts.Cancel();
    };

    Console.WriteLine("Press Ctrl+C to stop live RF survey.");
    LiveSurvey.Run(surveyOptions, cts.Token, Console.Out);
    return 0;
}

if (!string.IsNullOrEmpty(surveyDir))
{
    string indexJsonl = string.IsNullOrEmpty(jsonlPath) || Path.GetFullPath(jsonlPath) == Path.GetFullPath(Path.Combine(surveyDir, "survey.jsonl"))
        ? Path.Combine(surveyDir, "survey.jsonl")
        : jsonlPath;
    var options = new DecoderOptions
    {
        SampleRate = sampleRate ?? 1_600_000.0,
        OffsetHz = offsetHz ?? 250_000.0,
        SkipDcAndTranslate = false,
        LpfTaps = lpfTaps,
        LpfCutoffHz = lpfCutoffHz,
        Decimation = decimation,
        SymbolRate = symbolRate,
        DeviationHz = deviationHz,
        SnrOnDb = snrOnDb,
        SnrOffDb = snrOffDb,
        GardnerLoopBw = gardnerBw,
        ExpectedSyncHex = expectedSync,
        Verbose = verbose,
    };

    var source = new SurveyFolderPacketSource(surveyDir, options, jsonlPath: indexJsonl, log: Console.Out);
    int count = 0;
    await foreach (var ev in source.ReadPacketsAsync())
    {
        count++;
        var p = ev.Packet;
        Console.WriteLine(
            $"  #{p.BurstIndex} sample={p.StartSample} rssi={p.Rf.PeakRssiDb:F1}dB " +
            $"sync={p.Raw.SyncWord}{(p.Raw.SyncMatchesExpected ? "*" : "")} " +
            $"crc={(p.Raw.CrcOk ? "OK" : "FAIL")} payload={p.Raw.PayloadHex}");
    }
    Console.WriteLine($"Replayed {count} packet(s) from {surveyDir}.");
    return 0;
}

if (string.IsNullOrEmpty(inputPath))
{
    PrintUsage();
    return 2;
}

if (!File.Exists(inputPath))
{
    Console.Error.WriteLine($"Input file not found: {inputPath}");
    return 1;
}

bool isCu8 = inputPath.EndsWith(".cu8", StringComparison.OrdinalIgnoreCase);
double effectiveRate = sampleRate ?? (isCu8 ? 1_600_000.0 : Capture.SampleRate);
double effectiveOffset = offsetHz ?? (isCu8 ? 250_000.0 : 0.0);
bool effectiveSkip = skipPreprocess || (!isCu8 && offsetHz is null);

var fileOptions = new DecoderOptions
{
    SampleRate = effectiveRate,
    OffsetHz = effectiveOffset,
    SkipDcAndTranslate = effectiveSkip,
    LpfTaps = lpfTaps,
    LpfCutoffHz = lpfCutoffHz,
    Decimation = decimation,
    SymbolRate = symbolRate,
    DeviationHz = deviationHz,
    SnrOnDb = snrOnDb,
    SnrOffDb = snrOffDb,
    GardnerLoopBw = gardnerBw,
    ExpectedSyncHex = expectedSync,
    Verbose = verbose,
};

IPacketSource fileSource = new FilePacketSource(inputPath, fileOptions, Console.Out);
StreamWriter? outWriter = !string.IsNullOrEmpty(jsonlPath) ? new StreamWriter(jsonlPath) : null;
try
{
    await foreach (var ev in fileSource.ReadPacketsAsync())
        outWriter?.WriteLine(JsonSerializer.Serialize(ev.Packet));
    if (outWriter is not null)
        Console.WriteLine($"Wrote JSONL to {jsonlPath}");
}
finally
{
    outWriter?.Dispose();
}

return 0;

static void PrintUsage()
{
    Console.Error.WriteLine("""
        Usage:
          decode <input.cf32|input.cu8> [options]
          decode --survey-dir <dir> [--jsonl <index.jsonl>] [options]
          decode --live [--out-dir <dir>] [--jsonl <path>] [options]

        Source options:
          --survey-dir <dir>       Replay a survey folder using its JSONL index to locate .cu8 segments
          --live                   Capture continuously from RTL-SDR via RtlSdrManager until Ctrl+C
          --out-dir <dir>          Directory for per-burst .cu8 files (default: survey)
          --gain <db>              Manual tuner gain in dB (default: 30)
          --agc                    Use tuner AGC instead of manual gain
          --ppm <n>                Frequency correction in ppm (default: 0)
          --freq-hz <hz>           Target RF center frequency (default: 433925000)
          --duration <sec>         Optional stop duration in seconds (default: 0 = unlimited)
          --max-burst-ms <ms>      Maximum single burst duration cap (default: 500)

        Common options:
          --jsonl <path>           Write decoded packets as JSONL
          --sample-rate <hz>       Input sample rate (default: 1000000 for .cf32, 1600000 for .cu8)
          --offset-hz <hz>         Off-center signal offset to shift to 0 (default: 0 for .cf32, 250000 for .cu8)
          --decimation <n>         Decimation factor after LPF (default: 5)
          --symbol-rate <hz>       Symbol/bit rate (default: 40000)
          --deviation-hz <hz>      2-GFSK peak deviation (default: 20000)
          --lpf-cutoff-hz <hz>     FIR LPF cutoff frequency (default: 50000)
          --lpf-taps <n>           FIR LPF tap count (default: 129)
          --snr-on-db <db>         RSSI burst start threshold above noise floor (default: 15)
          --snr-off-db <db>        RSSI burst end threshold above noise floor (default: 10)
          --gardner-bw <bw>        Gardner timing recovery loop bandwidth (default: 0.03)
          --expected-sync <hex>    Expected sync word for alignment/marking (default: 2DD42DD4)
          --preprocessed           Skip DC blocker and frequency translation
          -v, --verbose            Print per-burst DSP metrics (steps 7-9)
        """);
}
