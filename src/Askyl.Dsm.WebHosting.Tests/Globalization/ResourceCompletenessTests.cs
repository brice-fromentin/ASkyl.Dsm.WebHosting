using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Tests.Globalization;

[UnsupportedOSPlatform("browser")]
[Trait("Category", "Integration")]
public class ResourceCompletenessTests
{
    #region Constants

    const string ResourceName = "SharedResource";

    #endregion

    /// <summary>
    /// The cultures the project translates, one per satellite .resx beside the neutral one: a new translation is checked
    /// with no change here.
    /// </summary>
    public static TheoryData<string> Cultures()
        => [.. Directory.EnumerateFiles(Path.Combine(UiSourceAuditTests.SourceRoot(), "Askyl.Dsm.WebHosting.Ui", "Globalization", "Resources"), $"{ResourceName}.*.resx")
                        .Select(path => Path.GetFileNameWithoutExtension(path)[(ResourceName.Length + 1)..])
                        .Order(StringComparer.Ordinal)];

    private static ResourceManager GetResourceManager()
    {
        var assembly = typeof(WebHosting.Ui.Globalization.Resources.SharedResource).Assembly;
        var resourceManager = new ResourceManager(
            "Askyl.Dsm.WebHosting.Ui.Globalization.Resources.SharedResource",
            assembly);

        // Precondition: the embedded resource exists (requires a full build); the manifest avoids satellite timing issues
        var hasResource = assembly.GetManifestResourceNames()
            .Any(n => n.Contains("SharedResource"));

        if (!hasResource)
        {
            throw new InvalidOperationException("Embedded SharedResource not found — run a full build before executing resource completeness tests.");
        }

        return resourceManager;
    }

    #region Key Parity

    [Theory]
    [MemberData(nameof(Cultures))]
    public void Resources_AllEnglishKeys_HaveATranslation(string culture)
    {
        // Arrange
        var resourceManager = GetResourceManager();

        // Act — English is the neutral resource, not an en-US satellite; tryParents=false keeps fallback from hiding a missing translated entry
        var englishKeys = GetResourceKeys(resourceManager, CultureInfo.InvariantCulture, tryParents: false);
        var translatedKeys = GetResourceKeys(resourceManager, new CultureInfo(culture), tryParents: false);

        // Assert — both sets non-empty first, or the comparison checks nothing
        Assert.NotEmpty(englishKeys);
        Assert.NotEmpty(translatedKeys);
        var missing = englishKeys.Except(translatedKeys).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, String.Join(Environment.NewLine, missing));
    }

    #endregion

    #region No Empty Values

    [Theory]
    [MemberData(nameof(Cultures))]
    public void Resources_Translations_HaveNoEmptyValues(string culture)
    {
        // Arrange
        var resourceManager = GetResourceManager();

        // Act
        var emptyKeys = new List<string>();
        using (var reader = resourceManager.GetResourceSet(new CultureInfo(culture), true, false))
        {
            if (reader is null)
            {
                throw new InvalidOperationException($"Resource set not found for culture '{culture}' (including fallback).");
            }

            foreach (DictionaryEntry entry in reader)
            {
                var value = entry.Value?.ToString();

                if (String.IsNullOrWhiteSpace(value))
                {
                    emptyKeys.Add(entry.Key.ToString()!);
                }
            }
        }

        // Assert
        Assert.Empty(emptyKeys);
    }

    #endregion

    #region Key Names Match LocalizationKeys

    [Fact]
    public void Resources_LocalizationKeys_MatchResxKeys()
    {
        // Arrange - read .resx file directly to get all keys
        var assembly = typeof(WebHosting.Ui.Globalization.Resources.SharedResource).Assembly;
        var resxKeys = GetEmbeddedResxKeys(assembly);

        // Act — collect all key values from LK.cs via reflection
        var keysType = typeof(WebHosting.Ui.Globalization.LK);
        var localizationKeys = CollectLocalizationKeys(keysType);

        // Assert — every key in LK should exist in the .resx
        var missing = localizationKeys.Except(resxKeys).OrderBy(k => k).ToList();
        Assert.Empty(missing);
    }

    #endregion

    #region No Orphaned Resx Keys

    [Fact]
    public void Resources_NoOrphanedResxKeys()
    {
        // Arrange
        var assembly = typeof(WebHosting.Ui.Globalization.Resources.SharedResource).Assembly;
        var resxKeys = GetEmbeddedResxKeys(assembly);

        // Act — collect all key values from LK.cs via reflection
        var keysType = typeof(WebHosting.Ui.Globalization.LK);
        var localizationKeys = CollectLocalizationKeys(keysType);

        // FluentUILocalizer reads FluentUI_<key> entries under FluentUI's own key: referenced when FluentUI has that key
        var fluentUIKeys = resxKeys.Where(key => key.StartsWith(FluentUILocalizer.FluentUIResourcePrefix, StringComparison.Ordinal)
            && IsFluentUIKey(key[FluentUILocalizer.FluentUIResourcePrefix.Length..]));

        // Assert — every key in .resx should be referenced by LK.cs (no orphaned translations)
        var orphaned = resxKeys.Except(localizationKeys).Except(fluentUIKeys).OrderBy(k => k).ToList();
        Assert.Empty(orphaned);
    }

    #endregion

    #region Helpers

    static bool IsFluentUIKey(string key)
    {
        try
        {
            IFluentLocalizer.GetDefault(key);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static HashSet<string> GetResourceKeys(ResourceManager resourceManager, CultureInfo culture, bool tryParents)
    {
        var keys = new HashSet<string>();
        // createIfNotExists: true, or a set no earlier test happened to load comes back null and the test compares nothing
        using (var resourceSet = resourceManager.GetResourceSet(culture, createIfNotExists: true, tryParents: tryParents))
        {
            if (resourceSet is not null)
            {
                foreach (DictionaryEntry entry in resourceSet)
                {
                    keys.Add(entry.Key.ToString()!);
                }
            }
        }

        return keys;
    }

    private static HashSet<string> GetEmbeddedResxKeys(Assembly assembly)
    {
        var keys = new HashSet<string>();
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n == "Askyl.Dsm.WebHosting.Ui.Globalization.Resources.SharedResource.resources");

        if (resourceName is not null)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)!;
            using var reader = new ResourceReader(stream);

            foreach (DictionaryEntry entry in reader)
            {
                keys.Add(entry.Key.ToString()!);
            }
        }

        return keys;
    }

    private static HashSet<string> CollectLocalizationKeys(Type type)
    {
        var keys = new HashSet<string>();

        foreach (var field in type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy))
        {
            var value = field.GetValue(null)?.ToString();

            if (!String.IsNullOrEmpty(value))
            {
                keys.Add(value);
            }
        }

        foreach (var nested in type.GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        {
            keys.UnionWith(CollectLocalizationKeys(nested));
        }

        return keys;
    }

    #endregion
}
