using System.Globalization;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.Services;

public sealed partial class AppServices
{
    internal Task<MobileBackup> CaptureBackupAsync(CancellationToken token)
    {
        var snapshot = new MobileBackup();
        snapshot.Searches.AddRange(Settings.SavedSearches.Select(e => SavedSearchEntry.Create(e.Name, e.ToRequest())));
        snapshot.Filters.AddRange(Settings.Online.Filters.Where(f => !f.Include).Select(f => f.Clone()));
        snapshot.BlockedUsers.AddRange(Settings.Online.BlockedCommentUsers);
        return Task.Run(() =>
        {
            Downloads.CopyBackupEntries(snapshot);
            Works.CopyGalleryTags(snapshot.Tags);
            foreach (var (id, progress) in Progress.Snapshot())
            {
                token.ThrowIfCancellationRequested();
                var work = Works.Get(id);
                if (work?.Gid is not > 0 || !MobileBackup.IsToken(work.Token))
                {
                    if (progress.Favorite || progress.HistoryUtc != default) snapshot.CountSkipped();
                    continue;
                }
                var metadata = work.Metadata;
                var gallery = new EhGallerySummary
                {
                    Gid = work.Gid.Value, Title = work.Title, Token = work.Token, ThumbUrl = work.ThumbnailUrl,
                    JapaneseTitle = metadata?.JapaneseTitle ?? "", Category = metadata?.Category ?? "",
                    Uploader = metadata?.Uploader ?? "", Posted = metadata?.Posted ?? "", Rating = metadata?.Rating ?? 0,
                };
                var time = progress.HistoryUtc == default ? 0 : new DateTimeOffset(progress.HistoryUtc).ToUnixTimeMilliseconds();
                var entry = new MobileGallery(gallery, time);
                if (progress.Favorite) snapshot.Favorites.Add(entry);
                if (progress.HiddenFromHistory || time <= 0) continue;
                snapshot.History.Add(entry);
                if (progress.LastReadUtc != default) snapshot.Bookmarks.Add(entry with { Page = progress.PageIndex });
            }
            return snapshot;
        }, token);
    }

    internal int MergeBackupProgress(MobileBackup backup)
    {
        var changed = 0;
        var history = backup.History.Select(x => x.Gallery.Gid).ToHashSet();
        var favorites = backup.Favorites.Select(x => x.Gallery.Gid).ToHashSet();
        var pages = backup.Bookmarks.DistinctBy(x => x.Gallery.Gid).ToDictionary(x => x.Gallery.Gid);
        foreach (var entry in backup.History.Concat(backup.Bookmarks).Concat(backup.Favorites).DistinctBy(x => x.Gallery.Gid))
        {
            var g = entry.Gallery;
            var id = g.Gid.ToString(CultureInfo.InvariantCulture);
            var progress = Progress.Get(id) ?? new ReadingProgress();
            bool updated = false;
            if (!progress.Favorite && favorites.Contains(g.Gid))
            {
                progress.Favorite = true;
                updated = true;
            }
            if (progress.HistoryUtc == default && !progress.HiddenFromHistory)
            {
                if (pages.TryGetValue(g.Gid, out var bookmark) && bookmark.Page >= 0)
                {
                    progress.PageIndex = bookmark.Page;
                    progress.PageNumber = bookmark.Page + 1;
                    progress.LastReadUtc = DateTimeOffset.FromUnixTimeMilliseconds(bookmark.Time).UtcDateTime;
                    updated = true;
                }
                if (history.Contains(g.Gid))
                {
                    progress.LastVisitUtc = DateTimeOffset.FromUnixTimeMilliseconds(entry.Time).UtcDateTime;
                    updated = true;
                }
            }
            var existing = Works.Get(id);
            if (existing is null || existing.Token.Length == 0 && existing.Title.Length == 0)
            {
                var imported = new WorkRecord
                {
                    WorkId = id, Gid = g.Gid, Token = g.Token, Title = g.Title, ThumbnailUrl = g.ThumbUrl,
                    Metadata = new GalleryMetadata
                    {
                        JapaneseTitle = g.JapaneseTitle, Category = g.Category, Posted = g.Posted,
                        Rating = g.Rating, Uploader = g.Uploader,
                        Language = existing?.Metadata?.Language ?? string.Empty,
                        Tags = existing?.Metadata?.Tags ?? [],
                        LanguageUnverified = existing?.Metadata?.LanguageUnverified == true,
                    }
                };
                imported.Metadata.MarkLanguageUnverified();
                Works.Upsert(imported);
                updated = true;
            }
            if (!updated) continue;
            Progress.Set(id, progress);
            changed++;
        }
        Works.FillMissingTags(backup.Tags);
        TrySaveProgress(out _);
        return changed;
    }
}
