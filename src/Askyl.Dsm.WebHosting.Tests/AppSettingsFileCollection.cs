namespace Askyl.Dsm.WebHosting.Tests;

/// <summary>
/// Test classes that write appsettings.json beside the test binaries, where PlatformInfoService reads it: run one at a
/// time, or one deletes the file while another is constructing the service.
/// </summary>
[CollectionDefinition(Name)]
public class AppSettingsFileCollection
{
    public const string Name = "appsettings.json beside the test binaries";
}
