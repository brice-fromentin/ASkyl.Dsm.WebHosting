using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class LicenseFileServiceTests : IDisposable
{
    readonly string _webRoot = Path.Combine(Path.GetTempPath(), $"adwh-licenses-{Guid.NewGuid():N}");

    public void Dispose() => Directory.Delete(_webRoot, recursive: true);

    [Fact]
    public async Task GetLicensesAsync_ReadsEveryText_InNameOrder_WithoutTheExtension()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_webRoot, LicenseFileService.LicensesFolder)).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "Serilog.txt"), "serilog terms");
        await File.WriteAllTextAsync(Path.Combine(folder, "Application.txt"), "application terms");
        // What a publication adds beside each file, never there in a build: each license showed three times
        await File.WriteAllTextAsync(Path.Combine(folder, "Application.txt.br"), "compressed");
        await File.WriteAllTextAsync(Path.Combine(folder, "Application.txt.gz"), "compressed");

        var environment = Mock.Of<IWebHostEnvironment>(e => e.WebRootFileProvider == new PhysicalFileProvider(_webRoot));
        var service = new LicenseFileService(environment, NullLogger<LicenseFileService>.Instance);

        var licenses = await service.GetLicensesAsync();

        Assert.Equal(["Application", "Serilog"], licenses.Select(l => l.Name));
        Assert.Equal("application terms", licenses[0].Content);
    }
}
