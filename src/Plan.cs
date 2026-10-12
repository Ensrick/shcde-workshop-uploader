using System.Globalization;
using System.Text;

namespace ShcdeWorkshopUploader;

internal enum Mode { Update, Insert, Delete, Query }

/// <summary>Same numeric values as Steamworks' ERemoteStoragePublishedFileVisibility.</summary>
internal enum Visibility { Public = 0, FriendsOnly = 1, Private = 2, Unlisted = 3 }

/// <summary>A validated request. Built without touching Steam; every path in it exists.</summary>
internal sealed class Plan
{
    public const int MaxTitleBytes = 128;          // k_cchPublishedDocumentTitleMax - 1
    public const int MaxDescription = 8000;        // k_cchPublishedDocumentDescriptionMax
    public const int MaxChangeNoteBytes = 8000;    // k_cchPublishedDocumentChangeDescriptionMax
    public const int MaxMetadataBytes = 5000;      // k_cchDeveloperMetadataMax
    public const int MaxTagChars = 255;
    public const int MaxTagListBytes = 1024;       // k_cchTagListMax - 1
    public const long PreviewWarnBytes = 1024 * 1024;

    public Mode Mode;
    public uint AppId;
    public ulong ItemId;
    public bool Verbose, DryRun;
    public string? Title, Description, DescriptionFile, ContentDir, PreviewFile, Language, ChangeNote, Metadata;
    public Visibility? Visibility;
    public List<string>? Tags;
    public List<ulong> Dependencies = new();
    public int ContentFiles;
    public long ContentBytes, PreviewBytes;
    public List<string> Warnings = new();

