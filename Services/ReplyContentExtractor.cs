using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Microsoft.AspNetCore.WebUtilities;

namespace ShopifyCrm.Services;

// Keep the verified provider body intact for audit. Only this projection is sent to AI.
public sealed record LatestReply(
    string Text, bool IsVerified, IReadOnlySet<string> InlineContentIds,
    IReadOnlySet<string> QuotedInlineContentIds, bool HasUnresolvedImages, bool HasLinkReferences)
{
    public bool IsQuotedOnly(string contentId)
    {
        var id = ReplyContentExtractor.NormalizeContentId(contentId);
        return QuotedInlineContentIds.Contains(id) && !InlineContentIds.Contains(id);
    }
}

public static class ReplyContentExtractor
{
    private const RegexOptions TextOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex HtmlMarkup = new(@"<\s*(?:/?(?:html|body|head|div|p|span|br|blockquote|table|tr|td|a|img|ul|ol|li|pre|b|strong|i|em|font|style|script|hr|h[1-6])\b|!--|!doctype\b)", TextOptions);
    private static readonly Regex QuoteHeader = new(@"^(?:on\s+.+\s+wrote\s*:|vào\s+.+\s+đã\s+viết\s*:|-{2,}\s*(?:original message|forwarded message)\s*-*)\s*$", TextOptions);
    private static readonly Regex UnresolvedQuote = new(@"<\s*blockquote\b|\b(?:gmail_quote|gmail_attr|yahoo_quoted|moz-cite-prefix|divRplyFwdMsg|zmail_extra)\b|(?:^|\n)\s*(?:>|on\s+.+\s+wrote\s*:|-{2,}\s*(?:original message|forwarded message))", TextOptions);
    private static readonly Regex HorizontalSpace = new(@"[^\S\r\n]+", TextOptions);
    private static readonly string[] QuoteContainers = ["gmail_quote", "gmail_quote_container", "yahoo_quoted", "zmail_extra"];
    private static readonly string[] QuoteHeaders = ["gmail_attr", "moz-cite-prefix", "divRplyFwdMsg"];
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
        { "address", "div", "p", "br", "hr", "li", "ul", "ol", "table", "tr", "td", "th", "section", "pre", "h1", "h2", "h3", "h4", "h5", "h6" };
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
        { "head", "script", "style", "template", "noscript" };

    public static LatestReply ExtractLatestReply(string body)
    {
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var quoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (body.Length > 262_144) return new("", false, current, quoted, false, false);
        if (!HtmlMarkup.IsMatch(body))
        {
            var (plain, verified) = TrimTextQuote(WebUtility.HtmlDecode(body));
            return new(plain, verified && !UnresolvedQuote.IsMatch(plain), current, quoted, false, false);
        }

        var text = new StringBuilder();
        var seenQuote = false;
        var quoteTail = false;
        var ambiguous = false;
        var unresolvedImages = false;
        var links = false;
        try
        {
            var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
            document.LoadHtml(body);
            Visit(document.DocumentNode, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Parser failures (including excessive nesting) are not analyzable replies.
            return new("", false, current, quoted, false, false);
        }

        var (reply, textVerified) = TrimTextQuote(text.ToString());
        return new(reply, textVerified && !ambiguous && !UnresolvedQuote.IsMatch(reply), current, quoted, unresolvedImages, links);

        void Visit(HtmlNode node, bool inQuote)
        {
            if (node.NodeType == HtmlNodeType.Comment || Ignored.Contains(node.Name)) return;
            var isContainer = node.Name.Equals("blockquote", StringComparison.OrdinalIgnoreCase) || MatchesMarker(node, QuoteContainers);
            var isHeader = MatchesMarker(node, QuoteHeaders);
            if (isContainer || isHeader) seenQuote = true;
            // Outlook's header can be followed by an unwrapped original message.
            // Gmail/Mozilla usually delimit the old body separately; do not discard
            // unwrapped text after those headers, since it may be an interleaved reply.
            if (!inQuote && MatchesMarker(node, ["divRplyFwdMsg"])) quoteTail = true;
            var isQuoted = inQuote || isContainer || isHeader || quoteTail;
            if (node.NodeType == HtmlNodeType.Text)
            {
                if (!isQuoted)
                {
                    var decoded = WebUtility.HtmlDecode(((HtmlTextNode)node).Text);
                    if (seenQuote && !string.IsNullOrWhiteSpace(decoded)) ambiguous = true;
                    text.Append(decoded);
                }
                return;
            }
            if (node.Name.Equals("img", StringComparison.OrdinalIgnoreCase))
            {
                var source = WebUtility.HtmlDecode(node.GetAttributeValue("src", "")).Trim();
                var id = InlineContentId(source);
                if (id is not null) (isQuoted ? quoted : current).Add(id);
                else if (!isQuoted) unresolvedImages = true;
                if (!isQuoted && seenQuote) ambiguous = true;
                return;
            }
            if (!isQuoted && node.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
            {
                var href = WebUtility.HtmlDecode(node.GetAttributeValue("href", "")).Trim();
                if (href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ||
                    href.Contains("/mail/ImageDisplay", StringComparison.OrdinalIgnoreCase))
                    links = true; // Preserve the existing review guard even when the URL is not visible text.
            }
            var block = Blocks.Contains(node.Name);
            if (!isQuoted && block) text.Append('\n');
            foreach (var child in node.ChildNodes) Visit(child, isQuoted);
            if (!isQuoted && block) text.Append('\n');
        }
    }

    private static bool MatchesMarker(HtmlNode node, string[] markers) =>
        new[] { node.GetAttributeValue("class", ""), node.GetAttributeValue("id", "") }
            .SelectMany(value => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Any(token => markers.Any(marker => token.Equals(marker, StringComparison.OrdinalIgnoreCase) ||
                token.EndsWith("_" + marker, StringComparison.OrdinalIgnoreCase)));

    private static (string Text, bool Verified) TrimTextQuote(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(line => HorizontalSpace.Replace(line, " ").Trim()).ToArray();
        var end = Array.FindIndex(lines, line => QuoteHeader.IsMatch(line) || line.StartsWith('>'));
        if (end < 0) return (string.Join('\n', lines).Trim(), true);
        // Unquoted text after > lines may be an interleaved reply, even with a header.
        var firstQuotedLine = Array.FindIndex(lines, end, line => line.StartsWith('>'));
        var verified = firstQuotedLine < 0 ||
            lines.Skip(firstQuotedLine).All(line => line.Length == 0 || line.StartsWith('>'));
        return (string.Join('\n', lines.Take(end)).Trim(), verified);
    }

    internal static string NormalizeContentId(string id) => id.Trim().Trim('<', '>').Trim();

    private static string? InlineContentId(string source)
    {
        string id;
        if (source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            id = Uri.UnescapeDataString(source[4..]);
        else
        {
            var path = source;
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                path = uri.PathAndQuery;
            var question = path.IndexOf('?');
            if (question < 0 || !path[..question].Equals("/mail/ImageDisplay", StringComparison.OrdinalIgnoreCase)) return null;
            var query = QueryHelpers.ParseQuery(path[question..]);
            if (!query.TryGetValue("cid", out var value) || value.Count != 1) return null;
            id = value.ToString();
        }
        id = NormalizeContentId(id);
        return id.Length is > 0 and <= 512 && !id.Any(char.IsControl) ? id : null;
    }
}
