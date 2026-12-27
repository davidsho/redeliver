using System.Globalization;
using System.Text;

namespace Redeliver.Metrics;

/// <summary>
/// Writes metrics in the text format of Prometheus. It is a few lines, so it needs no package.
/// </summary>
public sealed class PrometheusText
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    private readonly StringBuilder _text = new();

    /// <summary>Adds a gauge that is 1 or 0.</summary>
    public void AddState(string name, string help, bool isTrue)
    {
        AddHeader(name, help, "gauge");
        AddLine($"{name} {(isTrue ? 1 : 0)}");
    }

    public void AddGauge(string name, string help, IEnumerable<ConsumerValue> values) =>
        AddValues(name, help, "gauge", values);

    public void AddCounter(string name, string help, IEnumerable<ConsumerValue> values) =>
        AddValues(name, help, "counter", values);

    public override string ToString() => _text.ToString();

    private void AddValues(string name, string help, string type, IEnumerable<ConsumerValue> values)
    {
        AddHeader(name, help, type);
        foreach (var (stream, consumer, value) in values)
        {
            AddLine(string.Create(
                CultureInfo.InvariantCulture,
                $$"""{{name}}{stream="{{Escape(stream)}}",consumer="{{Escape(consumer)}}"} {{value}}"""));
        }
    }

    private void AddHeader(string name, string help, string type)
    {
        AddLine($"# HELP {name} {help}");
        AddLine($"# TYPE {name} {type}");
    }

    /// <summary>The format ends each line with a line feed, on every system.</summary>
    private void AddLine(string line) => _text.Append(line).Append('\n');

    private static string Escape(string label) =>
        label
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}

/// <summary>What a metric says about one consumer.</summary>
public sealed record ConsumerValue(string Stream, string Consumer, long Value);
