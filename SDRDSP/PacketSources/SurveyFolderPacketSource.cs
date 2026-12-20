using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SDRDSP.PacketSources;

/// <summary>
/// Replays a survey folder by reading its JSONL index to locate each <c>.cu8</c> segment and its recorded <c>start_sample</c>,
/// then decoding each segment through <see cref="DecoderPipeline"/>.
/// </summary>
public sealed class SurveyFolderPacketSource : IPacketSource
{
    private readonly string _surveyDirectory;
    private readonly string _jsonlPath;
    private readonly DecoderOptions _options;
    private readonly TextWriter? _log;
    private readonly DecoderPipeline _pipeline = new();

    /// <summary>
    /// Initializes a new survey folder source reading <paramref name="jsonlPath"/> (defaults to <c>&lt;surveyDirectory&gt;/survey.jsonl</c>).
    /// </summary>
    public SurveyFolderPacketSource(
        string surveyDirectory,
        DecoderOptions options,
        string? jsonlPath = null,
        TextWriter? log = null)
    {
        _surveyDirectory = surveyDirectory ?? throw new ArgumentNullException(nameof(surveyDirectory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _jsonlPath = string.IsNullOrEmpty(jsonlPath)
            ? Path.Combine(surveyDirectory, "survey.jsonl")
            : jsonlPath;
        _log = log;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PacketSourceEvent> ReadPacketsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_jsonlPath))
            throw new FileNotFoundException($"Survey JSONL index not found: {_jsonlPath}", _jsonlPath);

        using var reader = new StreamReader(_jsonlPath);
        int seq = 0;
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;

            string? cu8File = root.TryGetProperty("cu8_file", out var fileEl) ? fileEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(cu8File))
                continue;

            string resolvedPath = File.Exists(cu8File)
                ? cu8File
                : Path.Combine(_surveyDirectory, Path.GetFileName(cu8File));
            if (!File.Exists(resolvedPath))
            {
                _log?.WriteLine($"  [skip] missing segment file: {cu8File}");
                continue;
            }

            long baseStartSample = 0;
            if (root.TryGetProperty("start_sample", out var ssEl) && ssEl.TryGetInt64(out long parsedStart))
                baseStartSample = parsedStart;

            DateTimeOffset? timestampUtc = null;
            if (root.TryGetProperty("timestamp", out var tsEl) &&
                tsEl.GetString() is string tsStr &&
                DateTimeOffset.TryParse(tsStr, out var parsedTs))
            {
                timestampUtc = parsedTs;
            }

            int inputRate = root.TryGetProperty("sample_rate", out var srEl) && srEl.TryGetInt32(out int parsedSr)
                ? parsedSr
                : (int)Math.Round(_options.SampleRate);
            int? tuneFreq = root.TryGetProperty("tune_freq_hz", out var tfEl) && tfEl.TryGetInt32(out int parsedTf)
                ? parsedTf
                : null;
            int? targetFreq = root.TryGetProperty("target_freq_hz", out var tgfEl) && tgfEl.TryGetInt32(out int parsedTgf)
                ? parsedTgf
                : null;

            double offsetHz = (tuneFreq.HasValue && targetFreq.HasValue)
                ? targetFreq.Value - tuneFreq.Value
                : _options.OffsetHz;

            var (iArr, qArr, _, _) = IqFileLoader.LoadCu8(resolvedPath);
            // Single-burst survey clips contain mostly signal with very little quiet floor;
            // use a permissive SNR gate when replaying them so the saved burst is always segmented.
            var segOptions = _options with
            {
                SampleRate = inputRate,
                OffsetHz = offsetHz,
                SkipDcAndTranslate = false,
                SnrOnDb = Math.Min(_options.SnrOnDb, -10.0),
                SnrOffDb = Math.Min(_options.SnrOffDb, -15.0),
            };

            DecoderResult result = _pipeline.Process(iArr, qArr, segOptions);
            foreach (var pkt in result.Packets)
            {
                seq++;
                var reindexed = pkt with
                {
                    BurstIndex = seq,
                    StartSample = baseStartSample + pkt.StartSample,
                };
                yield return new PacketSourceEvent(
                    reindexed,
                    SourceKind: "survey",
                    SourcePath: resolvedPath,
                    TimestampUtc: timestampUtc,
                    InputSampleRate: inputRate,
                    TuneFrequencyHz: tuneFreq,
                    TargetFrequencyHz: targetFreq);
            }
        }
    }
}
