using System.Globalization;

namespace EhViewerForPc.Core.Online;

public static partial class EhParser
{
    private static void ParseFavoriteGroups(HtmlNode document, EhGalleryListPage page)
    {
        var container = document.FirstDescendantByClass("ido");
        if (container == null) return;
        var groups = new List<EhFavoriteGroup>(10);
        foreach (var row in container.DescendantsByClass("fp"))
        {
            // 第十一项为全部收藏。仅接受按槽号排列的十个分类，避免改版时把名称配错。
            if (groups.Count == 10) break;
            string click = row.GetAttribute("onclick");
            if (!click.Contains("favcat=" + groups.Count, StringComparison.Ordinal)) return;
            var cells = row.Children.Where(c => !c.IsText).Take(3).ToArray();
            if (cells.Length < 3 || !int.TryParse(Clean(cells[0].InnerText), NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out int count)) return;
            string name = Clean(cells[2].InnerText);
            if (name.Length == 0) return;
            groups.Add(new(name, count));
        }
        if (groups.Count == 10) page.FavoriteGroups = groups;

        var sort = document.FirstDescendantByClass("searchnav")?.Descendants("select")
            .FirstOrDefault(s => s.GetAttribute("onchange").Contains("inline_set=fs_", StringComparison.Ordinal));
        string? order = sort?.Descendants("option").FirstOrDefault(o => o.HasAttribute("selected"))?.GetAttribute("value");
        if (order is "f" or "p") page.FavoriteOrder = order;
    }
}
