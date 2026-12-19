using System.Drawing;
using System.Reflection;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Blazilla;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// Holds the UI sources to what the installed FluentUI really accepts: a removed parameter still compiles and renders
/// as a stray HTML attribute, and stylesheets and selectors fail as silently.
/// </summary>
public partial class UiSourceAuditTests
{
    /// <summary>
    /// Found by walking up from the test binaries; it marks the directory the projects live in.
    /// </summary>
    const string SolutionFileName = "Askyl.Dsm.WebHosting.slnx";

    const string BindPrefix = "@bind-";

    /// <summary>
    /// Four variants of thousands of icons, 21.6 MiB on every NAS for the few the interface shows.
    /// </summary>
    const string IconPackage = "Microsoft.FluentUI.AspNetCore.Components.Icons";

    static readonly string[] AuditedProjects = ["Askyl.Dsm.WebHosting.Ui"];

    /// <summary>
    /// Assemblies whose components the sources use. A tag that resolves to none of them is plain HTML, a
    /// child-content slot such as <c>&lt;ChildContent&gt;</c>, or a C# generic argument, and is not audited.
    /// </summary>
    static readonly Assembly[] ComponentAssemblies =
    [
        typeof(FluentButton).Assembly,
        typeof(FluentValidator).Assembly,
        typeof(Routes).Assembly,
        typeof(EditForm).Assembly,
        typeof(RouteView).Assembly,
    ];

    /// <summary>
    /// Components that fetch a script from a public CDN at runtime, which the CSP refuses: FluentNumberInput
    /// loads IMask from unpkg.com on first render, FluentSortableList loads Sortable.
    /// </summary>
    static readonly string[] CdnBackedComponents = ["FluentNumberInput", "FluentSortableList"];

    /// <summary>
    /// <c>MaskPattern</c> makes FluentTextInput load IMask from the same CDN.
    /// </summary>
    static readonly string[] CdnBackedParameters = ["MaskPattern"];

