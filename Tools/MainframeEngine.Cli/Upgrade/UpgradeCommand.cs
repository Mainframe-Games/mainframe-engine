using System.Text;

namespace MainframeEngine.Cli.Upgrade;

/// <summary><c>mfe upgrade</c>: a project's files brought to the formats this engine writes (docs/upgrade/2.0/files.md).</summary>
internal static class UpgradeCommand
{
    public const string Usage = """
        mfe upgrade — bring a project's files to the formats this engine writes

          mfe upgrade --check     List what is old: legacy file names, old file formats and old type versions, and the
                                  code the 2.0 readiness rules (MF2xxx) flag. Writes nothing. Exit code 1 when a file is old.
          mfe upgrade             Rename and rewrite those files, then write upgrade-report.json at the project root.

          mfe upgrade baseline    Record what the game does (watched values, events, screenshots), or compare with
                                  --check: `mfe upgrade baseline help`.
          mfe upgrade verify      The same as `baseline --check`: does the upgraded game still do what the baseline recorded?

        Options: --project <dir>, --json (the report on stdout), --force (run on a git tree with uncommitted changes),
        --no-code (skip the build that lists the MF2xxx diagnostics), --solution <file> (the project or solution that build uses;
        default: the only .slnx, .sln or .csproj at the project root).
        The tool never touches a file a newer engine wrote (nothing is written then), and never the player's own files
        (settings.json, saves). Running it twice changes nothing the second time.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0 && args[0] == "baseline")
            return BaselineCommand.Run(args[1..], output, error);
        if (args.Length > 0 && args[0] == "verify")
            return BaselineCommand.Run(["--check", .. args[1..]], output, error);
        if (args.Length > 0 && args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return 0;
        }

        var command = new CommandLine(args, MfeCli.Flags);
        var check = command.Flag("--check");
        var json = command.Flag("--json");
        var force = command.Flag("--force");
        var noCode = command.Flag("--no-code");
        var solution = command.Option("--solution");
        var root = MfeProject.FindRoot(command.Option("--project"));
        command.EnsureAllUsed();
        if (command.Positionals.Count > 0)
            throw new UsageException($"unexpected argument '{command.Positionals[0]}'");

        var plan = ProjectUpgrade.Plan(root);
        if (!check && plan.Errors.Count == 0 && plan.Files.Count > 0 && !force && ProjectUpgrade.UncommittedChanges(root) is { Count: > 0 } dirty)
        {
            throw new InputException(
                $"{root} has uncommitted changes ({dirty[0]}{(dirty.Count > 1 ? $" and {dirty.Count - 1} more" : string.Empty)}). "
                + "Commit or stash them so the upgrade is one reviewable diff, or pass --force.");
        }

        // The MF2xxx list needs a build, so only --check pays for it.
        var code = check && !noCode ? ReadinessScan.Run(root, solution, error) : null;
        var apply = !check && plan.Errors.Count == 0 && plan.Files.Count > 0;
        if (apply)
            ProjectUpgrade.Apply(root, plan, code);

        if (json)
            output.WriteLine(Encoding.UTF8.GetString(ProjectUpgrade.Report(plan, code, applied: apply)).TrimEnd());
        else
            WriteText(plan, code, check, apply, output);
        foreach (var problem in plan.Errors)
            error.WriteLine($"mfe: {problem}");
        if (plan.Errors.Count > 0 && !check)
            error.WriteLine("Nothing was written.");
        return plan.Errors.Count > 0 || (check && plan.Files.Count > 0) ? 1 : 0;
    }

    private static void WriteText(UpgradePlan plan, IReadOnlyList<CodeDiagnostic>? code, bool check, bool applied, TextWriter output)
    {
        foreach (var change in plan.Files)
        {
            var parts = new List<string>();
            if (change.RenamedFrom is { } old)
                parts.Add($"renamed from {Path.GetFileName(old)}");
            if (change.Kind is not null)
                parts.Add($"{change.Kind} format {change.From} → {change.To}");
            foreach (var type in change.Types)
                parts.Add($"{type.Type} v{type.From} → v{type.To}");
            if (change.PathsRewritten)
                parts.Add("legacy file names in it updated");
            output.WriteLine($"{change.Path}: {string.Join("; ", parts)}");
        }

        foreach (var skipped in plan.Skipped)
            output.WriteLine($"{skipped}: left alone, its new name is already taken");
        foreach (var warning in plan.Warnings)
            output.WriteLine($"warning: {warning}");
        if (code is not null)
        {
            foreach (var diagnostic in code)
                output.WriteLine($"{diagnostic.File}({diagnostic.Line}): {diagnostic.Id}: {diagnostic.Message}");
            if (code.Count > 0)
                output.WriteLine($"{code.Count} place(s) in code the 2.0 guide covers (docs/upgrade/2.0). They do not fail a build.");
        }

        if (plan.Files.Count == 0)
            output.WriteLine("Every file is in the format this engine writes.");
        else if (applied)
            output.WriteLine($"Upgraded {plan.Files.Count} file(s). Report: {ProjectUpgrade.ReportFileName}");
        else if (check)
            output.WriteLine($"{plan.Files.Count} file(s) to upgrade. Run 'mfe upgrade' to rewrite them.");
    }
}
