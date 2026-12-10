using System.Text;

namespace Sts2Launcher.Core.Games;

/// <summary>A node of Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf).</summary>
public sealed class VdfNode
{
    public string? Value { get; init; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? this[string key] => Children.TryGetValue(key, out var child) ? child : null;

    public string? GetString(string key) => this[key]?.Value;
}

public static class Vdf
{
    public static VdfNode Parse(string text)
    {
        int pos = 0;
        var root = new VdfNode();
        ParseObject(text, ref pos, root, topLevel: true);
        return root;
    }

    private static void ParseObject(string text, ref int pos, VdfNode node, bool topLevel)
    {
        while (true)
        {
            SkipTrivia(text, ref pos);
            if (pos >= text.Length)
            {
                if (topLevel) return;
                throw new FormatException("VDF 意外结束。");
            }
            if (text[pos] == '}')
            {
                if (topLevel) throw new FormatException("VDF 多余的 }。");
                pos++;
                return;
            }
            string key = ReadToken(text, ref pos);
            SkipTrivia(text, ref pos);
            if (pos >= text.Length) throw new FormatException("VDF 键缺少值。");
            if (text[pos] == '{')
            {
                pos++;
                var child = new VdfNode();
                ParseObject(text, ref pos, child, topLevel: false);
                node.Children[key] = child;
            }
            else
            {
                node.Children[key] = new VdfNode { Value = ReadToken(text, ref pos) };
            }
        }
    }

    private static string ReadToken(string text, ref int pos)
    {
        var sb = new StringBuilder();
        if (text[pos] == '"')
        {
            pos++;
            while (pos < text.Length && text[pos] != '"')
            {
                if (text[pos] == '\\' && pos + 1 < text.Length)
                {
                    pos++;
                    sb.Append(text[pos] switch { 'n' => '\n', 't' => '\t', _ => text[pos] });
                }
                else
                {
                    sb.Append(text[pos]);
                }
                pos++;
            }
            if (pos >= text.Length) throw new FormatException("VDF 字符串未结束。");
            pos++;
            return sb.ToString();
        }
        while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && text[pos] is not ('{' or '}' or '"'))
        {
            sb.Append(text[pos++]);
        }
        if (sb.Length == 0) throw new FormatException($"VDF 在位置 {pos} 处格式错误。");
        return sb.ToString();
    }

    private static void SkipTrivia(string text, ref int pos)
    {
        while (pos < text.Length)
        {
            if (char.IsWhiteSpace(text[pos]))
            {
                pos++;
            }
            else if (text[pos] == '/' && pos + 1 < text.Length && text[pos + 1] == '/')
            {
                while (pos < text.Length && text[pos] != '\n') pos++;
            }
            else
            {
                return;
            }
        }
    }
}
