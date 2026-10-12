namespace ShcdeWorkshopUploader;

internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Failed = 1;       // Steam answered with something other than k_EResultOK, or refused a field
    public const int Usage = 2;        // bad arguments or paths; Steam was never initialized
    public const int SteamInit = 3;    // SteamAPI init failed (Steam not running / not logged in)
    public const int Timeout = 4;      // Steam did not answer in time
    public const int Unexpected = 10;  // unhandled exception
    public const int Interrupted = 130;
}

/// <summary>
/// Raw command line. Every string is kept exactly as received: nothing in this tool treats a title,
/// description or note as markup or as a format string.
/// </summary>
internal sealed class Options
{
    public string? AppId, ItemId;
    public bool Update, Insert, Delete, Query, SelfTest, DryRun, Verbose, Help, Version;
    public string? Name, Desc, DescFile, SourceDir, SourceIcon, Visibility, Language, Change, Metadata;
    public List<string>? Tags, Dependencies;
}

/// <summary>
/// pdengine.steamugc.tool-compatible parser (CommandLineParser 2.9 conventions): "-k value",
/// "--specify-name value", "--specify-name=value", "-kvalue", grouped flags "-uv", and list options
/// (-t, -w) that take every following token up to the next option.
/// </summary>
internal static class Cli
{
    private enum Kind { Flag, Value, List }

    private sealed record Spec(char Short, string Long, Kind Kind);

    private static readonly Spec[] Specs =
    {
        new('a', "appid", Kind.Value),
        new('i', "item", Kind.Value),
        new('u', "update", Kind.Flag),
        new('n', "insert", Kind.Flag),
        new('r', "delete", Kind.Flag),
        new('k', "specify-name", Kind.Value),
        new('d', "specify-desc", Kind.Value),
        new('z', "specify-desc-file", Kind.Value),
        new('s', "source-dir", Kind.Value),
        new('o', "source-icon", Kind.Value),
        new('h', "specify-visibility", Kind.Value),
        new('c', "specify-change", Kind.Value),
        new('t', "specify-tags", Kind.List),
        new('w', "specify-depends", Kind.List),
        new('l', "specify-lang", Kind.Value),
        new('m', "specify-metadata", Kind.Value),
        new('v', "verbose", Kind.Flag),
        new('\0', "query", Kind.Flag),
        new('\0', "selftest", Kind.Flag),
        new('\0', "dry-run", Kind.Flag),
        new('\0', "help", Kind.Flag),
        new('\0', "version", Kind.Flag),
    };

