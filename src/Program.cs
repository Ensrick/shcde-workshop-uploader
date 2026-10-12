using System.Reflection;
using System.Text;

namespace ShcdeWorkshopUploader;

internal static class Program
{
    private static int Main(string[] args)
    {
        // UTF-8 so titles such as "Bahr at-Timsāḥ" survive; the console's previous code page is restored on exit.
        Encoding? previous = null;
        try { previous = Console.OutputEncoding; Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: unexpected failure: {ex}");
            return ExitCodes.Unexpected;
        }
        finally
        {
            if (previous != null) { try { Console.OutputEncoding = previous; } catch (IOException) { } }
        }
    }

    internal static int Run(IReadOnlyList<string> args)
    {
        var errors = new List<string>();
        Options o = Cli.Parse(args, errors);
        if (errors.Count == 0 && o.Help) { Console.WriteLine(Cli.Usage); return ExitCodes.Ok; }
        if (errors.Count == 0 && o.Version) { Console.WriteLine($"shcde-workshop-uploader {Version}"); return ExitCodes.Ok; }
        if (errors.Count == 0 && o.SelfTest) return SelfTest.Run();

        Plan? plan = errors.Count == 0 ? Plan.Build(o, errors) : null;
        if (plan == null)
        {
            foreach (var e in errors) Console.Error.WriteLine($"Error: {e}");
            Console.Error.WriteLine("Nothing was sent to Steam. Run with --help for usage.");
            return ExitCodes.Usage;
        }

        plan.Print(Console.Out);
        return SteamRunner.Run(plan);
    }

    internal static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
}
