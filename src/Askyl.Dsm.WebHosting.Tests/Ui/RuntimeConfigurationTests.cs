using System.Text.Json;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

public class RuntimeConfigurationTests
{
    [Fact]
    public void AdminUi_UsesTheLeanestGarbageCollector()
    {
        // The Web SDK defaults to server GC; on a NAS the interface runs permanently beside the sites it hosts
        var path = Path.Combine(AppContext.BaseDirectory, "Askyl.Dsm.WebHosting.Ui.runtimeconfig.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var properties = document.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");

        Assert.False(properties.GetProperty("System.GC.Server").GetBoolean());
        Assert.False(properties.GetProperty("System.GC.Concurrent").GetBoolean());
    }
}
