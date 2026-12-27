using System.Globalization;
using LMSupply;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Writes what loading a local model is doing, one line at a time: the first use of a model downloads gigabytes, and a program
/// that says nothing for minutes looks hung. A model that is already here loads without a line.
/// </summary>
/// <remarks>Reports arrive on the thread that downloads, many a second; a line is written when a file starts and every ten seconds.</remarks>
internal sealed class LocalModelProgress(TextWriter output, TimeProvider? time = null) : IProgress<DownloadProgress>
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private string? _file;
    private long _written;

    public void Report(DownloadProgress value)
    {
        lock (_lock)
        {
            if (value.Phase == DownloadPhase.Loading && _file is not null)
            {
                output.WriteLine("Loading the local model ...");
                _file = null;
                return;
            }

            // A cached file is reported complete without ever being under way.
            if (value.Phase != DownloadPhase.Downloading)
            {
                return;
            }

            if (!string.Equals(_file, value.FileName, StringComparison.Ordinal))
            {
                _file = value.FileName;
                _written = _time.GetTimestamp();
                output.WriteLine($"Downloading {value.FileName}{(value.TotalBytes > 0 ? $" ({Size(value.TotalBytes)})" : string.Empty)} for local inference; this happens once ...");
            }
            else if (_time.GetElapsedTime(_written) >= Every)
            {
                _written = _time.GetTimestamp();
                output.WriteLine(value.TotalBytes > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"  {value.PercentComplete:F0} % of {Size(value.TotalBytes)}")
                    : $"  {Size(value.BytesDownloaded)}");
            }
        }
    }

    /// <summary>A size for people: GB with one decimal from a gigabyte up, whole MB below.</summary>
    internal static string Size(long bytes) => bytes >= 1_000_000_000
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e9:F1} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, bytes / 1_000_000)} MB");
}
