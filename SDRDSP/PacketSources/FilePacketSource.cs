using System.Runtime.CompilerServices;

namespace SDRDSP.PacketSources;

/// <summary>
/// Decodes packets from a single offline <c>.cu8</c> or <c>.cf32</c> IQ capture file.
/// </summary>
public sealed class FilePacketSource : IPacketSource
{
    private readonly string _path;
    private readonly DecoderOptions _options;
    private readonly TextWriter? _log;
    private readonly DecoderPipeline _pipeline = new();

    /// <summary>
    /// Initializes a new file-backed packet source for <paramref name="path"/>.
    /// </summary>
    public FilePacketSource(string path, DecoderOptions options, TextWriter? log = null)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PacketSourceEvent> ReadPacketsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        bool isCu8 = _path.EndsWith(".cu8", StringComparison.OrdinalIgnoreCase);
        float[] iSamples;
        float[] qSamples;

        if (isCu8)
        {
            var (iArr, qArr, clips, maxAbs) = IqFileLoader.LoadCu8(_path);
            iSamples = iArr;
            qSamples = qArr;
            double clipPct = 100.0 * clips / Math.Max(1, iArr.Length * 2);
            _log?.WriteLine(
                $"Loaded CU8: {_path} ({iArr.Length:N0} samples, fs={_options.SampleRate / 1e6:F3} MS/s, " +
                $"offset={_options.OffsetHz / 1e3:+0.0;-0.0} kHz, clip={clipPct:F4}%, max|IQ|={maxAbs:F3})");
        }
        else
        {
            var (iArr, qArr, maxAbs) = IqFileLoader.LoadCf32(_path);
            iSamples = iArr;
            qSamples = qArr;
            _log?.WriteLine(
                $"Loaded CF32: {_path} ({iArr.Length:N0} samples, fs={_options.SampleRate / 1e6:F3} MS/s, max|IQ|={maxAbs:F3})");
        }

        DecoderResult result = await Task.Run(
            () => _pipeline.Process(iSamples, qSamples, _options, _log),
            cancellationToken);

        string kind = isCu8 ? "cu8" : "cf32";
        int inputRate = (int)Math.Round(_options.SampleRate);
        foreach (var pkt in result.Packets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new PacketSourceEvent(
                pkt,
                SourceKind: kind,
                SourcePath: _path,
                InputSampleRate: inputRate);
        }
    }
}