    /// <summary>
    /// Component types by the name a tag uses. A generic component is declared <c>Name`1</c> and written <c>Name</c>.
    /// </summary>
    static readonly Dictionary<string, Type> ComponentsByTag = ComponentAssemblies
        .SelectMany(assembly => assembly.GetTypes())
        .Where(type => !type.IsNested && !type.IsAbstract && typeof(IComponent).IsAssignableFrom(type))
        .GroupBy(type => type.Name.Split('`')[0], StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    /// <summary>
    /// One component tag as written in a source file.
    /// </summary>
    sealed record AuditedTag(string Location, string Name, Type? Component, IReadOnlyList<string> Attributes);

    [GeneratedRegex(@"@\*.*?\*@|<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"<([A-Z][A-Za-z0-9]*)")]
    private static partial Regex TagStart();

    [GeneratedRegex(@"\.Show(Error|Info|Warning|Success|Confirmation|MessageBox)Async\(")]
    private static partial Regex DirectMessageBoxCall();

    [GeneratedRegex(@"\.Log(Trace|Debug|Information|Warning|Error|Critical)?\s*[<(]")]
    private static partial Regex DirectLoggerCall();

    [GeneratedRegex(@"public sealed class (?<name>[A-Za-z0-9]+)\(\) : Icon\(")]
    private static partial Regex GeneratedIcon();

    /// <summary>
    /// FluentUI 4 design tokens, which FluentUI 5 defines nowhere and aliases to nothing, and the elements and
    /// classes of FluentUI 4 components that no longer render. Comments are not matched: only <c>var(...)</c> uses.
    /// </summary>
    [GeneratedRegex(@"var\(\s*--(neutral|accent|type-ramp|design-unit|body-font)[a-z0-9-]*|fluent-(toolbar|text-field|number-field|dialog-header|dialog-footer)\b")]
    private static partial Regex FluentUi4OnlyReference();

    /// <summary>
    /// What holds no colour value: escapes, comments, strings (escapes included, so a quoted <c>url("a)b.png")</c> ends
    /// where it should, and never past a line break, which CSS strings cannot hold, so a stray quote hides nothing after
    /// its line) and unquoted <c>url(...)</c>.
    /// </summary>
    [GeneratedRegex(@"\\.|/\*.*?\*/|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'|url\(\s*[^""'\s)][^)]*\)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CssNoise();

    /// <summary>
    /// A declaration and its value, wherever it starts (a line, after <c>;</c>, <c>{</c> or a nested rule's <c>}</c>),
    /// custom and vendor-prefixed properties and values over several lines included; a selector such as
    /// <c>button:not(.red) {</c> ends with <c>{</c> instead.
    /// </summary>
    [GeneratedRegex(@"(?:^|[;{}])\s*(?:--[\w-]+|-?[A-Za-z_][\w-]*)\s*:(?<value>[^;{}]+)(?=[;}])", RegexOptions.Multiline)]
    private static partial Regex Declaration();

    /// <summary>
    /// A colour written as a value: hexadecimal, a colour function, or <c>light-dark()</c>, which follows
    /// <c>color-scheme</c> as the system colours do.
    /// </summary>
    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|\b(rgba?|hsla?|hwb|lab|lch|oklab|oklch|color|light-dark)\(", RegexOptions.IgnoreCase)]
    private static partial Regex LiteralColour();

    /// <summary>
    /// A whole CSS identifier, so <c>blink-red</c> is not <c>red</c> and <c>var(--colorX)</c> holds none.
    /// </summary>
    [GeneratedRegex(@"(?<![\w-])[A-Za-z][\w-]*")]
    private static partial Regex Identifier();

    /// <summary>
    /// CSS Color 4's system colours follow <c>color-scheme</c>, which FluentUI 5 never sets: on its dark theme they stay
    /// light, as the native dialogs' default text once did.
    /// </summary>
    static readonly string[] CssSystemColours =
    [
        "AccentColor", "AccentColorText", "ActiveText", "ButtonBorder", "ButtonFace", "ButtonText", "Canvas", "CanvasText",
        "Field", "FieldText", "GrayText", "Highlight", "HighlightText", "LinkText", "Mark", "MarkText", "SelectedItem",
        "SelectedItemText", "VisitedText",
    ];

    /// <summary>
    /// CSS's named colours as .NET knows them, with the <c>grey</c> spellings .NET lacks, and the system colours;
    /// <c>transparent</c> has no colour for a theme to switch. Declared after <see cref="CssSystemColours"/>, which it reads.
    /// </summary>
    static readonly HashSet<string> NamedColours = new(Enum.GetValues<KnownColor>()
        .Where(known => known != KnownColor.Transparent && !System.Drawing.Color.FromKnownColor(known).IsSystemColor)
        .Select(known => known.ToString())
        .SelectMany(name => new[] { name, name.Replace("Gray", "Grey", StringComparison.Ordinal) })
        .Concat(CssSystemColours), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Each declaration of a stylesheet whose value writes a colour, with its line. Comments, strings and URLs are blanked
    /// first, their line breaks kept so positions still give lines.
    /// </summary>
    static IEnumerable<(int Line, string Declaration)> LiteralColours(string css)
    {
        var code = CssNoise().Replace(css, noise => new string([.. noise.Value.Select(character => character == '\n' ? character : ' ')]));

        return Declaration().Matches(code)
            .Where(declaration => declaration.Groups["value"].Value is var value
                && (LiteralColour().IsMatch(value) || Identifier().Matches(value).Any(identifier => NamedColours.Contains(identifier.Value))))
            .Select(declaration => (code.AsSpan(0, declaration.Groups["value"].Index).Count('\n') + 1,
                declaration.Value.TrimStart(';', '{', '}').ReplaceLineEndings(" ").Trim()));
    }

    internal static string SourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"{SolutionFileName} not found above {AppContext.BaseDirectory}");
    }

    static IEnumerable<string> SourceFiles(string pattern)
    {
        var root = SourceRoot();
        var excluded = new[] { $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}" };

        return AuditedProjects
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), pattern, SearchOption.AllDirectories))
            .Where(path => !excluded.Any(segment => path.Contains(segment, StringComparison.Ordinal)));
    }

    static IReadOnlyList<AuditedTag> Tags()
    {
        var root = SourceRoot();

        return [.. SourceFiles("*.razor").SelectMany(path => ParseTags(Path.GetRelativePath(root, path), File.ReadAllText(path)))];
    }

    static IEnumerable<AuditedTag> ParseTags(string file, string source)
    {
        // Blanked rather than removed, so line numbers stay true
        var text = Comments().Replace(source, comment => new string(' ', comment.Length));

        foreach (Match match in TagStart().Matches(text))
        {
            var name = match.Groups[1].Value;
            var line = text.AsSpan(0, match.Index).Count('\n') + 1;
            var component = ComponentsByTag.GetValueOrDefault(name);

            yield return new($"{file}:{line}", name, component, ReadAttributeNames(text, match.Index + match.Length));
        }
    }

    /// <summary>
    /// Reads attribute names up to the end of the tag. Values are skipped with their parentheses balanced,
    /// so <c>Property="@(i => i.Name)"</c> or <c>Disabled="@(x == null)"</c> do not end the tag early.
    /// </summary>
    static List<string> ReadAttributeNames(string text, int position)
    {
        List<string> names = [];

        while (position < text.Length)
        {
            while (position < text.Length && Char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            var start = position;

            while (position < text.Length && (Char.IsLetterOrDigit(text[position]) || text[position] is '@' or '-' or ':' or '.' or '_'))
            {
                position++;
            }

            // '>' or '/>' ends the tag; anything else means this was C#, such as List<FluentButton>
            if (position == start)
            {
                return names;
            }

            names.Add(text[start..position]);

            if (position < text.Length && text[position] == '=')
            {
                position = SkipValue(text, position + 1);
            }
        }

        return names;
    }

    static int SkipValue(string text, int position)
    {
        if (position >= text.Length || text[position] is not ('"' or '\''))
        {
            while (position < text.Length && !Char.IsWhiteSpace(text[position]) && text[position] is not ('>' or '/'))
            {
                position++;
            }

            return position;
        }

        var quote = text[position++];
        var depth = 0;

        for (; position < text.Length; position++)
        {
            switch (text[position])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                default:
                    if (text[position] == quote && depth <= 0)
                    {
                        return position + 1;
                    }

                    break;
            }
        }

        return position;
    }

    /// <summary>
    /// Whether an attribute reaches a declared parameter, ignoring case as Blazor does. Directives other than <c>@bind-</c>
    /// are Blazor's own; a lowercase or hyphenated name, such as <c>aria-label</c>, is an HTML attribute passed through.
    /// </summary>
    static bool IsDeclared(Type component, string attribute)
    {
        if (attribute.StartsWith('@'))
        {
            if (!attribute.StartsWith(BindPrefix, StringComparison.Ordinal))
            {
                return true;
            }

            attribute = attribute[BindPrefix.Length..].Split(':')[0];
        }
        else if (attribute.Contains('-') || attribute.All(Char.IsLower))
        {
            return true;
        }

        var parameters = component
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.IsDefined(typeof(ParameterAttribute), inherit: true))
            .Select(property => property.Name)
            .Concat(component.IsGenericTypeDefinition ? component.GetGenericArguments().Select(argument => argument.Name) : []);

        return parameters.Contains(attribute, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheAudit_FindsTagsFromEveryAssemblyItCovers()
    {
        // Guard: a parser that found nothing, or a root pointing at the wrong directory, would pass every assertion below.
        var covered = Tags().Where(tag => tag.Component is not null).Select(tag => tag.Component!.Assembly).ToHashSet();

        Assert.All(ComponentAssemblies, assembly => Assert.Contains(assembly, covered));
    }

    [Fact]
    public void EveryAttribute_IsAParameterOfItsComponent()
    {
        string[] undeclared = [.. Tags()
            .Where(tag => tag.Component is not null)
            .SelectMany(tag => tag.Attributes.Where(attribute => !IsDeclared(tag.Component!, attribute)).Select(attribute => $"{tag.Location} <{tag.Name}> {attribute}"))];

        AssertNone(undeclared);
    }

    [Fact]
    public void NoComponent_LoadsAScriptFromACdn()
    {
        string[] offending = [.. Tags()
            .Where(tag => CdnBackedComponents.Contains(tag.Name, StringComparer.Ordinal) || tag.Attributes.Any(attribute => CdnBackedParameters.Contains(attribute, StringComparer.Ordinal)))
            .Select(tag => $"{tag.Location} <{tag.Name}>")];

        AssertNone(offending);
    }

    [Fact]
    public void MessageBoxes_AreOnlyShownThroughThePlainTextHelpers()
    {
        // FluentUI 5 throws on any angle bracket in a message box's text; the helpers encode it first
        var helpers = $"{nameof(DialogServiceExtensions)}.cs";
        var root = SourceRoot();

        string[] direct = [.. SourceFiles("*.razor").Concat(SourceFiles("*.cs"))
            .Where(path => !String.Equals(Path.GetFileName(path), helpers, StringComparison.Ordinal))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (Path: path, Line: line, Number: index + 1)))
            .Where(entry => DirectMessageBoxCall().IsMatch(entry.Line))
            .Select(entry => $"{Path.GetRelativePath(root, entry.Path)}:{entry.Number}")];

        AssertNone(direct);
    }

    [Fact]
    public void Components_LogOnlyThroughLoggerMessageMethods()
    {
        // CA1848 rejects a direct ILogger call in C#, but never sees a component's @code: Razor's output is generated code
        var root = SourceRoot();

        string[] direct = [.. SourceFiles("*.razor")
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (Path: path, Line: line, Number: index + 1)))
            .Where(entry => DirectLoggerCall().IsMatch(entry.Line))
            .Select(entry => $"{Path.GetRelativePath(root, entry.Path)}:{entry.Number}")];

