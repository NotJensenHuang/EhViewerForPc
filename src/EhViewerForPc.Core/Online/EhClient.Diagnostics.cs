using System.Text;

namespace EhViewerForPc.Core.Online;

public sealed partial class EhClient
{
    private readonly string? _diagnosticDirectory;
    private int _diagnosticIndex;

    public void ClearResolvedImages()
    {
        lock (_cacheGate) _imageUrlCache.Clear();
    }

    private void RecordFailedPage(string html)
    {
        if (!_settings.SaveFailedPageStructure || _diagnosticDirectory is null) return;
        try
        {
            var slot = (uint)Interlocked.Increment(ref _diagnosticIndex) % 3;
            var path = Path.Combine(_diagnosticDirectory, $"parse-{slot}.txt");
            Directory.CreateDirectory(_diagnosticDirectory);
            File.WriteAllText(path, DescribeStructure(html), Encoding.UTF8);
        }
        catch (Exception) { _log?.Invoke("Failed to save page structure"); }
    }

    // 只输出固定的 HTML 词汇和层级，不保存任何自由文本、地址或表单值。
    internal static string DescribeStructure(string html)
    {
        var output = new StringBuilder();
        var root = HtmlLite.Parse(html[..Math.Min(html.Length, 256 * 1024)]);
        static void Append(HtmlNode node, StringBuilder target, int depth)
        {
            if (depth > 40) return;
            foreach (var child in node.Children)
            {
                if (target.Length > 64 * 1024) return;
                if (child.IsText || child.Name is "script" or "style") continue;
                var name = child.Name switch
                {
                    "html" or "head" or "body" or "div" or "form" or "input" or "select" or
                    "h1" or "h2" or "table" or "tr" or "th" or "td" or "tbody" or "a" or
                    "ul" or "li" or "span" or "img" or "p" or "br" => child.Name,
                    _ => "element",
                };
                target.Append(' ', depth).Append(name);
                if (child.Id is "gn" or "gj" or "gdd" or "gdt" or "taglist" or "cdiv" or "i3")
                    target.Append('#').Append(child.Id);
                target.AppendLine();
                Append(child, target, depth + 1);
            }
        }
        Append(root, output, 0);
        return output.ToString();
    }
}
