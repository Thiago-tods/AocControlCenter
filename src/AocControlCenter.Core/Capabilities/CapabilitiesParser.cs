using System.Globalization;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Core.Capabilities;

/// <summary>
/// Parses MCCS / DDC-CI capabilities strings such as
/// <c>(prot(monitor)type(LCD)vcp(10 12 14(01 05) 60(0F 11))mccs_ver(2.2))</c>.
/// Never throws on bad input; problems are reported in <see cref="MonitorCapabilities.Issues"/>.
/// </summary>
public static class CapabilitiesParser
{
    private const int MaxDepth = 16;

    private sealed class Node
    {
        public string Text = "";
        public List<Node> Children = [];
    }

    private sealed class Reader(string text, List<string> issues)
    {
        public int Pos;
        public readonly string Text = text;
        public readonly List<string> Issues = issues;
    }

    /// <summary>Parses a capabilities string.</summary>
    /// <param name="raw">The string, possibly null, empty or malformed.</param>
    public static MonitorCapabilities Parse(string? raw)
    {
        var issues = new List<string>();
        var text = Normalize(raw);
        if (text.Length == 0)
        {
            issues.Add("Capabilities string is empty.");
            return new MonitorCapabilities { RawString = text, Issues = issues };
        }

        var reader = new Reader(text, issues);
        var top = ParseSequence(reader, 0);
        if (reader.Pos < text.Length)
            issues.Add($"Unexpected trailing data at position {reader.Pos}.");

        // Unwrap the usual single outer pair of parentheses.
        if (top.Count == 1 && top[0].Text.Length == 0)
            top = top[0].Children;
        else if (top.Count > 0 && top[0].Text.Length == 0)
            issues.Add("Capabilities string has data outside the outer parentheses.");

        return Interpret(text, top, issues);
    }

    private static string Normalize(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var nul = raw.IndexOf('\0');
        if (nul >= 0) raw = raw[..nul];
        return raw.Trim();
    }

    private static List<Node> ParseSequence(Reader r, int depth)
    {
        var nodes = new List<Node>();
        var s = r.Text;
        while (r.Pos < s.Length)
        {
            var c = s[r.Pos];
            if (char.IsWhiteSpace(c)) { r.Pos++; continue; }

            if (c == ')')
            {
                if (depth > 0) return nodes;           // caller consumes it
                r.Issues.Add($"Unmatched ')' at position {r.Pos}.");
                r.Pos++;
                continue;
            }

            if (c == '(')
            {
                nodes.Add(new Node { Children = ParseGroup(r, depth) });
                continue;
            }

            var start = r.Pos;
            while (r.Pos < s.Length && !char.IsWhiteSpace(s[r.Pos]) && s[r.Pos] != '(' && s[r.Pos] != ')')
                r.Pos++;
            var node = new Node { Text = s[start..r.Pos] };
            if (r.Pos < s.Length && s[r.Pos] == '(')
                node.Children = ParseGroup(r, depth);
            nodes.Add(node);
        }
        return nodes;
    }

    /// <summary>Parses a '(' ... ')' group starting at the '('.</summary>
    private static List<Node> ParseGroup(Reader r, int depth)
    {
        var open = r.Pos;
        r.Pos++; // '('
        if (depth + 1 > MaxDepth)
        {
            r.Issues.Add($"Nesting deeper than {MaxDepth} levels at position {open}; group skipped.");
            SkipBalanced(r);
            return [];
        }

        var children = ParseSequence(r, depth + 1);
        if (r.Pos < r.Text.Length && r.Text[r.Pos] == ')')
            r.Pos++;
        else
            r.Issues.Add($"Unterminated group opened at position {open}.");
        return children;
    }

    private static void SkipBalanced(Reader r)
    {
        var level = 1;
        while (r.Pos < r.Text.Length && level > 0)
        {
            if (r.Text[r.Pos] == '(') level++;
            else if (r.Text[r.Pos] == ')') level--;
            r.Pos++;
        }
        if (level > 0) r.Issues.Add("Unterminated group while skipping deeply nested data.");
    }

