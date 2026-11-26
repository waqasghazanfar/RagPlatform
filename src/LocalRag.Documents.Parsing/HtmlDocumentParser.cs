using System.Text;
using HtmlAgilityPack;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts readable text from HTML or XML (URL pages and SQL text/HTML/XML columns) using
/// HtmlAgilityPack. Script, style and comment content is dropped, entities are decoded, block
/// elements become line breaks, and unknown (for example XML) elements are separated by spaces
/// so adjacent values do not run together.
/// </summary>
public sealed class HtmlDocumentParser : IDocumentParser
{
    private static readonly HashSet<string> SkippedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "template",
    };

    private static readonly HashSet<string> InlineElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdi", "bdo", "cite", "code", "em", "i", "kbd", "mark", "q", "s", "samp",
        "small", "span", "strong", "sub", "sup", "time", "u", "var", "wbr", "font",
    };

    private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "br", "dd", "div", "dl", "dt", "fieldset", "figcaption",
        "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav",
        "ol", "p", "pre", "section", "table", "title", "tr", "ul",
    };

    public Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var document = new HtmlDocument();
        document.LoadHtml(Encoding.UTF8.GetString(content));

        var text = new StringBuilder();
        AppendText(document.DocumentNode, text, IsXml(document));
        return Task.FromResult(Normalize(text.ToString()));
    }

    // XML (for example SQL Server xml columns) keeps values in attributes such as ProductModelName;
    // HTML attributes (class, href, style) are markup, so attributes are read only for XML.
    private static bool IsXml(HtmlDocument document)
    {
        if (document.Text.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var root = document.DocumentNode.ChildNodes.FirstOrDefault(node => node.NodeType == HtmlNodeType.Element);
        return root is not null &&
            (root.Name.Contains(':') || root.Attributes.Any(attribute => attribute.Name.StartsWith("xmlns", StringComparison.OrdinalIgnoreCase)));
    }

    private static void AppendText(HtmlNode node, StringBuilder text, bool isXml)
    {
        switch (node.NodeType)
        {
            case HtmlNodeType.Comment:
                return;
            case HtmlNodeType.Text:
                text.Append(HtmlEntity.DeEntitize(node.InnerText));
                return;
        }

        // Skipped elements and processing instructions such as <?xml-stylesheet href="..."?> carry no content.
        if (node.NodeType == HtmlNodeType.Element && (SkippedElements.Contains(node.Name) || node.Name.StartsWith('?')))
        {
            return;
        }

        var separator = node.NodeType != HtmlNodeType.Element || InlineElements.Contains(node.Name)
            ? null
            : BlockElements.Contains(node.Name) ? "\n" : " ";
        text.Append(separator);
        if (isXml && node.NodeType == HtmlNodeType.Element)
        {
            foreach (var attribute in node.Attributes.Where(attribute => !attribute.Name.Contains(':') && attribute.Name != "xmlns"))
            {
                text.Append(' ').Append(HtmlEntity.DeEntitize(attribute.Value)).Append(' ');
            }
        }

        foreach (var child in node.ChildNodes)
        {
            AppendText(child, text, isXml);
        }

        text.Append(separator);
    }

    private static string Normalize(string text) =>
        string.Join('\n', text
            .Split('\n')
            .Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(line => line.Length > 0));
}
