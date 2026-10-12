using System.Text;

namespace ShcdeWorkshopUploader;

/// <summary>
/// Offline checks of argument parsing, validation and printing. Never initializes Steam: it only calls
/// Cli.Parse and Plan.Build/Print, so a validation bug cannot turn a test case into a real upload.
/// </summary>
internal static class SelfTest
{
    private static readonly string[] Update = { "-a", "3024040", "-u", "-i", "3726034964" };
    private static int s_pass, s_fail;

    public static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "shcde-workshop-uploader-selftest-" + Guid.NewGuid().ToString("N"));
        string content = Path.Combine(root, "content");
        string empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(content);
        Directory.CreateDirectory(empty);
        string payload = Path.Combine(content, "mod.map");
        string preview = Path.Combine(root, "preview.png");
        string desc = Path.Combine(root, "desc.txt");
        string desc8000 = Path.Combine(root, "desc8000.txt");
        string desc8001 = Path.Combine(root, "desc8001.txt");
        string descBad = Path.Combine(root, "desc-cp1252.txt");
        const string descText = "[SE] Unit Stat Editor\r\n[/] {0} [red]x[/] [[y]]\nBahr at-Timsāḥ\n";
        File.WriteAllBytes(payload, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(preview, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        File.WriteAllText(desc, descText, new UTF8Encoding(true));
        File.WriteAllText(desc8000, new string('x', 8000));
        File.WriteAllText(desc8001, new string('x', 8001));
        File.WriteAllBytes(descBad, new byte[] { 0x42, 0x61, 0x68, 0x72, 0xE2, 0x20 });
        string missing = Path.Combine(root, "does-not-exist");

        try
        {
            Console.WriteLine("Selftest (offline, Steam is not initialized)");

            Title("title via -k", "[SE] Unit Stat Editor", With(Update, "-k", "[SE] Unit Stat Editor"));
            Title("markup/format title via --specify-name", "[[x]] {0} [/]", With(Update, "--specify-name", "[[x]] {0} [/]"));
            Title("title via --specify-name=", "[SE] Unit Stat Editor", With(Update, "--specify-name=[SE] Unit Stat Editor"));
            Title("title attached to -k", "[SE] X", With(Update, "-k[SE] X"));
            Title("title starting with a dash", "-[SE]-", With(Update, "-k", "-[SE]-"));
            Title("non-ASCII title", "Bahr at-Timsāḥ", With(Update, "-k", "Bahr at-Timsāḥ"));

            var (_, p, e) = Build(With(Update, "-z", desc, "-s", content, "-o", preview, "-h", "friendsonly", "-c", "[SE] note {0} [/]"));
            Check("description file read verbatim (UTF-8, BOM stripped)", p?.Description == descText, Errors(e));
            Check("change note kept verbatim", p?.ChangeNote == "[SE] note {0} [/]", Errors(e));
            Check("visibility is case-insensitive", p?.Visibility == Visibility.FriendsOnly, Errors(e));
            Check("content dir and preview resolved", p?.ContentDir == content && p.ContentFiles == 1 && p.PreviewFile == preview, Errors(e));
            Check("8000-character description accepted", Build(With(Update, "-z", desc8000)).Plan?.Description?.Length == 8000);

            (var o, p, e) = Build(With(Update, "-t", "Units,Stats", "Maps", "-v"));
            Check("tags: comma list plus several values, stops at next option",
                p?.Tags != null && p.Tags.SequenceEqual(new[] { "Units", "Stats", "Maps" }) && o.Verbose, Errors(e));
            (_, p, e) = Build(With(Update, "-w", "11,22", "33"));
            Check("dependencies: comma list plus several values", p != null && p.Dependencies.SequenceEqual(new ulong[] { 11, 22, 33 }), Errors(e));
            (o, p, e) = Build("-a", "3024040", "-uv", "-i", "3726034964");
            Check("grouped short flags -uv", p != null && o.Update && o.Verbose, Errors(e));
            Check("--query parses", Build("-a", "3024040", "--query").Plan?.Mode == Mode.Query);
            Check("--dry-run parses", Build(With(Update, "-k", "[SE] X", "--dry-run")).Plan?.DryRun == true);

            Fails("missing source dir", "source dir not found", With(Update, "-s", missing));
            Fails("empty source dir", "source dir is empty", With(Update, "-s", empty));
            Fails("missing preview image", "preview image not found", With(Update, "-o", missing + ".png"));
            Fails("missing description file", "description file not found", With(Update, "-z", missing + ".txt"));
            Fails("description over 8000 characters", "limit is 8000", With(Update, "-z", desc8001));
            Fails("description file not UTF-8", "not valid UTF-8", With(Update, "-z", descBad));
            Fails("-d and -z together", "not both", With(Update, "-d", "x", "-z", desc));
            Fails("unknown visibility", "must be Public", With(Update, "-h", "Everyone"));
            Fails("no mode", "no mode", "-a", "3024040", "-i", "3726034964");
            Fails("two modes", "only one", "-a", "3024040", "-u", "-r", "-i", "3726034964");
            Fails("-u without -i", "need -i", "-a", "3024040", "-u", "-k", "x");
            Fails("-n with -i", "not used with -n", "-a", "3024040", "-n", "-i", "3726034964");
            Fails("--query with item fields", "only used with -u or -n", "-a", "3024040", "--query", "-k", "x");
            Fails("missing -a", "-a/--appid is required", "-u", "-i", "3726034964");
            Fails("--dry-run with --query", "--dry-run is only used", "-a", "3024040", "--query", "--dry-run");
            Fails("unknown option", "unknown option", With(Update, "-q"));
            Fails("stray value", "unexpected argument", With(Update, "[SE] Unit Stat Editor"));
            Fails("empty title", "is empty", With(Update, "-k", ""));
            Fails("title over 128 UTF-8 bytes", "UTF-8 bytes", With(Update, "-k", new string('ā', 65)));
        }
        finally
        {
            foreach (var f in new[] { payload, preview, desc, desc8000, desc8001, descBad }) TryDelete(() => File.Delete(f));
            foreach (var d in new[] { content, empty, root }) TryDelete(() => Directory.Delete(d, recursive: false));
        }

        Console.WriteLine($"Selftest: {s_pass}/{s_pass + s_fail} passed");
        return s_fail == 0 ? ExitCodes.Ok : ExitCodes.Failed;
    }

    /// <summary>The title must come out of the parser unchanged and be printed on its own line unchanged.</summary>
    private static void Title(string name, string expected, string[] args)
    {
        var (o, p, e) = Build(args);
        string printed = "";
        if (p != null) { var w = new StringWriter(); p.Print(w); printed = w.ToString(); }
        bool line = printed.Split('\n').Any(l => l.TrimEnd('\r') == "  Title: " + expected);
        Check($"{name}: {expected}", o.Name == expected && line, $"parsed {Quote(o.Name)}; {Errors(e)}");
    }

    private static void Fails(string name, string expectedError, params string[] args)
    {
        var (_, p, e) = Build(args);
        Check($"rejected before Steam: {name}", p == null && e.Any(x => x.Contains(expectedError, StringComparison.Ordinal)),
            p != null ? "plan was accepted" : Errors(e));
    }

    private static (Options Options, Plan? Plan, List<string> Errors) Build(params string[] args)
    {
        var errors = new List<string>();
        Options o = Cli.Parse(args, errors);
        Plan? p = errors.Count == 0 ? Plan.Build(o, errors) : null;
        return (o, p, errors);
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { s_pass++; Console.WriteLine($"PASS {name}"); }
        else { s_fail++; Console.WriteLine($"FAIL {name}: {detail}"); }
    }

    private static string[] With(string[] head, params string[] tail) => head.Concat(tail).ToArray();
    private static string Errors(List<string> e) => e.Count == 0 ? "no errors" : "errors: " + string.Join("; ", e);
    private static string Quote(string? s) => s == null ? "null" : "\"" + s + "\"";

    private static void TryDelete(Action delete)
    {
        try { delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