    private static MonitorCapabilities Interpret(string raw, List<Node> top, List<string> issues)
    {
        string? prot = null, type = null, model = null, mccs = null;
        var commands = new List<byte>();
        var features = new List<CapabilityFeature>();
        var unrecognized = new List<string>();
        var hasVcp = false;

        foreach (var node in top)
        {
            switch (node.Text.ToLowerInvariant())
            {
                case "prot": prot = Words(node); break;
                case "type": type = Words(node); break;
                case "model": model = Words(node); break;
                case "mccs_ver": mccs = Words(node); break;
                case "cmds":
                    foreach (var n in node.Children)
                    {
                        if (TryHex(n.Text, out var b)) commands.Add(b);
                        else if (n.Text.Length > 0) issues.Add($"Invalid command code '{n.Text}' in cmds(...).");
                    }
                    break;
                case "vcp":
                    if (hasVcp) { issues.Add("Multiple vcp(...) groups; later group ignored."); break; }
                    hasVcp = true;
                    ParseVcp(node.Children, features, issues);
                    break;
                case "":
                    issues.Add("Unexpected anonymous group at top level.");
                    break;
                default:
                    unrecognized.Add(node.Text);
                    break;
            }
        }

        if (!hasVcp) issues.Add("No vcp(...) group found.");
        features.Sort((a, b) => a.Code.CompareTo(b.Code));

        return new MonitorCapabilities
        {
            RawString = raw,
            HasContent = true,
            Protocol = prot,
            DisplayType = type,
            Model = model,
            MccsVersion = mccs,
            Commands = commands.AsReadOnly(),
            HasVcpGroup = hasVcp,
            VcpFeatures = features.AsReadOnly(),
            UnrecognizedGroups = unrecognized.AsReadOnly(),
            Issues = issues.AsReadOnly(),
        };
    }

    private static string? Words(Node n)
    {
        var parts = n.Children.Select(c => c.Text).Where(t => t.Length > 0).ToArray();
        return parts.Length == 0 ? null : string.Join(' ', parts);
    }

    private static void ParseVcp(List<Node> items, List<CapabilityFeature> features, List<string> issues)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Text.Length == 0)
            {
                issues.Add("Value group in vcp(...) without a preceding code.");
                continue;
            }
            if (!TryHex(item.Text, out var code))
            {
                issues.Add($"Invalid VCP code '{item.Text}'.");
                continue;
            }

            var valueNodes = item.Children;
            // Lenient: "14 (01 02)" with whitespace before the value group.
            if (valueNodes.Count == 0 && i + 1 < items.Count && items[i + 1].Text.Length == 0)
                valueNodes = items[++i].Children;

            IReadOnlyList<CapabilityValue>? values = null;
            if (valueNodes.Count > 0)
                values = ParseValues(valueNodes, code, issues);

            if (features.Any(f => f.Code == code))
            {
                issues.Add($"Duplicate VCP code 0x{code:X2}; first occurrence kept.");
                continue;
            }
            features.Add(new CapabilityFeature(code, values));
        }
    }

    private static IReadOnlyList<CapabilityValue> ParseValues(List<Node> nodes, byte code, List<string> issues)
    {
        var values = new List<CapabilityValue>();
        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (n.Text.Length == 0)
            {
                issues.Add($"Unexpected value group under VCP 0x{code:X2}.");
                continue;
            }
            if (!TryHex(n.Text, out var v))
            {
                issues.Add($"Invalid value '{n.Text}' under VCP 0x{code:X2}.");
                continue;
            }

            var subNodes = n.Children;
            if (subNodes.Count == 0 && i + 1 < nodes.Count && nodes[i + 1].Text.Length == 0)
                subNodes = nodes[++i].Children;

            var subs = new List<byte>();
            CollectHex(subNodes, subs, code, issues);
            values.Add(new CapabilityValue(v, subs.AsReadOnly()));
        }
        return values.AsReadOnly();
    }

    private static void CollectHex(List<Node> nodes, List<byte> into, byte code, List<string> issues)
    {
        foreach (var n in nodes)
        {
            if (n.Text.Length > 0)
            {
                if (TryHex(n.Text, out var b)) into.Add(b);
                else issues.Add($"Invalid nested value '{n.Text}' under VCP 0x{code:X2}.");
            }
            CollectHex(n.Children, into, code, issues);
        }
    }

    private static bool TryHex(string s, out byte value)
    {
        value = 0;
        return s.Length is >= 1 and <= 2 &&
               byte.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
