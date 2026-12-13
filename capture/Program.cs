using System.Globalization;
using System.Threading.Channels;
using SDRDSP;

if (args.Length != 2 ||
    !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
    seconds <= 0)
{
    Console.Error.WriteLine("Usage: capture.exe <output.cf32> <duration-seconds>");
    return 2;
}

try
{
    Channel<Cf32Buffer> channel = Channel.CreateBounded<Cf32Buffer>(new BoundedChannelOptions(32)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    Task fileTask = Cf32FileWriter.WriteAsync(args[0], channel);
    if (fileTask.IsCompleted)
        await fileTask;
    Task captureTask = Task.Run(() => Capture.ToChannel(channel.Writer, (long)seconds * Capture.SampleRate));
    try
    {
        await Task.WhenAll(fileTask, captureTask);
    }
    catch
    {
        if (fileTask.IsFaulted)
            await fileTask;
        throw;
    }
    Console.WriteLine($"Captured {seconds} second(s) to {args[0]}.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Capture failed: {ex.Message}");
    return 1;
}
