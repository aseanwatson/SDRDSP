using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace SDRDSP.PacketSources;

/// <summary>
/// Streams decoded packets live from an RTL-SDR via <see cref="LiveSurvey"/>.
/// </summary>
public sealed class SdrLivePacketSource : IPacketSource
{
    private readonly SurveyOptions _options;
    private readonly TextWriter? _log;

    /// <summary>
    /// Initializes a new live RTL-SDR packet source using <paramref name="options"/>.
    /// </summary>
    public SdrLivePacketSource(SurveyOptions options, TextWriter? log = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PacketSourceEvent> ReadPacketsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateBounded<PacketSourceEvent>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        Task runner = Task.Run(() =>
        {
            Exception? failure = null;
            try
            {
                LiveSurvey.Run(_options, cancellationToken, _log, onRecord: record =>
                {
                    if (record.Raw is null || record.Frame is null)
                        return;
                    DateTimeOffset? ts = DateTimeOffset.TryParse(record.TimestampUtc, out var parsed)
                        ? parsed
                        : null;
                    var pkt = new DecodedPacket(
                        BurstIndex: 0,
                        StartSample: 0,
                        Rf: record.Rf,
                        Raw: record.Raw,
                        Frame: record.Frame);
                    var ev = new PacketSourceEvent(
                        pkt,
                        SourceKind: "sdr",
                        SourcePath: record.Cu8File,
                        TimestampUtc: ts,
                        InputSampleRate: record.SampleRate,
                        TuneFrequencyHz: record.TuneFrequencyHz,
                        TargetFrequencyHz: record.TargetFrequencyHz);
                    channel.Writer.WriteAsync(ev, cancellationToken).AsTask().GetAwaiter().GetResult();
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure = ex;
            }
            finally
            {
                channel.Writer.TryComplete(failure);
            }
        }, cancellationToken);

        await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken))
            yield return ev;

        await runner;
    }
}
