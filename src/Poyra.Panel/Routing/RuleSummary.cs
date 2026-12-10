using System.Globalization;
using System.Text.Json;

namespace Poyra.Panel.Routing;

/// <summary>Kural belgesinin okunur tek satırı: "Tutar en az 1.000,00 ₺ ise → Demo POS".</summary>
public sealed record RuleLine(string Name, string Condition, string Target);

/// <summary>
/// Yayındaki kural belgesini (JSON) operasyon ekibinin okuyacağı cümlelere çevirir.
/// Yalnız GÖRÜNTÜLEME içindir; bilinmeyen alan ya da biçim görülürse ham değer yazılır,
/// istisna fırlatılmaz. Kaynak gerçek her zaman JSON'dur (sayfada "Gelişmiş" altında).
/// </summary>
public static class RuleSummary
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static IReadOnlyList<RuleLine> Describe(JsonElement document)
    {
        var lines = new List<RuleLine>();
        try
        {
            if (document.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            {
                foreach (var rule in rules.EnumerateArray())
                {
                    var name = Str(rule, "name") ?? "Adsız kural";
                    var condition = rule.TryGetProperty("when", out var when) ? DescribeWhen(when) : "Her işlemde";
                    lines.Add(new RuleLine(name, condition, DescribeTarget(rule)));
                }
            }

            var fallback = DescribeTarget(document);
            lines.Add(new RuleLine("Hiçbir kural eşleşmezse", "Diğer tüm işlemler", fallback));
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
        {
            // Beklenmeyen biçim: özet yerine yalnız JSON görünür
            return [];
        }

        return lines;
    }

    public static string StrategyLabel(string? strategy)
        => RuleBuilderModel.Strategies.FirstOrDefault(s => s.Value == strategy).Label ?? strategy ?? "";

    private static string DescribeTarget(JsonElement element)
    {
        var parts = new List<string>();
        foreach (var key in new[] { "route", "fallback" })
        {
            if (element.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
                && list.GetArrayLength() > 0)
            {
                parts.Add(string.Join(", ", list.EnumerateArray().Select(v => v.ToString())));
                break;
            }
        }

        if (Str(element, "strategy") is { Length: > 0 } strategy)
            parts.Add(StrategyLabel(strategy).ToLower(Tr));

        return parts.Count == 0 ? "Öncelik sırası" : string.Join(" · ", parts);
    }

    private static string DescribeWhen(JsonElement when)
    {
        foreach (var (key, joiner) in new[] { ("all", " ve "), ("any", " veya ") })
        {
            if (when.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                return string.Join(joiner, list.EnumerateArray().Select(DescribeWhen)) + " ise";
        }

        if (Str(when, "fact") is not { } fact)
            return when.ToString();

        var definition = RuleFacts.Find(fact);
        var label = definition?.Label ?? fact;
        var op = Str(when, "op") ?? "eq";
        var opText = definition is null
            ? op
            : RuleFacts.OpsFor(definition.Kind).FirstOrDefault(o => o.Op == op).Label ?? op;
        var value = when.TryGetProperty("value", out var v) ? FormatValue(v, definition) : "";

        return $"{label} {opText} {value}".Trim()
            .Replace(" ise ise", " ise", StringComparison.Ordinal);
    }

    private static string FormatValue(JsonElement value, FactDefinition? definition)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return string.Join(", ", value.EnumerateArray().Select(v => FormatValue(v, definition)));

        if (definition?.Kind == FactKind.Money && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var minor))
            return $"{(minor / 100m).ToString("N2", Tr)} ₺";

        if (definition?.Choices is { } choices && value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            return choices.FirstOrDefault(c => c.Value == raw).Label ?? raw ?? "";
        }

        return value.ToString();
    }

    private static string? Str(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
