using EhViewerForPc.Core.Models;
using Microsoft.Data.Sqlite;

namespace EhViewerForPc.Core.Online;

public sealed record MobileGallery(EhGallerySummary Gallery, long Time, int Page = -1, string Label = "",
    string DirectoryName = "", bool Finished = false);

public sealed class MobileBackup
{
    public List<SavedSearchEntry> Searches { get; } = [];
    public List<MobileGallery> History { get; } = [];
    public List<MobileGallery> Favorites { get; } = [];
    public List<MobileGallery> Bookmarks { get; } = [];
    public List<MobileGallery> Downloads { get; } = [];
    public List<string> Labels { get; } = [];
    public List<FilterRule> Filters { get; } = [];
    public List<string> BlockedUsers { get; } = [];
    public Dictionary<long, string[]> Tags { get; } = [];
    private static readonly string[] TagNamespaces =
    [
        "rows", "artist", "cosplayer", "character", "female", "group", "language",
        "male", "misc", "mixed", "other", "parody", "reclass", "location",
    ];
    private static readonly string TagColumns = "GID," + string.Join(',', TagNamespaces.Select(name => $"[{name}]"));
    public int Skipped { get; internal set; }
    public void CountSkipped() => Skipped++;

    internal static int CategoryMask(string name) => 1 << (int)(EhCategories.Parse(name) ?? EhCategory.Misc);

    internal static string CategoryName(int mask) =>
        mask is > 0 and <= 512 && int.IsPow2(mask) ? ((EhCategory)int.Log2(mask)).ToString() : "Misc";

    public static bool IsToken(string value) =>
        value.Length is > 0 and <= 64 && value.All(char.IsAsciiLetterOrDigit);

