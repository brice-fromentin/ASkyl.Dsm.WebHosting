using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Extensions;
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
    #region Constants

    /// <summary>
    /// Found by walking up from the test binaries; it marks the directory the projects live in.
    /// </summary>
    const string SolutionFileName = "Askyl.Dsm.WebHosting.slnx";

    const string BindPrefix = "@bind-";

    /// <summary>
    /// Four variants of thousands of icons, 21.6 MiB on every NAS for the few the interface shows.
    /// </summary>
    const string IconPackage = "Microsoft.FluentUI.AspNetCore.Components.Icons";

    const string ConstantsRegion = "Constants";

    const string LoggingRegion = "Logging";

    const string LoggerMessageAttribute = "[LoggerMessage";

    const string RegionDirective = "#region";

    const string EndRegionDirective = "#endregion";

    /// <summary>
    /// The one file without a namespace: its class is the compiler's own.
    /// </summary>
    const string ProgramFile = "Program.cs";

    static readonly string[] AuditedProjects = ["Askyl.Dsm.WebHosting.Ui"];

    /// <summary>
    /// Where every type keeps its <c>const</c> and <c>static readonly</c> fields in one <c>#region Constants</c>.
    /// </summary>
    static readonly string[] ConstantsAuditedProjects = ["Askyl.Dsm.WebHosting.Ui", "Askyl.Dsm.WebHosting.Tests"];

    /// <summary>
    /// Files made of constants and nothing else, where a region would wrap the whole body. A new one is a decision.
    /// </summary>
    static readonly string[] ConstantHolders =
    [
        "Askyl.Dsm.WebHosting.Ui/Constants/Application/ApplicationConstants.cs", // configuration keys, paths and names, by topic
        "Askyl.Dsm.WebHosting.Ui/Constants/Application/LogConstants.cs", // the logs folder's name
        "Askyl.Dsm.WebHosting.Ui/Constants/Application/WebSiteConstants.cs", // website hosting limits and defaults, by topic
        "Askyl.Dsm.WebHosting.Ui/Constants/DSM/API/ApiConstants.cs", // DSM API names, by family
        "Askyl.Dsm.WebHosting.Ui/Constants/DSM/FileStation/FileStationDefaults.cs", // DSM's path separator
        "Askyl.Dsm.WebHosting.Ui/Constants/DSM/System/SystemDefaults.cs", // DSM's default language code
        "Askyl.Dsm.WebHosting.Ui/Constants/Globalization/GlobalizationConstants.cs", // the default culture, name and instance
        "Askyl.Dsm.WebHosting.Ui/Constants/JSON/JsonOptionsCache.cs", // the one shared serializer options instance
        "Askyl.Dsm.WebHosting.Ui/Constants/Runtime/DotNetFrameworkTypes.cs", // the .NET framework names
        "Askyl.Dsm.WebHosting.Ui/Constants/UI/DialogConstants.cs", // a dialog width
        "Askyl.Dsm.WebHosting.Ui/Constants/UI/JsFunctions.cs", // the JavaScript function names
        "Askyl.Dsm.WebHosting.Ui/Constants/UI/LayoutConstants.cs", // the layout spacing tokens
        "Askyl.Dsm.WebHosting.Ui/Globalization/LocalizationKeys.cs", // localization keys, one nested class per screen
    ];

    /// <summary>
    /// Assemblies whose components the sources use. A tag that resolves to none of them is plain HTML, a
    /// child-content slot such as <c>&lt;ChildContent&gt;</c>, or a C# generic argument, and is not audited.
    /// </summary>
    static readonly Assembly[] ComponentAssemblies =
    [
        typeof(FluentButton).Assembly,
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

    #endregion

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

    [GeneratedRegex(@"@(code|functions)\b")]
    private static partial Regex CodeBlock();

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
    /// Each declaration of a stylesheet whose value writes a colour, with its line. Comments, strings and URLs are blanked
    /// first, their line breaks kept so positions still give lines.
    /// </summary>
    static IEnumerable<(int Line, string Declaration)> LiteralColours(string css)
    {
        var code = CssNoise().Replace(css, noise => Blank(noise.Value));

        return Declaration().Matches(code)
            .Where(declaration => declaration.Groups["value"].Value is var value
                && (LiteralColour().IsMatch(value) || Identifier().Matches(value).Any(identifier => NamedColours.Contains(identifier.Value))))
            .Select(declaration => (code.AsSpan(0, declaration.Groups["value"].Index).Count('\n') + 1,
                declaration.Value.TrimStart(';', '{', '}').ReplaceLineEndings(" ").Trim()));
    }

    /// <summary>
    /// What a brace or a keyword means nothing in: comments, then raw, verbatim and regular strings and character
    /// literals, in the order the compiler reads them, so <c>"//"</c> is a string and <c>// "</c> a comment.
    /// </summary>
    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/|\$*(?<quotes>""{3,}).*?\k<quotes>|(?:\$@|@\$?)""(?:""""|[^""])*""|\$?""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'", RegexOptions.Singleline)]
    private static partial Regex CSharpNoise();

    /// <summary>
    /// What precedes a type body's brace. <c>where T : class {</c> is a method's constraint: no name follows the keyword.
    /// </summary>
    [GeneratedRegex(@"\b(class|struct|interface|record)\s+@?[A-Za-z_]")]
    private static partial Regex TypeBodyHeader();

    /// <summary>
    /// The modifiers a member declaration opens with, after its attributes.
    /// </summary>
    [GeneratedRegex(@"^(\[[^\]]*\]\s*)*((?<modifier>public|private|protected|internal|file|new|static|readonly|const|volatile|required)\s+)+")]
    private static partial Regex MemberModifiers();

    /// <summary>
    /// A source's namespace, file-scoped or not.
    /// </summary>
    [GeneratedRegex(@"^\s*namespace\s+(?<name>[\w.]+)", RegexOptions.Multiline)]
    private static partial Regex NamespaceDeclaration();

    /// <summary>
    /// The name a type declaration gives; each keyword is read on its own, so <c>record struct A</c> gives <c>A</c>.
    /// </summary>
    [GeneratedRegex(@"(?<=\b(?:class|struct|interface|record|enum)\s+@?)[A-Za-z_]\w*")]
    private static partial Regex DeclaredTypeName();

    /// <summary>
    /// An interface, to the brace that closes it at the start of a line.
    /// </summary>
    [GeneratedRegex(@"^(?:public |internal )?(?:partial )?interface .*?^\}", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex InterfaceDeclaration();

    /// <summary>
    /// A member of a type, or its first attribute, with no documentation on the line above.
    /// </summary>
    [GeneratedRegex(@"(?<!^ {4}(?:///|\[)[^\n]*\n)^ {4}(?<member>[A-Za-z[][^\n]*)", RegexOptions.Multiline)]
    private static partial Regex SilentMember();

    /// <summary>
    /// A C# source with its comments, strings and character literals blanked.
    /// </summary>
    static string CSharpCode(string source) => CSharpNoise().Replace(source, noise => Blank(noise.Value));

    /// <summary>
    /// The top-level types a source declares, found in the compiled application by namespace and name.
    /// </summary>
    static List<Type> DeclaredTypes(string source)
    {
        var code = CSharpCode(source);
        var name = NamespaceDeclaration().Match(code).Groups["name"].Value;
        var types = DeclaredTypeName().Matches(code).Select(type => type.Value).ToHashSet(StringComparer.Ordinal);

        return [.. typeof(Routes).Assembly.GetTypes().Where(type => !type.IsNested && String.Equals(type.Namespace, name, StringComparison.Ordinal) && types.Contains(type.Name))];
    }

    /// <summary>
    /// Each member of a type, its nested types' included, that is neither a <c>const</c> nor a <c>static readonly</c>
    /// field. What the compiler generates is skipped, the static constructor that runs the fields' initializers too: the
    /// compiler marks a type <c>beforefieldinit</c> only when it declares no static constructor of its own.
    /// </summary>
    static IEnumerable<string> NonConstantMembers(Type type) => type
        .GetMembers(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
        .Where(member => !member.IsDefined(typeof(CompilerGeneratedAttribute)))
        .SelectMany(member => member switch
        {
            FieldInfo field when field.IsLiteral || (field.IsStatic && field.IsInitOnly) => [],
            ConstructorInfo { IsStatic: true } when type.Attributes.HasFlag(TypeAttributes.BeforeFieldInit) => [],
            Type nested => NonConstantMembers(nested),
            _ => [$"{type.Name}.{member.Name}"],
        });

    /// <summary>
    /// Each line that follows a <c>#region Logging</c> inside its type, where only the type's closing brace may: the
    /// region is the type's last. Comments are blanked, so they may follow it.
    /// </summary>
    static IEnumerable<int> LinesAfterLoggingRegion(string source)
    {
        var lines = CSharpCode(source).Split('\n');
        Stack<string> regions = [];
        var regionClosed = false;

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            if (line.Length == 0)
            {
                continue;
            }

            if (regionClosed && !line.StartsWith('}'))
            {
                yield return index + 1;
            }

            regionClosed = false;

            if (line.StartsWith(RegionDirective, StringComparison.Ordinal))
            {
                regions.Push(line[RegionDirective.Length..].Trim());
            }
            else if (line.StartsWith(EndRegionDirective, StringComparison.Ordinal))
            {
                regionClosed = String.Equals(regions.Pop(), LoggingRegion, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Each <c>const</c> or <c>static readonly</c> field of a source, with its line and whether it sits in its own type's
    /// leading <c>#region Constants</c>, opened before any member of the type. A field is a declaration whose innermost
    /// brace opens a type body, so a method's local <c>const</c> is not one.
    /// </summary>
    static IEnumerable<(int Line, bool InRegion)> ConstantFields(string source) => RegionMembers(source, ConstantsRegion, mustLead: true, line =>
        MemberModifiers().Match(line) is { Success: true } member
        && member.Groups["modifier"].Captures.Select(capture => capture.Value).ToHashSet(StringComparer.Ordinal) is var modifiers
        && (modifiers.Contains("const") || (modifiers.Contains("static") && modifiers.Contains("readonly"))));

    /// <summary>
    /// Each <c>[LoggerMessage]</c> method of a source, with its line and whether it sits in its own type's
    /// <c>#region Logging</c>.
    /// </summary>
    static IEnumerable<(int Line, bool InRegion)> LogMethods(string source)
        => RegionMembers(source, LoggingRegion, mustLead: false, line => line.StartsWith(LoggerMessageAttribute, StringComparison.Ordinal));

    /// <summary>
    /// Each member of a type body that <paramref name="isMember"/> recognises, with its line and whether it sits in its own
    /// type's region named <paramref name="regionName"/>; with <paramref name="mustLead"/>, only a region opened before any
    /// member of the type counts.
    /// </summary>
    static IEnumerable<(int Line, bool InRegion)> RegionMembers(string source, string regionName, bool mustLead, Func<string, bool> isMember)
    {
        var lines = CSharpCode(source).Split('\n');
        // One entry per open brace: whether it opens a type body, and whether that body has shown a member yet
        Stack<(bool IsType, bool HasMember)> typeBodies = [];
        Stack<(string Name, int Depth, bool Leading)> regions = [];
        var header = new StringBuilder();

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            if (line.StartsWith(RegionDirective, StringComparison.Ordinal))
            {
                var leading = typeBodies.TryPeek(out var opened) && opened.IsType && !opened.HasMember;
                regions.Push((line[RegionDirective.Length..].Trim(), typeBodies.Count, leading));
                continue;
            }

            if (line.StartsWith(EndRegionDirective, StringComparison.Ordinal))
            {
                regions.Pop();
                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            var inTypeBody = typeBodies.TryPeek(out var body) && body.IsType;

            // The type's first member: a region opened after it is not the type's leading one
            if (inTypeBody && !body.HasMember && line.Length > 0)
            {
                typeBodies.Pop();
                typeBodies.Push((true, true));
            }

            if (inTypeBody && isMember(line))
            {
                yield return (index + 1, IsInRegion());
            }

            for (var position = 0; position < line.Length; position++)
            {
                var character = line[position];

                switch (character)
                {
                    case '{':
                        typeBodies.Push((TypeBodyHeader().IsMatch(header.ToString()), false));
                        header.Clear();
                        break;
                    case '}':
                        typeBodies.Pop();
                        header.Clear();
                        break;
                    case ';':
                        header.Clear();
                        break;
                    default:
                        header.Append(character);
                        break;
                }

                // A member can also start mid-line: after its type's opening brace, or where the member before it ends
                if (character is '{' or '}' or ';' && typeBodies.TryPeek(out var current) && current.IsType && isMember(line[(position + 1)..].TrimStart()))
                {
                    yield return (index + 1, IsInRegion());
                }
            }

            header.Append(' ');
        }

        bool IsInRegion() => regions.TryPeek(out var region) && region.Depth == typeBodies.Count && (region.Leading || !mustLead)
            && String.Equals(region.Name, regionName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Spaces in place of every character but line breaks, so positions still give lines.
    /// </summary>
    static string Blank(string text) => new([.. text.Select(character => character == '\n' ? character : ' ')]);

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

    static IEnumerable<string> SourceFiles(string pattern, string[]? projects = null)
    {
        var root = SourceRoot();
        var excluded = new[] { $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}" };

        return (projects ?? AuditedProjects)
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
        // CA1848 rejects a direct ILogger call in C#, but never sees a .razor file's expressions: Razor's output is generated
        // code. The code-behinds are read too, the components' code being there
        var root = SourceRoot();

        string[] direct = [.. SourceFiles("*.razor").Concat(SourceFiles("*.razor.cs"))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (Path: path, Line: line, Number: index + 1)))
            .Where(entry => DirectLoggerCall().IsMatch(entry.Line))
            .Select(entry => $"{Path.GetRelativePath(root, entry.Path)}:{entry.Number}")];

        AssertNone(direct);
    }

    /// <summary>
    /// Whether a Razor source holds a <c>@code</c> or <c>@functions</c> block, its comments left out.
    /// </summary>
    [GeneratedRegex(@"^\s*@inject\b", RegexOptions.Multiline)]
    private static partial Regex InjectDirective();

    static bool HoldsCode(string razor) => CodeBlock().IsMatch(Comments().Replace(razor, comment => Blank(comment.Value)));

    [Fact]
    public void Components_KeepTheirCodeInACodeBehind()
    {
        // The maintainer's layout: a component's code lives in its <Name>.razor.cs, services in its primary constructor
        var root = SourceRoot();

        string[] inline = [.. SourceFiles("*.razor").Where(path => HoldsCode(File.ReadAllText(path))).Select(path => Path.GetRelativePath(root, path))];

        AssertNone(inline);
    }

    [Fact]
    public void Components_TakeTheirServicesThroughTheirConstructor()
    {
        // One way for every component, the maintainer's rule: services in the code-behind's primary constructor, never an
        // @inject in the markup, a component without other code included
        var root = SourceRoot();

        string[] injecting = [.. SourceFiles("*.razor").Where(path => InjectDirective().IsMatch(Comments().Replace(File.ReadAllText(path), comment => Blank(comment.Value))))
            .Select(path => Path.GetRelativePath(root, path))];

        AssertNone(injecting);
    }

    [Theory]
    [InlineData("<p />\n\n@code\n{\n}", true)]
    [InlineData("@code {\n}", true)]
    [InlineData("@functions {\n}", true)]
    [InlineData("@* @code { } *@\n<p />", false)]
    [InlineData("<code>@codeSample</code>", false)]
    public void TheCodeBlockAudit_FindsABlockOutsideComments(string razor, bool expected) => Assert.Equal(expected, HoldsCode(razor));

    [Fact]
    public void Sources_ReferenceNoTokenOrElementOnlyFluentUi4Had()
    {
        var root = SourceRoot();

        // The code-behinds hold styles too, such as a gap passed to a stack
        string[] stale = [.. SourceFiles("*.razor").Concat(SourceFiles("*.razor.cs")).Concat(SourceFiles("*.css")).Concat(SourceFiles("*.js"))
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

    [Fact]
    public void EveryConstantField_IsInItsTypesConstantsRegion()
    {
        // The maintainer's layout: a type's constants first, in one region, so none hides between two methods
        var root = SourceRoot();
        var holders = ConstantHolders.ToHashSet(StringComparer.Ordinal);

        var fields = SourceFiles("*.cs", ConstantsAuditedProjects)
            .Select(path => (File: Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), Path: path))
            .Where(source => !holders.Contains(source.File))
            .SelectMany(source => ConstantFields(File.ReadAllText(source.Path))
                .Select(field => (Location: $"{source.File}:{field.Line}", field.InRegion)))
            .ToList();

        // Guard: a scanner that saw no field at all would pass the assertion below
        Assert.Contains(fields, field => field.InRegion);

        AssertNone([.. ConstantHolders.Where(file => !File.Exists(Path.Combine(root, file))).Select(file => $"{file}: exempted, but missing")
            .Concat(fields.Where(field => !field.InRegion).Select(field => field.Location))]);
    }

    // A field outside its own type's leading region, wherever the scan could lose track of where it stands
    [Theory]
    [InlineData("class A\n{\n    const int X = 1;\n}")]
    [InlineData("class A\n{\n    private static readonly int[] X = [];\n}")]
    [InlineData("class A\n{\n    readonly static int X = 1;\n}")]
    [InlineData("sealed record A(int B) : C(B)\n{\n    [Obsolete] internal const int X = 1;\n}")]
    [InlineData("class A\n{\n    #region Fields\n\n    const int X = 1;\n\n    #endregion\n}")]
    [InlineData("class A\n{\n    #region Constants\n\n    class B\n    {\n        const int X = 1;\n    }\n\n    #endregion\n}")]
    [InlineData("class A\n{\n    void M()\n    {\n    }\n\n    const int X = 1;\n}")]
    [InlineData("class A\n{\n    string S => \"}{\" + '{' + @\"\"\"}\";\n\n    const int X = 1;\n}")]
    [InlineData("class A\n{\n    string S = \"\"\"\n        }\n        \"\"\";\n\n    const int X = 1;\n}")]
    [InlineData("class A\n{\n    int Y;\n\n    #region Constants\n\n    const int X = 1;\n\n    #endregion\n}")]
    [InlineData("class A\n{\n    class B\n    {\n        void M()\n        {\n        }\n\n        #region Constants\n\n        const int X = 1;\n\n        #endregion\n    }\n}")]
    [InlineData("class A { const int X = 1; }")]
    [InlineData("class A\n{\n    int Y; const int X = 1;\n}")]
    [InlineData("class A\n{\n    void M() { } const int X = 1;\n}")]
    [InlineData("class A\n{\n    #region Constants\n\n    class B { const int X = 1; }\n\n    #endregion\n}")]
    public void TheConstantAudit_FlagsAFieldOutsideItsRegion(string source)
        => Assert.False(Assert.Single(ConstantFields(source)).InRegion);

    // Locals, other fields, and what only looks like a constant field
    [Theory]
    [InlineData("class A\n{\n    void M()\n    {\n        const int X = 1;\n    }\n}")]
    [InlineData("class A\n{\n    void M() { const int X = 1; }\n}")]
    [InlineData("class A\n{\n    void M<T>() where T : class\n    {\n        const int X = 1;\n    }\n}")]
    [InlineData("class A\n{\n    int P\n    {\n        get\n        {\n            const int X = 1;\n            return X;\n        }\n    }\n}")]
    [InlineData("class A\n{\n    Func<int> F = () =>\n    {\n        const int X = 1;\n        return X;\n    };\n}")]
    [InlineData("class A\n{\n    static int X = 1;\n\n    readonly int Y = 2;\n}")]
    [InlineData("class A\n{\n    // const int X = 1;\n    string S = \"\"\"\n        const int Y = 1;\n        \"\"\";\n}")]
    [InlineData("const int X = 1;")]
    public void TheConstantAudit_IgnoresWhatIsNoConstantField(string source) => Assert.Empty(ConstantFields(source));

    // The same fields, once in their region
    [Theory]
    [InlineData("class A\n{\n    #region Constants\n\n    const int X = 1;\n\n    static readonly int Y = 2;\n\n    #endregion\n}")]
    [InlineData("class A\n{\n    #region Constants\n\n    const int X = 1; static readonly int Y = 2;\n\n    #endregion\n}")]
    [InlineData("class A\n{\n    #region Constants\n\n    const int X = 1;\n\n    #endregion\n\n    class B\n    {\n        #region Constants\n\n        const int Y = 1;\n\n        #endregion\n    }\n}")]
    public void TheConstantAudit_AcceptsFieldsInTheirRegion(string source)
    {
        var fields = ConstantFields(source).ToList();

        Assert.NotEmpty(fields);
        Assert.All(fields, field => Assert.True(field.InRegion));
    }

    [Fact]
    public void EveryExemptedFile_HoldsOnlyConstants()
    {
        // The exemption is by name: without this, a holder that gained a method would keep it
        var root = SourceRoot();

        string[] findings = [.. ConstantHolders
            .Where(file => File.Exists(Path.Combine(root, file)))
            .Select(file => (File: file, Types: DeclaredTypes(File.ReadAllText(Path.Combine(root, file)))))
            .SelectMany(holder => holder.Types.Count == 0
                ? [$"{holder.File}: exempted, but declares no type the application holds"]
                : holder.Types.SelectMany(NonConstantMembers).Select(member => $"{holder.File}: exempted, but declares {member}"))];

        AssertNone(findings);
    }

    /// <summary>
    /// What an exempted file must not declare: a mutable field, an explicit static constructor, an instance one (the
    /// class is not static), a property, a method, and the same in a nested type.
    /// </summary>
    sealed class NotOnlyConstants
    {
        #region Constants

        public const int Constant = 1;

        public static readonly int ReadOnly = Constant;

        #endregion

        public static int Mutable;

        static NotOnlyConstants() => Mutable = Constant;

        public static int Property => Mutable;

        public static void Method()
        {
        }

        public static class Nested
        {
            public static void Method()
            {
            }
        }
    }

    [Fact]
    public void TheHolderAudit_FlagsEveryMemberButConstants()
    {
        string[] expected = ["Nested.Method", "NotOnlyConstants..cctor", "NotOnlyConstants..ctor", "NotOnlyConstants.Method", "NotOnlyConstants.Mutable",
            "NotOnlyConstants.Property", "NotOnlyConstants.get_Property"];

        Assert.Equal(expected, NonConstantMembers(typeof(NotOnlyConstants)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryLogMethod_IsInItsTypesLoggingRegion()
    {
        // The maintainer's layout: a class's [LoggerMessage] methods inside the class, in one region, its last
        var root = SourceRoot();

        var methods = SourceFiles("*.cs")
            .SelectMany(path => LogMethods(File.ReadAllText(path)).Select(method => (Location: $"{Path.GetRelativePath(root, path)}:{method.Line}", method.InRegion)))
            .ToList();

        // Guard: a scanner that saw no method at all would pass the assertion below
        Assert.Contains(methods, method => method.InRegion);

        AssertNone([.. methods.Where(method => !method.InRegion).Select(method => method.Location)
            .Concat(SourceFiles("*.cs").SelectMany(path => LinesAfterLoggingRegion(File.ReadAllText(path))
                .Select(line => $"{Path.GetRelativePath(root, path)}:{line}: follows the Logging region")))]);
    }

    // A log method outside its own type's Logging region
    [Theory]
    [InlineData("partial class A\n{\n    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = \"M\")]\n    private partial void LogM();\n}")]
    [InlineData("partial class A\n{\n    #region Helpers\n\n    [LoggerMessage(1, LogLevel.Debug, \"M\")]\n    private partial void LogM();\n\n    #endregion\n}")]
    [InlineData("partial class A\n{\n    #region Logging\n\n    #endregion\n\n    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = \"M\")]\n    private static partial void LogM(ILogger logger);\n}")]
    [InlineData("partial class A\n{\n    #region Logging\n\n    partial class B\n    {\n        [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = \"M\")]\n        private partial void LogM();\n    }\n\n    #endregion\n}")]
    public void TheLoggingAudit_FlagsAMethodOutsideItsRegion(string source)
        => Assert.False(Assert.Single(LogMethods(source)).InRegion);

    // The same method once in its region, a nested type's in its own, and a region placed anywhere in the type
    [Theory]
    [InlineData("partial class A\n{\n    void M()\n    {\n    }\n\n    #region Logging\n\n    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = \"M]\")]\n    private partial void LogM();\n\n    #endregion\n}")]
    [InlineData("partial class A\n{\n    partial class B\n    {\n        #region Logging\n\n        [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = \"M\")]\n        private partial void LogM();\n\n        #endregion\n    }\n}")]
    public void TheLoggingAudit_AcceptsAMethodInItsRegion(string source)
        => Assert.True(Assert.Single(LogMethods(source)).InRegion);

    // Whatever follows a type's Logging region but the type's closing brace: a member, a region, a nested type, the end
    // of a region around it
    [Theory]
    [InlineData("partial class A\n{\n    #region Logging\n\n    #endregion\n\n    void M()\n    {\n    }\n}")]
    [InlineData("partial class A\n{\n    #region Logging\n\n    #endregion\n\n    #region Helpers\n\n    #endregion\n}")]
    [InlineData("partial class A\n{\n    #region Logging\n\n    #endregion\n\n    class B\n    {\n    }\n}")]
    [InlineData("partial class A\n{\n    #region Members\n\n    #region Logging\n\n    #endregion\n\n    #endregion\n}")]
    public void TheLoggingAudit_FlagsWhatFollowsItsRegion(string source) => Assert.Single(LinesAfterLoggingRegion(source));

    // Comments may follow it, and a nested type's region is followed by the nested type's own brace
    [Theory]
    [InlineData("partial class A\n{\n    void M()\n    {\n    }\n\n    #region Logging\n\n    #endregion\n\n    // The type's last region\n}")]
    [InlineData("partial class A\n{\n    partial class B\n    {\n        #region Logging\n\n        #endregion\n    }\n\n    void M()\n    {\n    }\n}")]
    public void TheLoggingAudit_AcceptsItsRegionLast(string source) => Assert.Empty(LinesAfterLoggingRegion(source));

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

    [Fact]
    public void EveryInterfaceMember_SaysWhatItDoes()
    {
        // Some members did and some did not, in the same interface
        string[] silent = [.. from path in SourceFiles("*.cs")
                              from declaration in InterfaceDeclaration().Matches(File.ReadAllText(path))
                              from member in SilentMember().Matches(declaration.Value)
                              select $"{Path.GetFileName(path)}: {member.Groups["member"].Value}"];

        AssertNone(silent);
    }

    [Fact]
    public void EveryNamespace_IsItsFolders()
    {
        // The editor's own rule (IDE0130) says nothing of partial types, and stops no build
        var root = SourceRoot();
        string[] astray = [.. from path in SourceFiles("*.cs", ConstantsAuditedProjects)
                              let declared = NamespaceDeclaration().Match(File.ReadAllText(path)).Groups["name"].Value
                              let folder = Path.GetRelativePath(root, Path.GetDirectoryName(path)!).Replace(Path.DirectorySeparatorChar, '.')
                              where Path.GetFileName(path) != ProgramFile && declared != folder
                              select $"{Path.GetRelativePath(root, path)}: {declared}, not {folder}"];

        AssertNone(astray);
    }

    /// <summary>
    /// Lists every finding in full; <c>Assert.Empty</c> truncates each entry before the part that matters.
    /// </summary>
    static void AssertNone(string[] findings) => Assert.True(findings.Length == 0, String.Join(Environment.NewLine, findings));
}
