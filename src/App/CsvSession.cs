using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Monitoring
{
    internal sealed class CsvSession : IDisposable, IAsyncDisposable
    {
        private const int QueueCapacity = 8;
        private const int ReadingCapacity = 1024;
        private const long FileCapacity = 64 * 1024 * 1024;
        private const string Header = "timestamp_utc,event,metric,device,source,value,unit,status,sampled_utc,detail\r\n";
        private const string SourceSeparator = " · ";
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
        private static readonly UTF8Encoding Encoding = new UTF8Encoding(true);
        private static readonly HashSet<string> SummaryMetrics = new(Metrics.Ids, StringComparer.Ordinal);
        private static readonly char[] QuotedCharacters = { ',', '"', '\r', '\n' };

        private readonly Channel<Batch> queue = Channel.CreateBounded<Batch>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });
        private readonly object producer = new();
        private readonly Task writer;
        private DateTime? lastSample;
        private bool accepting = true;
        private string error = "";

        public string Error => Volatile.Read(ref error);

        public CsvSession(string path)
        {
            writer = Task.Run(() => WriteFileAsync(path));
        }

        public void Sample(IReadOnlyDictionary<string, Reading> readings, DateTime now, string application = null)
        {
            lock (producer)
            {
                if (!accepting || Error.Length != 0) return;
                now = now.ToUniversalTime();
                if (lastSample.HasValue && now >= lastSample.Value && now - lastSample.Value < Interval) return;
                lastSample = now;
                if (readings.Count > ReadingCapacity)
                {
                    Fail("CSV 记录已停止，单次读数超过 1024 项。");
                    return;
                }
                Enqueue(new Batch(now, new Dictionary<string, Reading>(readings), application));
            }
        }

        public void Mark(DateTime now)
        {
            lock (producer)
            {
                if (accepting && Error.Length == 0) Enqueue(new Batch(now.ToUniversalTime(), null, null));
            }
        }

        private void Enqueue(Batch batch)
        {
            if (!queue.Writer.TryWrite(batch))
                Fail("CSV 记录已停止，磁盘写入跟不上采样。");
        }

        private void Fail(string message)
        {
            Interlocked.CompareExchange(ref error, message, "");
            queue.Writer.TryComplete();
        }

        private Task Complete()
        {
            lock (producer)
            {
                accepting = false;
                queue.Writer.TryComplete();
                return writer;
            }
        }

        public void Dispose() => Complete().GetAwaiter().GetResult();

        public ValueTask DisposeAsync() => new ValueTask(Complete());

        private async Task WriteFileAsync(string path)
        {
            try
            {
                path = Path.GetFullPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                byte[] header = Encoding.GetBytes(Header);
                byte[] bom = Encoding.GetPreamble();
                await file.WriteAsync(bom);
                await file.WriteAsync(header);
                await file.FlushAsync();
                long written = bom.Length + header.Length;
                await foreach (var batch in queue.Reader.ReadAllAsync())
                {
                    byte[] bytes = Encoding.GetBytes(Format(batch));
                    if (written + bytes.Length > FileCapacity)
                    {
                        Fail("CSV 记录已停止，文件已接近 64 MiB 上限。");
                        break;
                    }
                    await file.WriteAsync(bytes);
                    await file.FlushAsync();
                    written += bytes.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                Fail("CSV 记录写入失败 · " + ex.Message);
            }
            finally
            {
                queue.Writer.TryComplete();
                while (queue.Reader.TryRead(out _)) { }
            }
        }

        private static string Format(Batch batch)
        {
            string timestamp = batch.Timestamp.ToString("O", CultureInfo.InvariantCulture);
            if (batch.Readings == null) return timestamp + ",mark,,,,,,,," + "\r\n";

            var rows = new StringBuilder(4096);
            foreach (string metric in Metrics.Ids)
            {
                batch.Readings.TryGetValue(metric, out var reading);
                AppendReading(rows, timestamp, batch, metric, reading);
            }
            foreach (var pair in batch.Readings)
                if (!SummaryMetrics.Contains(pair.Key)) AppendReading(rows, timestamp, batch, pair.Key, pair.Value);
            return rows.ToString();
        }

        private static void AppendReading(StringBuilder rows, string timestamp, Batch batch, string metric, Reading reading)
        {
            double? value = reading?.At(batch.Timestamp);
            string status = value.HasValue ? "ok" : reading?.Value is double raw && double.IsFinite(raw) ? "stale" : "missing";
            string source = reading?.Source ?? "";
            string detail = value.HasValue && Metrics.IsLimit(metric) ? Metrics.LimitText((int)value.Value) : "";

            rows.Append(timestamp).Append(",sample,");
            AppendField(rows, metric);
            rows.Append(',');
            AppendField(rows, Device(metric, source, batch.Application));
            rows.Append(',');
            AppendField(rows, source);
            rows.Append(',').Append(value?.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            AppendField(rows, Metrics.Unit(metric));
            rows.Append(',').Append(status).Append(',')
                .Append(reading?.SampledUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)).Append(',');
            AppendField(rows, detail);
            rows.Append("\r\n");
        }

        private static string Device(string metric, string source, string application)
        {
            if (metric is "fps" or "lowFps") return application ?? "前台程序";
            if (metric == "ram") return "物理内存";
            int separator = source.IndexOf(SourceSeparator, StringComparison.Ordinal);
            if (separator > 0) return source[..separator];
            if (metric.StartsWith("gpu", StringComparison.Ordinal) || metric == "vram") return "GPU";
            return metric == "diskLoad" ? "物理磁盘" : "CPU";
        }

        private static void AppendField(StringBuilder row, string field)
        {
            if (field.IndexOfAny(QuotedCharacters) < 0)
            {
                row.Append(field);
                return;
            }
            row.Append('"').Append(field.Replace("\"", "\"\"")).Append('"');
        }

        private sealed record Batch(DateTime Timestamp, Dictionary<string, Reading> Readings, string Application);
    }
}
