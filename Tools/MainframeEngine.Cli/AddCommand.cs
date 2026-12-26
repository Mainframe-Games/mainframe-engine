using System.Text;
using System.Text.RegularExpressions;

namespace MainframeEngine.Cli;

/// <summary><c>mfe add</c>: what a game can have beside the engine, put into its projects (docs/audio/daw.md#adding-studio-to-a-game).</summary>
internal static partial class AddCommand
{
    public const string Usage = """
        mfe add — put an optional part of the engine into the game

          mfe add studio          Studio, the music editor, in Debug builds: then `mfe music open`
          mfe add dlss            NVIDIA DLSS on this machine, for every game: downloads it from NVIDIA and compiles the
                                  engine's shim (Linux; --accept-license, --force)

        Studio: a game made against a package gets a PackageReference in its *.Desktop.csproj, one made against a checkout of the engine gets
        MainframeStudio in its Directory.Build.props. Nothing is written when it is there already.
        Options: --project <dir>, --desktop <csproj> (default: the only *.Desktop.csproj in the project).
        """;

    private const string Package = "MainframeEngine.Studio";
    private const string Property = "MainframeStudio";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        if (args[0] == "dlss")
            return AddDlss.Run(new CommandLine(args[1..], MfeCli.Flags), output);
        if (args[0] != "studio")
            throw new UsageException($"there is no '{args[0]}' to add, only studio and dlss");
        var command = new CommandLine(args[1..], MfeCli.Flags);
        var root = MfeProject.FindRoot(command.Option("--project"));
        var desktop = command.Option("--desktop") is { } given ? Path.GetFullPath(given) : Upgrade.BaselineCommand.FindDesktop(root);
        command.EnsureAllUsed();
        if (command.Positionals.Count > 0)
            throw new UsageException($"unexpected argument '{command.Positionals[0]}'");
        if (!File.Exists(desktop))
            throw new InputException($"{desktop} does not exist.");

        // A game built against a checkout imports the engine's build/MainframeGame.props from its own props.
        var props = Path.Combine(root, "Directory.Build.props");
        var ofCheckout = File.Exists(props) && ImportOfCheckout().IsMatch(File.ReadAllText(props));
        var (file, what) = ofCheckout ? (props, $"{Property}=true") : (desktop, $"the package {Package}");
        var name = Path.GetRelativePath(root, file);
        var text = Read(file, out var encoding);
        var changed = ofCheckout ? WithProperty(text) : WithPackage(text, VersionFor(root, props, desktop));
        if (changed is null)
        {
            output.WriteLine($"{name} has {what} already.");
            return 0;
        }

        File.WriteAllText(file, changed, encoding);
        output.WriteLine($"{name}: added {what}. Debug builds of the game now have Studio: mfe music open");
        return 0;
    }

    /// <summary>The project text with the property set before the engine's props are imported, or null when it is true already.</summary>
    internal static string? WithProperty(string text)
    {
        var plain = WithoutComments(text);
        if (PropertyElement().Match(plain) is { Success: true } set)
        {
            var value = set.Groups["value"];
            return value.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)
                ? null
                : string.Concat(text.AsSpan(0, value.Index), "true", text.AsSpan(value.Index + value.Length));
        }

        var line = StartOfLine(text, ImportOfCheckout().Match(plain).Index);
        return text.Insert(line, Lines(text,
            "  <!-- Debug builds have Studio, the music editor: .mainframe/mfe music open -->",
            "  <PropertyGroup>",
            $"    <{Property}>true</{Property}>",
            "  </PropertyGroup>"));
    }

    /// <summary>The project text with the package, or null when it is there already.</summary>
    internal static string? WithPackage(string text, string version)
    {
        var plain = WithoutComments(text);
        if (PackageReference().IsMatch(plain))
            return null;
        var end = plain.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (end < 0)
            throw new InputException("the project file has no </Project>.");
        return text.Insert(StartOfLine(text, end), Lines(text,
            "",
            "  <!-- Studio, the music editor, in Debug builds: .mainframe/mfe music open -->",
            "  <ItemGroup>",
            $"    <PackageReference Include=\"{Package}\" Version=\"{version}\" />",
            "  </ItemGroup>"));
    }

    // Studio's version is the engine's: the property that the template sets, else what the game's reference to the engine says.
    private static string VersionFor(string root, string props, string desktop)
    {
        if (File.Exists(props) && WithoutComments(File.ReadAllText(props)).Contains("<MainframeEngineVersion", StringComparison.Ordinal))
            return "$(MainframeEngineVersion)";
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 };
        foreach (var project in Directory.EnumerateFiles(root, "*.csproj", options).Prepend(desktop))
            if (EngineReference().Match(WithoutComments(File.ReadAllText(project))) is { Success: true } reference)
                return VersionAttribute().Match(reference.Value) is { Success: true } version
                    ? version.Groups["version"].Value
                    : throw new InputException($"{Path.GetRelativePath(root, project)} states no version for MainframeEngine: add {Package} with the engine's version where the game's versions are.");
        throw new InputException("no project of the game has a PackageReference to MainframeEngine, and its Directory.Build.props does not import the engine's build/MainframeGame.props.");
    }

    // Comments blanked, so that what is found is at the same place in the text.
    private static string WithoutComments(string text) => Comment().Replace(text, static comment => new string(' ', comment.Length));

    private static int StartOfLine(string text, int index)
    {
        var start = index;
        while (start > 0 && text[start - 1] is (' ' or '\t'))
            start--;
        return start == 0 || text[start - 1] == '\n' ? start : index;
    }

    private static string Lines(string text, params string[] lines)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return string.Join(newLine, lines) + newLine;
    }

    private static string Read(string file, out Encoding encoding)
    {
        using var reader = new StreamReader(file, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        encoding = reader.CurrentEncoding;
        return text;
    }

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("""<Import\s[^>]*MainframeGame\.props""")]
    private static partial Regex ImportOfCheckout();

    [GeneratedRegex("""<MainframeStudio(\s[^>]*)?>(?<value>[^<]*)</MainframeStudio>""")]
    private static partial Regex PropertyElement();

    [GeneratedRegex("""<PackageReference\s[^>]*Include\s*=\s*["']MainframeEngine\.Studio["']""")]
    private static partial Regex PackageReference();

    [GeneratedRegex("""<PackageReference\s[^>]*Include\s*=\s*["']MainframeEngine["'][^>]*>""")]
    private static partial Regex EngineReference();

    [GeneratedRegex("""\sVersion\s*=\s*["'](?<version>[^"']+)["']""")]
    private static partial Regex VersionAttribute();
}