    public static Plan? Build(Options o, List<string> errors)
    {
        var p = new Plan { Verbose = o.Verbose, DryRun = o.DryRun };

        int modes = (o.Update ? 1 : 0) + (o.Insert ? 1 : 0) + (o.Delete ? 1 : 0) + (o.Query ? 1 : 0);
        if (modes != 1)
            errors.Add(modes == 0 ? "no mode: give one of -u, -n, -r, --query" : "give only one of -u, -n, -r, --query");
        p.Mode = o.Insert ? Mode.Insert : o.Delete ? Mode.Delete : o.Query ? Mode.Query : Mode.Update;

        if (o.AppId == null) errors.Add("-a/--appid is required");
        else if (!uint.TryParse(o.AppId, NumberStyles.None, CultureInfo.InvariantCulture, out p.AppId) || p.AppId == 0)
            errors.Add($"-a/--appid '{o.AppId}' is not a valid app id");

        if (o.ItemId != null && (!ulong.TryParse(o.ItemId, NumberStyles.None, CultureInfo.InvariantCulture, out p.ItemId) || p.ItemId == 0))
            errors.Add($"-i/--item '{o.ItemId}' is not a valid item id");
        if ((o.Update || o.Delete) && o.ItemId == null) errors.Add("-u and -r need -i/--item");
        if ((o.Insert || o.Query) && o.ItemId != null) errors.Add("-i/--item is not used with -n or --query");

        bool hasFields = o.Name != null || o.Desc != null || o.DescFile != null || o.SourceDir != null || o.SourceIcon != null
            || o.Visibility != null || o.Language != null || o.Change != null || o.Metadata != null || o.Tags != null || o.Dependencies != null;
        if (o.Query && o.DryRun) errors.Add("--dry-run is only used with -u, -n or -r");
        if ((o.Delete || o.Query) && hasFields) errors.Add("item fields (-k -d -z -s -o -h -c -t -w -l -m) are only used with -u or -n");

        if (o.Name != null)
        {
            if (string.IsNullOrWhiteSpace(o.Name)) errors.Add("-k/--specify-name is empty");
            else if (Utf8(o.Name) > MaxTitleBytes) errors.Add($"title is {Utf8(o.Name)} UTF-8 bytes; Steam's limit is {MaxTitleBytes}");
            p.Title = o.Name;
        }

        if (o.Desc != null && o.DescFile != null) errors.Add("give -d or -z, not both");
        if (o.Desc != null) p.Description = o.Desc;
        if (o.DescFile != null)
        {
            string path = Path.GetFullPath(o.DescFile);
            if (!File.Exists(path)) errors.Add($"description file not found: {path}");
            else
            {
                try
                {
                    p.Description = File.ReadAllText(path, new UTF8Encoding(false, throwOnInvalidBytes: true));
                    p.DescriptionFile = path;
                }
                catch (DecoderFallbackException) { errors.Add($"description file is not valid UTF-8: {path}"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"cannot read description file {path}: {ex.Message}"); }
            }
        }
        if (p.Description != null)
        {
            if (p.Description.Length > MaxDescription)
                errors.Add($"description is {p.Description.Length} characters; the limit is {MaxDescription}");
            else if (Utf8(p.Description) > MaxDescription)
                errors.Add($"description is {Utf8(p.Description)} UTF-8 bytes; Steam's limit is {MaxDescription}");
        }

        if (o.SourceDir != null)
        {
            string dir = Path.GetFullPath(o.SourceDir);
            if (!Directory.Exists(dir)) errors.Add($"source dir not found: {dir}");
            else
            {
                try
                {
                    var files = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories);
                    p.ContentFiles = files.Length;
                    p.ContentBytes = files.Sum(f => f.Length);
                    if (files.Length == 0) errors.Add($"source dir is empty: {dir}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"cannot read source dir {dir}: {ex.Message}"); }
                p.ContentDir = dir;
            }
        }

        if (o.SourceIcon != null)
        {
            string path = Path.GetFullPath(o.SourceIcon);
            if (!File.Exists(path)) errors.Add($"preview image not found: {path}");
            else
            {
                p.PreviewFile = path;
                p.PreviewBytes = new FileInfo(path).Length;
                if (p.PreviewBytes > PreviewWarnBytes) p.Warnings.Add($"preview image is {p.PreviewBytes} bytes; Steam may refuse previews over 1 MB");
            }
        }

        if (o.Visibility != null)
        {
            if (TryParseVisibility(o.Visibility, out var vis)) p.Visibility = vis;
            else errors.Add($"-h/--specify-visibility '{o.Visibility}' must be Public, Private, FriendsOnly or Unlisted");
        }

        if (o.Change != null)
        {
            if (Utf8(o.Change) > MaxChangeNoteBytes) errors.Add($"change note is {Utf8(o.Change)} UTF-8 bytes; Steam's limit is {MaxChangeNoteBytes}");
            p.ChangeNote = o.Change;
        }

        if (o.Metadata != null)
        {
            if (Utf8(o.Metadata) > MaxMetadataBytes) errors.Add($"metadata is {Utf8(o.Metadata)} UTF-8 bytes; Steam's limit is {MaxMetadataBytes}");
            p.Metadata = o.Metadata;
        }

        if (o.Language != null)
        {
            if (string.IsNullOrWhiteSpace(o.Language)) errors.Add("-l/--specify-lang is empty");
            p.Language = o.Language;
        }

        if (o.Tags != null)
        {
            p.Tags = SplitList(o.Tags);
            if (p.Tags.Count == 0) errors.Add("-t/--specify-tags has no tags");
            foreach (var t in p.Tags)
            {
                if (t.Length > MaxTagChars) errors.Add($"tag is longer than {MaxTagChars} characters: {t}");
                if (t.Any(char.IsControl)) errors.Add($"tag contains a control character: {t}");
            }
            if (Utf8(string.Join(",", p.Tags)) > MaxTagListBytes) errors.Add($"tags total more than {MaxTagListBytes} UTF-8 bytes");
        }

        if (o.Dependencies != null)
        {
            foreach (var d in SplitList(o.Dependencies))
            {
                if (ulong.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0) p.Dependencies.Add(id);
                else errors.Add($"-w/--specify-depends '{d}' is not a valid item id");
            }
            if (p.ItemId != 0 && p.Dependencies.Contains(p.ItemId)) errors.Add("an item cannot depend on itself");
        }

        return errors.Count == 0 ? p : null;
    }

    public static bool TryParseVisibility(string s, out Visibility v)
    {
        switch (s.Trim().ToLowerInvariant())
        {
            case "public": v = ShcdeWorkshopUploader.Visibility.Public; return true;
            case "private": v = ShcdeWorkshopUploader.Visibility.Private; return true;
            case "friendsonly": v = ShcdeWorkshopUploader.Visibility.FriendsOnly; return true;
            case "unlisted": v = ShcdeWorkshopUploader.Visibility.Unlisted; return true;
            default: v = default; return false;
        }
    }

    /// <summary>Each value may itself be a comma list; blanks are dropped.</summary>
    public static List<string> SplitList(IEnumerable<string> values) =>
        values.SelectMany(v => v.Split(',')).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

    private static int Utf8(string s) => Encoding.UTF8.GetByteCount(s);

    public bool HasItemFields => Title != null || Description != null || ContentDir != null || PreviewFile != null
        || Visibility != null || Language != null || Metadata != null || Tags != null;

    /// <summary>Prints the request. Values are written verbatim (plain TextWriter, no markup engine).</summary>
    public void Print(TextWriter w)
    {
        string target = Mode switch
        {
            Mode.Update => $"update item {ItemId}",
            Mode.Insert => "create a new item",
            Mode.Delete => $"delete item {ItemId}",
            _ => "list published items",
        };
        w.WriteLine($"Request: {target} (app {AppId}){(DryRun ? " [dry run: nothing will be written]" : "")}");
        if (Title != null) w.WriteLine($"  Title: {Title}");
        if (Description != null)
            w.WriteLine($"  Description: {Description.Length} characters" + (DescriptionFile != null ? $" from {DescriptionFile}" : ""));
        if (Verbose && Description != null)
        {
            w.WriteLine("  ----- description -----");
            w.WriteLine(Description);
            w.WriteLine("  ----- end description -----");
        }
        if (ContentDir != null) w.WriteLine($"  Content: {ContentDir} ({ContentFiles} files, {ContentBytes} bytes)");
        else if (Mode is Mode.Update or Mode.Insert) w.WriteLine("  Content: unchanged (no -s)");
        if (PreviewFile != null) w.WriteLine($"  Preview: {PreviewFile} ({PreviewBytes} bytes)");
        if (Visibility != null) w.WriteLine($"  Visibility: {Visibility}");
        if (Tags != null) w.WriteLine($"  Tags: {string.Join(", ", Tags)}");
        if (Language != null) w.WriteLine($"  Language: {Language}");
        if (Metadata != null) w.WriteLine($"  Metadata: {Metadata}");
        if (Dependencies.Count > 0) w.WriteLine($"  Dependencies: {string.Join(", ", Dependencies)}");
        if (ChangeNote != null)
        {
            w.WriteLine("  Change note:");
            w.WriteLine(ChangeNote);
        }
        foreach (var warning in Warnings) w.WriteLine($"Warning: {warning}");
    }
}
