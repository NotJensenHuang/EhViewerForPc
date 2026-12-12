using System.Text.Json;
using System.Text.Json.Nodes;

namespace EhViewerForPc.Core.Online;

public sealed partial class EhClient
{
    private static JsonObject CommentRequest(EhGalleryDetails details, long id, string method) => new()
    {
        ["method"] = method,
        ["apiuid"] = details.ApiUid,
        ["apikey"] = details.ApiKey,
        ["gid"] = details.Gid,
        ["token"] = details.Token,
        ["comment_id"] = id,
    };

    public async Task<string> GetEditableCommentAsync(EhGalleryDetails details, long id, CancellationToken cancellationToken)
    {
        if (!IsSignedIn || !details.CanUseApi || id <= 0) throw new EhException("无法编辑该评论");
        EhSite site = details.Site ?? Site;
        string body = await PostJsonAsync(EhUrls.Api(site), CommentRequest(details, id, "geteditcomment").ToJsonString(),
            EhUrls.Detail(site, details.Gid, details.Token), cancellationToken).ConfigureAwait(false);
        return EhParser.ParseEditableComment(body, id);
    }

    public async Task<string> GetGalleryTokenAsync(EhSite site, long gid, string hash, int page, CancellationToken cancellationToken)
    {
        var request = new JsonObject
        {
            ["method"] = "gtoken",
            ["pagelist"] = new JsonArray(new JsonArray(gid, hash, page)),
        };
        string body = await PostJsonAsync(EhUrls.Api(site), request.ToJsonString(), EhUrls.Home(site), cancellationToken)
            .ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tokenlist", out var list) &&
                list.ValueKind == JsonValueKind.Array && list.GetArrayLength() == 1 &&
                list[0].ValueKind == JsonValueKind.Object && list[0].TryGetProperty("token", out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } token &&
                token.All(char.IsAsciiLetterOrDigit)) return token;
        }
        catch (JsonException ex) { throw new EhException("无法解析画廊令牌", inner: ex); }
        throw new EhException("无法获取该页所属画廊的令牌");
    }
}
