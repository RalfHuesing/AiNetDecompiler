using System.Text;
using System.Text.RegularExpressions;

namespace AiNetDecompiler.Tests.Repository;

/// <summary>
/// Enforces this repository's own code and file rules with plain text scans (no Roslyn, no processes).
/// Exceptions name the file and the reason. Do not add exceptions for new code; delete an entry as soon
/// as its file stops violating the rule (a stale entry fails the rule).
/// </summary>
[Trait("Category", "Unit")]
public sealed class RepositoryRulesTests
{
    private const int MaxLinesPerCsFile = 800;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(30);

    private static readonly IReadOnlyDictionary<string, string> FileSizeExceptions = Exceptions();

    private static readonly IReadOnlyDictionary<string, string> CatchExceptions = Exceptions();

    private static readonly IReadOnlyDictionary<string, string> HookExceptions = Exceptions();

    private static readonly IReadOnlyDictionary<string, string> NullForgivingExceptions = Exceptions();

    private static readonly IReadOnlyDictionary<string, string> NumberedCommentExceptions = Exceptions();

    private static readonly IReadOnlyDictionary<string, string> MixedLineEndingExceptions = Exceptions();

    private static readonly string[] RepositoryRootExcludedDirectories =
        [".git", ".claude", "TestResults", "temp", "deploy"];

    private static readonly string[] AnyLevelExcludedDirectories = ["bin", "obj"];