        AssertNone(direct);
    }

    [Fact]
    public void Sources_ReferenceNoTokenOrElementOnlyFluentUi4Had()
    {
        var root = SourceRoot();

        string[] stale = [.. SourceFiles("*.razor").Concat(SourceFiles("*.css")).Concat(SourceFiles("*.js"))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (Path: path, Line: line, Number: index + 1)))
            .SelectMany(entry => FluentUi4OnlyReference().Matches(entry.Line).Select(match => $"{Path.GetRelativePath(root, entry.Path)}:{entry.Number} {match.Value}"))];

        AssertNone(stale);
    }

    [Fact]
    public void TheUi_ShipsNoIconPackage()
    {
        // The icons the interface shows are classes generated from the package (src/scripts/generate-icons.cs): a new icon
        // is one more run of the script, not the package back. The resolved graph, not a csproj: any project the UI
        // references would ship it too
        var dependencies = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, $"{typeof(UiSourceAuditTests).Assembly.GetName().Name}.deps.json"));

        Assert.DoesNotContain(IconPackage, dependencies, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryGeneratedIcon_IsUsed()
    {
        // The generator writes the icons the sources name; one left behind is a stale run, and a run now would drop it. The
        // pattern below restates the generator's own (src/scripts/generate-icons.cs): change both
        var iconsFolder = Path.Combine(SourceRoot(), AuditedProjects[0], "Icons", "Regular");
        var usages = String.Join('\n', SourceFiles("*.razor").Concat(SourceFiles("*.cs"))
            .Where(path => !path.StartsWith(iconsFolder, StringComparison.Ordinal))
            .Select(File.ReadAllText));

        string[] unused = [.. Directory.GetFiles(iconsFolder, "Size*.cs")
            .SelectMany(path => GeneratedIcon().Matches(File.ReadAllText(path)).Select(match => (Size: Path.GetFileNameWithoutExtension(path)[4..], Name: match.Groups["name"].Value)))
            .Where(icon => !Regex.IsMatch(usages, $@"\b(IconsRegular{icon.Size}|Icons\.Regular\.Size{icon.Size})\.{icon.Name}\b"))
            .Select(icon => $"Size{icon.Size}.{icon.Name}")];

        AssertNone(unused);
    }

    [Fact]
    public void Stylesheets_SetNoColourTheThemeCannotSwitch()
    {
        // FluentUI switches its tokens between the light and dark themes and nothing else: the reconnection dialog's
        // template colours kept it white on the dark theme
        var root = SourceRoot();

        string[] literal = [.. SourceFiles("*.css")
            .SelectMany(path => LiteralColours(File.ReadAllText(path)).Select(found => $"{Path.GetRelativePath(root, path)}:{found.Line} {found.Declaration}"))];

        AssertNone(literal);
    }

    // The ways a stylesheet can write a colour, the token override first: FluentUI's tokens are camelCase
    [Theory]
    [InlineData(":root {\n    --colorNeutralBackground1: #fff;\n}")]
    [InlineData(".x { color: red; }")]
    [InlineData("a {\n    padding: 0; color: red;\n}")]
    [InlineData("a {\n    Color: White;\n}")]
    [InlineData("a {\n    border-color: lightgrey;\n}")]
    [InlineData("a {\n    color: CanvasText;\n}")]
    [InlineData("a {\n    box-shadow: 0 0 2px\n        rgba(0, 0, 0, 0.3);\n}")]
    [InlineData("a {\n    color: var(--colorNeutralForeground1, #000);\n}")]
    [InlineData("a {\n    -webkit-text-fill-color: #333;\n}")]
    [InlineData(":root {\n    --_surface: #fff;\n}")]
    [InlineData("a {\n    color: light-dark(var(--colorNeutralForeground1), var(--colorNeutralForeground2));\n}")]
    [InlineData("a {\n    background-image: url(\"a)b.png\");\n    color: red;\n}\nb::after {\n    content: \"x\";\n}")]
    [InlineData("a::after {\n    content: \"a\\\"b\";\n    color: red;\n}\nb::after {\n    content: \"x\";\n}")]
    [InlineData(":root {\n    --2xl-shadow: #000;\n}")]
    [InlineData("a {\n    &:hover { color: var(--colorNeutralForeground1); } background: #fff;\n}")]
    [InlineData("a {\n    // don't\n    color: red;\n}\nb::after {\n    content: 'x';\n}")]
    public void TheColourAudit_RejectsAColourWrittenAnyWay(string css) => Assert.Single(LiteralColours(css));

    [Theory]
    [InlineData("button:not(.red) {\n    color: var(--colorNeutralForeground1);\n}")]
    [InlineData("a {\n    animation: blink-red 1s;\n}")]
    [InlineData("a {\n    background-image: url(\"red.png\");\n}")]
    [InlineData("a {\n    /* color: red; */\n    color: inherit;\n}")]
    [InlineData("a::after {\n    content: \"white\";\n}")]
    [InlineData("a {\n    transition: background 0.2s, color 0.2s;\n}")]
    [InlineData("a {\n    background-color: transparent;\n}")]
    [InlineData("#add-button {\n    border: 3px solid var(--colorBrandStroke1);\n}")]
    [InlineData("a {\n    background-image: url(red.png);\n}")]
    public void TheColourAudit_AcceptsWhatWritesNoColour(string css) => Assert.Empty(LiteralColours(css));

    static bool IsGridColumn(Type component)
    {
        for (var type = component; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ColumnBase<>))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void EveryGridColumn_HasAKeyThatSurvivesTranslation()
    {
        // FluentUI 5 restores column order by key, the localized title without ColumnId: a culture change reordered them.
        string[] unkeyed = [.. Tags()
            .Where(tag => tag.Component is not null && IsGridColumn(tag.Component) && !tag.Attributes.Contains(nameof(ColumnBase<object>.ColumnId), StringComparer.Ordinal))
            .Select(tag => $"{tag.Location} <{tag.Name}>")];

        AssertNone(unkeyed);
    }

    /// <summary>
    /// Lists every finding in full; <c>Assert.Empty</c> truncates each entry before the part that matters.
    /// </summary>
    static void AssertNone(string[] findings) => Assert.True(findings.Length == 0, String.Join(Environment.NewLine, findings));
}