    internal static string Thumbnail(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && (url.Host.EndsWith(".ehgt.org", StringComparison.OrdinalIgnoreCase) ||
        url.Host.EndsWith(".exhentai.org", StringComparison.OrdinalIgnoreCase)) ? value : "";

    internal static bool IsLabel(string value) => value.Length <= 80 && !value.Any(char.IsControl);

    public static bool IsDirectoryName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 145 || value[0] == '.' ||
            value.EndsWith('.') || value != value.Trim() || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            value.IndexOfAny(['/', '\\', ':']) >= 0) return false;
        var device = value.Split('.')[0].TrimEnd().ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && char.IsDigit(device[3]));
    }

    public static MobileBackup Read(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 256L * 1024 * 1024) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
        cmd.ExecuteNonQuery();
        using var tx = db.BeginTransaction(deferred: true);
        cmd.Transaction = tx;
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        cmd.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' AND sql LIKE 'CREATE TABLE%' LIMIT 128";
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) tables.Add(rows.GetString(0));
        if (!tables.Contains("QUICK_SEARCH")) throw new InvalidDataException();
        var backup = new MobileBackup();
        backup.Searches.AddRange(EhBookmarkTransfer.ReadSearches(cmd));
        void ReadRows(string table, string columns, Action<SqliteDataReader> apply)
        {
            if (!tables.Contains(table)) return;
            cmd.CommandText = $"SELECT {columns} FROM {table} LIMIT 50001";
            using var reader = cmd.ExecuteReader();
            int count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 50000) throw new InvalidDataException();
                apply(reader);
            }
        }
        static string Text(SqliteDataReader row, int index)
        {
            string value = row.IsDBNull(index) ? "" : row.GetString(index);
            return value.Length <= 8192 && !value.Contains('\0') ? value.Trim() : throw new InvalidDataException();
        }

        var folders = new Dictionary<long, string>();
        ReadRows("DOWNLOAD_DIRNAME", "GID,DIRNAME", r =>
        {
            string name = Text(r, 1);
            if (IsDirectoryName(name)) folders[r.GetInt64(0)] = name;
            else backup.Skipped++;
        });
        ReadRows("DOWNLOAD_LABELS", "LABEL", r =>
        {
            var value = Text(r, 0);
            if (value.Length > 0 && IsLabel(value)) backup.Labels.Add(value);
            else backup.Skipped++;
        });
        ReadRows("Black_List", "BADGAYNAME", r =>
        {
            if (Text(r, 0) is { Length: > 0 and <= 256 } user) backup.BlockedUsers.Add(user);
            else backup.Skipped++;
        });
        ReadRows("FILTER", "MODE,TEXT,ENABLE", r =>
        {
            int mode = r.GetInt32(0);
            string value = Text(r, 1);
            if (mode is < 0 or > 3 || value.Length is 0 or > 512) { backup.Skipped++; return; }
            backup.Filters.Add(new FilterRule
            {
                Target = mode switch { 0 => FilterTarget.Title, 1 => FilterTarget.Uploader, _ => FilterTarget.Tag },
                Text = mode == 3 ? value.TrimEnd(':') + ":" : value,
                Enabled = r.IsDBNull(2) || r.GetBoolean(2),
            });
        });
        ReadRows("Gallery_Tags", TagColumns, r =>
        {
            long gid = r.GetInt64(0);
            if (gid < 1) { backup.Skipped++; return; }
            var tags = new List<string>();
            for (int i = 0; i < TagNamespaces.Length; i++)
            {
                foreach (var tag in Text(r, i + 1).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (tags.Count == 1024) throw new InvalidDataException();
                    tags.Add(TagNamespaces[i] + ":" + tag);
                }
            }
            if (tags.Count > 0) backup.Tags[gid] = tags.ToArray();
        });
        void ReadGalleries(string table, List<MobileGallery> destination, string extra = "")
        {
            ReadRows(table, "GID,TOKEN,TITLE,TITLE_JPN,THUMB,CATEGORY,POSTED,UPLOADER,RATING,TIME" + extra, r =>
            {
                long gid = r.GetInt64(0);
                string key = Text(r, 1);
                int page = table == "BOOKMARKS" ? r.GetInt32(10) : -1;
                string label = table == "DOWNLOADS" ? Text(r, 10) : "";
                if (gid <= 0 || !IsToken(key) || page is < -1 or > 1000000 || !IsLabel(label))
                {
                    backup.Skipped++;
                    return;
                }
                var gallery = new EhGallerySummary
                {
                    Gid = gid, Token = key, Title = Text(r, 2), JapaneseTitle = Text(r, 3),
                    ThumbUrl = Thumbnail(Text(r, 4)), Category = CategoryName(r.GetInt32(5)),
                    Posted = Text(r, 6), Uploader = Text(r, 7), Rating = Math.Clamp(r.GetDouble(8), 0, 5),
                };
                destination.Add(new(gallery, Math.Clamp(r.GetInt64(9), 0, 253402300799999), page, label,
                    folders.GetValueOrDefault(gid, ""), table == "DOWNLOADS" && r.GetInt32(11) == 3));
            });
        }
        ReadGalleries("LOCAL_FAVORITES", backup.Favorites);
        ReadGalleries("HISTORY", backup.History);
        ReadGalleries("BOOKMARKS", backup.Bookmarks, ",PAGE");
        ReadGalleries("DOWNLOADS", backup.Downloads, ",LABEL,STATE");
        return backup;
    }

    public void Write(string path, CancellationToken token)
    {
        EhBookmarkTransfer.WriteDatabase(path, Searches, cmd =>
        {
            void Insert(string table, string columns, params object[] values)
            {
                token.ThrowIfCancellationRequested();
                cmd.Parameters.Clear();
                var names = new string[values.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    names[i] = "$p" + i;
                    cmd.Parameters.AddWithValue(names[i], values[i]);
                }
                cmd.CommandText = $"INSERT INTO {table} ({columns}) VALUES ({string.Join(',', names)})";
                cmd.ExecuteNonQuery();
            }

            void Galleries(string table, List<MobileGallery> rows)
            {
                foreach (var entry in rows.DistinctBy(x => x.Gallery.Gid))
                {
                    var g = entry.Gallery;
                    string columns = "GID,TOKEN,TITLE,TITLE_JPN,THUMB,CATEGORY,POSTED,UPLOADER,RATING,TIME";
                    object[] values = [g.Gid, g.Token, g.Title, g.JapaneseTitle, g.ThumbUrl,
                        CategoryMask(g.Category), g.Posted, g.Uploader, g.Rating, entry.Time];
                    switch (table)
                    {
                        case "HISTORY":
                            Insert(table, columns + ",MODE", [.. values, 0]);
                            break;
                        case "BOOKMARKS":
                            Insert(table, columns + ",PAGE", [.. values, entry.Page]);
                            break;
                        case "DOWNLOADS":
                            Insert(table, columns + ",STATE,LEGACY,LABEL", [.. values, entry.Finished ? 3 : 0, -1, entry.Label]);
                            if (IsDirectoryName(entry.DirectoryName))
                                Insert("DOWNLOAD_DIRNAME", "GID,DIRNAME", g.Gid, entry.DirectoryName);
                            break;
                        default:
                            Insert(table, columns, values);
                            break;
                    }
                }
            }

            Galleries("HISTORY", History);
            Galleries("LOCAL_FAVORITES", Favorites);
            Galleries("BOOKMARKS", Bookmarks);
            Galleries("DOWNLOADS", Downloads);
            int order = 0;
            foreach (var label in Labels) Insert("DOWNLOAD_LABELS", "LABEL,TIME", label, ++order);
            foreach (var user in BlockedUsers) Insert("Black_List", "BADGAYNAME,MODE", user, 0);
            foreach (var rule in Filters.Where(f => !f.Include))
            {
                int mode = rule.Target switch
                {
                    FilterTarget.Title => 0,
                    FilterTarget.Uploader => 1,
                    _ => rule.Text.EndsWith(':') ? 3 : 2,
                };
                Insert("FILTER", "MODE,TEXT,ENABLE", mode, mode == 3 ? rule.Text[..^1] : rule.Text, rule.Enabled);
            }
            foreach (var (gid, tags) in Tags)
            {
                var values = new object[TagNamespaces.Length + 1];
                values[0] = gid;
                for (int i = 0; i < TagNamespaces.Length; i++)
                {
                    string prefix = TagNamespaces[i] + ":";
                    values[i + 1] = string.Join(',', tags.Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && !t.Contains(',')).Select(t => t[prefix.Length..]));
                }
                Insert("Gallery_Tags", TagColumns, values);
            }
            token.ThrowIfCancellationRequested();
        });
    }
}