    private static readonly HashSet<string> LineEndingExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".props", ".targets", ".slnx", ".json", ".md", ".mdc", ".ps1", ".yml",
        ".editorconfig", ".gitattributes", ".gitignore"
    };

    private const string CatchCondition = @"\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)";

    private static readonly Regex TypedCatchWithEmptyBlock = new(
        @"\bcatch\b(?:\s*\(\s*[\w\.:]+(?:\s+\w+)?\s*\))?(?:\s*when\s*" + CatchCondition + @")?\s*\{\s*\}",
        RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex BareCatchBlockStart = new(
        @"\bcatch\b(?:\s*when\s*" + CatchCondition + @")?\s*\{",
        RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex Rethrow = new(@"\bthrow\s*;", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex ForTestingIdentifier = new(@"\b\w*ForTesting\w*\b", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex HookMember = new(
        @"\b(?:Action|Func)(?:<[^;{}\r\n]*>)?\??\s+(?:[Bb]efore|[Aa]fter|[Oo]n)(?:[A-Z]\w*)?\b",
        RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex NullForgiving = new(@"\b(?:null|default)!(?!=)", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex NumberedComment = new(
        @"^\s*//\s*(?:\d+[\.\)]|Step\s*\d).*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline, MatchTimeout);

    private const string SelfPath = "tests/AiNetDecompiler.Tests/Repository/RepositoryRulesTests.cs";

    private static readonly Regex SystemTempUsage = new(
        @"GetTempPath|GetTempFileName|\$env:TEMP|\$env:TMP|New-TemporaryFile",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, MatchTimeout);

    private static readonly Lazy<string> RepositoryRoot = new(SolutionRootLocator.Find);

    private static readonly Lazy<IReadOnlyList<ScannedFile>> CsFiles = new(() => ReadFiles(
        new[] { "src", "tests" }.Select(root => Path.Combine(RepositoryRoot.Value, root)),
        AnyLevelExcludedDirectories,
        [],
        path => string.Equals(Path.GetExtension(path), ".cs", StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public void CsFiles_HaveAtMost800PhysicalLines()
    {
        var violations = CsFiles.Value
            .Select(file => (file, lines: CountPhysicalLines(file.Text)))
            .Where(entry => entry.lines > MaxLinesPerCsFile)
            .Select(entry => new Violation(entry.file.Path, 0, $"{entry.lines} lines"))
            .ToList();

        AssertRule(
            $"Every .cs file under src/ and tests/ has at most {MaxLinesPerCsFile} physical lines.",
            "Split the file by responsibility into cohesive files, moving whole types or test methods without changing them.",
            FileSizeExceptions,
            violations);
    }

    [Fact]
    public void Src_HasNoSilentOrBareCatchWithoutRethrow()
    {
        var violations = new List<Violation>();
        foreach (var file in SourceFiles())
        {
            var masked = file.Masked.Value;
            violations.AddRange(TypedCatchWithEmptyBlock.Matches(masked).Select(match =>
                new Violation(file.Path, LineOf(masked, match.Index), "catch block is empty or contains only a comment")));

            foreach (Match match in BareCatchBlockStart.Matches(masked))
            {
                var open = match.Index + match.Length - 1;
                var block = masked[(open + 1)..FindClosingBrace(masked, open, file.Path)];
                if (block.AsSpan().Trim().Length > 0 && !Rethrow.IsMatch(block))
                {
                    violations.Add(new Violation(file.Path, LineOf(masked, match.Index), "bare catch without 'throw;'"));
                }
            }
        }

        AssertRule(
            "src/ has no catch with an empty block or a comment-only block, and no bare catch without an exception type that does not rethrow.",
            "Catch the specific expected exception and handle or log it with a stated reason, or let it propagate; never swallow it.",
            CatchExceptions,
            violations);
    }

    [Fact]
    public void Src_HasNoTestHooksOrForTestingIdentifiers()
    {
        var violations = new List<Violation>();
        foreach (var file in SourceFiles())
        {
            var masked = file.Masked.Value;
            violations.AddRange(ForTestingIdentifier.Matches(masked).Select(match =>
                new Violation(file.Path, LineOf(masked, match.Index), $"identifier '{match.Value}' contains 'ForTesting'")));
            violations.AddRange(HookMember.Matches(masked).Select(match =>
                new Violation(file.Path, LineOf(masked, match.Index), $"delegate member '{match.Value}' is named Before/After/On")));
        }

        AssertRule(
            "src/ has no identifier containing 'ForTesting' and no Action/Func property, field or parameter whose name starts with Before, After or On.",
            "Replace the hook with a real injected dependency (for example TimeProvider or an injected loader) that tests can substitute.",
            HookExceptions,
            violations);
    }

    [Fact]
    public void Src_HasNoNullForgivingNullOrDefault()
    {
        var violations = new List<Violation>();
        foreach (var file in SourceFiles())
        {
            var masked = file.Masked.Value;
            violations.AddRange(NullForgiving.Matches(masked).Select(match =>
                new Violation(file.Path, LineOf(masked, match.Index), $"'{match.Value}'")));
        }

        AssertRule(
            "src/ contains no 'null!' and no 'default!'.",
            "Express the state with a nullable or non-nullable type, a result type or a nullability attribute instead of suppressing the warning.",
            NullForgivingExceptions,
            violations);
    }

    [Fact]
    public void Src_HasNoNumberedOrStepComments()
    {
        var violations = new List<Violation>();
        foreach (var file in SourceFiles())
        {
            violations.AddRange(NumberedComment.Matches(file.Text).Select(match =>
                new Violation(file.Path, LineOf(file.Text, match.Index), match.Value.Trim())));
        }

        AssertRule(
            "src/ has no comment line that starts with a number ('1.', '2)') or 'Step N'.",
            "Delete the narrating comment or split the method into named steps; keep only comments that explain non-obvious intent.",
            NumberedCommentExceptions,
            violations);
    }

    [Fact]
    public void TextFiles_HaveNoMixedLineEndings()
    {
        var root = RepositoryRoot.Value;
        var files = ReadFiles(
            [root],
            AnyLevelExcludedDirectories,
            RepositoryRootExcludedDirectories,
            path => LineEndingExtensions.Contains(Path.GetExtension(path)));

        var violations = new List<Violation>();
        foreach (var file in files)
        {
            var crlf = 0;
            var lf = 0;
            for (var index = 0; index < file.Text.Length; index++)
            {
                if (file.Text[index] != '\n')
                {
                    continue;
                }

                if (index > 0 && file.Text[index - 1] == '\r')
                {
                    crlf++;
                }
                else
                {
                    lf++;
                }
            }

            if (crlf > 0 && lf > 0)
            {
                violations.Add(new Violation(file.Path, 0, $"{crlf} CRLF and {lf} LF line endings"));
            }
        }

        AssertRule(
            "No tracked-type text file mixes CRLF and LF line endings (all-LF and all-CRLF files are both allowed).",
            "Convert the file to a single line-ending style, keeping the style the file mostly uses.",
            MixedLineEndingExceptions,
            violations);
    }

    [Fact]
    public void SourcesTestsAndScripts_DoNotUseSystemTemp()
    {
        var files = ReadFiles(
            new[] { "src", "tests", "scripts" }.Select(root => Path.Combine(RepositoryRoot.Value, root)),
            AnyLevelExcludedDirectories,
            [],
            path => Path.GetExtension(path) is ".cs" or ".ps1");

        var violations = new List<Violation>();
        foreach (var file in files.Where(file => file.Path != SelfPath))
        {
            violations.AddRange(SystemTempUsage.Matches(file.Text).Select(match =>
                new Violation(file.Path, LineOf(file.Text, match.Index), $"'{match.Value}'")));
        }

        AssertRule(
            "src/, tests/ and scripts/ never use the system temp directory.",
            "Create temporary files below the repository's gitignored temp/ folder (TestTempDirectory in tests).",
            Exceptions(),
            violations);
    }

    private static IReadOnlyList<ScannedFile> SourceFiles() =>
        CsFiles.Value.Where(file => file.Path.StartsWith("src/", StringComparison.Ordinal)).ToList();

    private static void AssertRule(
        string rule,
        string fix,
        IReadOnlyDictionary<string, string> exceptions,
        IReadOnlyList<Violation> violations)
    {
        var problems = new StringBuilder();

        var unexpected = violations
            .Where(violation => !exceptions.ContainsKey(violation.Path))
            .GroupBy(violation => violation.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unexpected.Count > 0)
        {
            problems.AppendLine($"Violations ({unexpected.Count} files). Fix: {fix}");
            foreach (var group in unexpected)
            {
                foreach (var violation in group)
                {
                    var location = violation.Line > 0 ? $"{violation.Path}:{violation.Line}" : violation.Path;
                    problems.AppendLine($"  {location}: {violation.Detail}");
                }
            }
        }

        var violatingPaths = violations.Select(violation => violation.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = exceptions
            .Where(exception => !violatingPaths.Contains(exception.Key))
            .OrderBy(exception => exception.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (stale.Count > 0)
        {
            problems.AppendLine("Stale exception entries (the file no longer violates the rule or no longer exists). Remove them from the exception list of this rule:");
            foreach (var entry in stale)
            {
                var state = File.Exists(Path.Combine(RepositoryRoot.Value, entry.Key)) ? "no longer violates" : "does not exist";
                problems.AppendLine($"  {entry.Key} ({state}; owner: {entry.Value})");
            }
        }

        var blankOwners = exceptions.Where(exception => string.IsNullOrWhiteSpace(exception.Value)).Select(exception => exception.Key).ToList();
        if (blankOwners.Count > 0)
        {
            problems.AppendLine($"Exception entries without an owner or reason: {string.Join(", ", blankOwners)}");
        }

        Assert.True(problems.Length == 0, $"Repository rule violated: {rule}{Environment.NewLine}{problems}");
    }

    private static IReadOnlyDictionary<string, string> Exceptions(params (string Path, string Owner)[] entries)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, owner) in entries)
        {
            result.Add(path, owner);
        }

        return result;
    }

    private static List<ScannedFile> ReadFiles(
        IEnumerable<string> roots,
        IReadOnlyCollection<string> anyLevelExcluded,
        IReadOnlyCollection<string> rootLevelExcluded,
        Func<string, bool> include)
    {
        var repositoryRoot = RepositoryRoot.Value;
        var files = new List<ScannedFile>();
        foreach (var root in roots)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var path in Directory.EnumerateFiles(directory).Where(include))
                {
                    var relative = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
                    files.Add(new ScannedFile(relative, File.ReadAllText(path)));
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var name = Path.GetFileName(child);
                    var excluded = anyLevelExcluded.Contains(name, StringComparer.OrdinalIgnoreCase)
                        || (string.Equals(directory, repositoryRoot, StringComparison.OrdinalIgnoreCase)
                            && rootLevelExcluded.Contains(name, StringComparer.OrdinalIgnoreCase));
                    if (!excluded)
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        return files;
    }

    private static int CountPhysicalLines(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var lines = text.Count(character => character == '\n');
        return text[^1] == '\n' ? lines : lines + 1;
    }

    private static int LineOf(string text, int index)
    {
        var line = 1;
        for (var position = 0; position < index; position++)
        {
            if (text[position] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static int FindClosingBrace(string maskedText, int openIndex, string path)
    {
        var depth = 0;
        for (var index = openIndex; index < maskedText.Length; index++)
        {
            if (maskedText[index] == '{')
            {
                depth++;
            }
            else if (maskedText[index] == '}' && --depth == 0)
            {
                return index;
            }
        }

        throw new InvalidOperationException($"The repository rule scanner found an unbalanced brace in '{path}'.");
    }

    private sealed class ScannedFile
    {
        public ScannedFile(string path, string text)
        {
            Path = path;
            Text = text;
            Masked = new Lazy<string>(() => CSharpTextMask.Apply(text, path));
        }

        public string Path { get; }

        public string Text { get; }

        public Lazy<string> Masked { get; }
    }

    private sealed record Violation(string Path, int Line, string Detail);
}
