using System.Globalization;

namespace EhViewerForPc.Core.Online;

public sealed partial class EhClient
{
    /// <summary>沿用站点收藏列表的移动表单，不提交或重写备注。按作品分别复核，便于中断和局部重试。</summary>
    public async Task<bool> ChangeFavoriteGroupAsync(EhSite site, string memberId, EhGallerySummary item,
        int slot, bool copyFromLocal, CancellationToken token)
    {
        if (slot is < -1 or > 9 || (copyFromLocal && slot < 0)) throw new ArgumentOutOfRangeException(nameof(slot));
        if (item.Gid <= 0 || item.Token.Length == 0) throw new ArgumentException(nameof(item));
        void CheckAccount()
        {
            token.ThrowIfCancellationRequested();
            if (!IsSignedIn || _session.UserName != memberId) throw new EhException("登录账号已变化，请刷新", requiresSignIn: true);
        }

        CheckAccount();
        if (copyFromLocal)
        {
            var before = await TryReadFavoriteStateAsync(item.Gid, item.Token, token, site).ConfigureAwait(false);
            CheckAccount();
            if (before == null) return false;
            // 复制时保留已有云端收藏的备注和分类，只有新收藏才提交空备注。
            if (before.Value.Favorited) return before.Value.Slot == slot;
            var result = await SetFavoriteAsync(item.Gid, item.Token, slot, true, "", token, site).ConfigureAwait(false);
            CheckAccount();
            return result.Verified && result.IsFavorited && result.Slot == slot;
        }

        string url = EhUrls.Favorites(site, -1, null, 0);
        var fields = new Dictionary<string, string>
        {
            ["ddact"] = slot < 0 ? "delete" : "fav" + slot.ToString(CultureInfo.InvariantCulture),
            ["modifygids[]"] = item.Gid.ToString(CultureInfo.InvariantCulture),
            ["apply"] = "Apply",
        };
        await PostFormAsync(url, fields, url, token).ConfigureAwait(false);
        CheckAccount();
        var after = await TryReadFavoriteStateAsync(item.Gid, item.Token, token, site).ConfigureAwait(false);
        CheckAccount();
        return after is { } state && (slot < 0 ? !state.Favorited : state.Favorited && state.Slot == slot);
    }
}