    public static Options Parse(IReadOnlyList<string> args, List<string> errors)
    {
        var flags = new HashSet<string>();
        var values = new Dictionary<string, string>();
        var lists = new Dictionary<string, List<string>>();

        for (int i = 0; i < args.Count; i++)
        {
            string tok = args[i];
            Spec? spec = null;
            string? inline = null;

            if (tok.StartsWith("--", StringComparison.Ordinal) && tok.Length > 2)
            {
                string name = tok[2..];
                int eq = name.IndexOf('=');
                if (eq >= 0) { inline = name[(eq + 1)..]; name = name[..eq]; }
                spec = Array.Find(Specs, s => s.Long == name);
                if (spec == null) { errors.Add($"unknown option --{name}"); continue; }
                if (spec.Kind == Kind.Flag)
                {
                    if (inline != null) errors.Add($"--{name} takes no value");
                    flags.Add(spec.Long);
                    continue;
                }
            }
            else if (tok.Length > 1 && tok[0] == '-')
            {
                bool bad = false;
                for (int j = 1; j < tok.Length; j++)
                {
                    char c = tok[j];
                    var s = c == '\0' ? null : Array.Find(Specs, x => x.Short == c);
                    if (s == null) { errors.Add($"unknown option -{c} (in '{tok}')"); bad = true; break; }
                    if (s.Kind == Kind.Flag) { flags.Add(s.Long); continue; }
                    spec = s;
                    if (j + 1 < tok.Length) inline = tok[(j + 1)..];
                    break;
                }
                if (bad || spec == null) continue;
            }
            else
            {
                errors.Add($"unexpected argument '{tok}' (every value must follow an option)");
                continue;
            }

            if (spec.Kind == Kind.Value)
            {
                // A value option takes the next token as-is, even one that starts with '-'.
                string? v = inline;
                if (v == null)
                {
                    if (i + 1 >= args.Count) { errors.Add($"{Display(spec)} needs a value"); continue; }
                    v = args[++i];
                }
                if (!values.TryAdd(spec.Long, v)) errors.Add($"{Display(spec)} given more than once");
            }
            else
            {
                if (!lists.TryGetValue(spec.Long, out var list)) lists[spec.Long] = list = new List<string>();
                if (inline != null) { list.Add(inline); continue; }
                int n = 0;
                while (i + 1 < args.Count && !LooksLikeOption(args[i + 1])) { list.Add(args[++i]); n++; }
                if (n == 0) errors.Add($"{Display(spec)} needs at least one value");
            }
        }

        string? V(string name) => values.TryGetValue(name, out var v) ? v : null;
        List<string>? L(string name) => lists.TryGetValue(name, out var l) ? l : null;

        return new Options
        {
            AppId = V("appid"),
            ItemId = V("item"),
            Update = flags.Contains("update"),
            Insert = flags.Contains("insert"),
            Delete = flags.Contains("delete"),
            Query = flags.Contains("query"),
            SelfTest = flags.Contains("selftest"),
            DryRun = flags.Contains("dry-run"),
            Verbose = flags.Contains("verbose"),
            Help = flags.Contains("help"),
            Version = flags.Contains("version"),
            Name = V("specify-name"),
            Desc = V("specify-desc"),
            DescFile = V("specify-desc-file"),
            SourceDir = V("source-dir"),
            SourceIcon = V("source-icon"),
            Visibility = V("specify-visibility"),
            Language = V("specify-lang"),
            Change = V("specify-change"),
            Metadata = V("specify-metadata"),
            Tags = L("specify-tags"),
            Dependencies = L("specify-depends"),
        };
    }

    private static bool LooksLikeOption(string s) => s.Length > 1 && s[0] == '-' && !char.IsDigit(s[1]);

    private static string Display(Spec s) => s.Short == '\0' ? $"--{s.Long}" : $"-{s.Short}/--{s.Long}";

    public const string Usage =
@"shcde-workshop-uploader: Steam Workshop uploader (drop-in for pdengine.steamugc.tool)

Modes (exactly one):
  -u, --update                 update item -i
  -n, --insert                 create a new item, then apply the fields below to it
  -r, --delete                 delete item -i
      --query                  list the logged-in user's published items for -a (read-only)
      --selftest               offline parser/printing checks, no Steam
      --dry-run                with -u/-n/-r: validate, run the read-only item check, stop before any write

Options:
  -a, --appid <id>             Steam app id (required except --selftest)
  -i, --item <id>              Workshop item id (-u, -r)
  -k, --specify-name <text>    title, printed and sent verbatim (""[SE] Name"" is fine)
  -d, --specify-desc <text>    description
  -z, --specify-desc-file <f>  description from a UTF-8 file (max 8000 characters)
  -s, --source-dir <dir>       content folder; omit for a metadata-only update
  -o, --source-icon <file>     preview image
  -h, --specify-visibility <v> Public, Private, FriendsOnly or Unlisted
  -c, --specify-change <text>  change note
  -t, --specify-tags <t,...>   tags: comma list and/or several values
  -w, --specify-depends <id>   add required-item dependencies (comma list and/or several values)
  -l, --specify-lang <lang>    language of this update (Steam API name, e.g. english)
  -m, --specify-metadata <s>   item metadata string
  -v, --verbose                more output
      --help, --version

Exit codes: 0 OK (Steam k_EResultOK), 1 Steam failure or refused field, 2 bad arguments or paths
(Steam not touched), 3 Steam not running / init failed, 4 Steam timeout, 10 unexpected error, 130 interrupted.";
}
