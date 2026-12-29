using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.UserSettings;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Info;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Network;

/// <summary>
/// Pins what DSM receives for every parameter class: method, URL, content type and body bytes. The expected values were
/// recorded from the client while it still switched between a form and a JSON serializer, so any change to them is a
/// change on the wire: DSM refuses a body in the wrong encoding.
/// </summary>
public class DsmRequestWireFormatTests : IDisposable
{
    #region Constants

    const string FormContentType = "application/x-www-form-urlencoded; charset=utf-8";
    const string HandshakeUrl = "https://dsm.test:5001/webapi/query.cgi/SYNO.API.Info";
    const string HandshakeBody = "api=SYNO.API.Info&version=1&method=query&query=SYNO.API.Auth%2CSYNO.FileStation.List%2CSYNO.Core.ACL%2CSYNO.Core.User%2CSYNO.Core.UserSettings%2CSYNO.Core.AppPortal.ReverseProxy%2CSYNO.Core.Certificate.CRT%2CSYNO.Core.Certificate.Service%2CSYNO.Core.EventScheduler%2CSYNO.Core.Share.Permission";

    static readonly Guid FirstUuid = Guid.Parse("0b6c3a52-4f0e-4c55-9d43-0d6f2f9f1e01");
    static readonly Guid SecondUuid = Guid.Parse("c1d2e3f4-a5b6-4c7d-8e9f-a0b1c2d3e4f5");

    #endregion

    readonly Mock<HttpMessageHandler> _handler = new();
    readonly HttpClient _httpClient;
    readonly List<SentRequest> _sent = [];

    public DsmRequestWireFormatTests()
    {
        _httpClient = new HttpClient(_handler.Object);
        _handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage request, CancellationToken token) =>
            {
                var body = request.Content is null ? null : Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(token));

                _sent.Add(new(request.Method.Method, request.RequestUri!.AbsoluteUri, request.Content?.Headers.ContentType?.ToString(), body));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(DsmApiClientTests.ApiInformationJson) };
            });
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _handler.Object.Dispose();
    }

    DsmApiClient CreateClient(bool handshakeDone = true)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

        var client = new DsmApiClient(factory.Object, FakeDsmSettings.Create(), NullLogger<DsmApiClient>.Instance);

        if (handshakeDone)
        {
            string[] names = [ApiConstants.Auth, ApiConstants.CoreAcl, ApiConstants.CoreUser, ApiConstants.CoreUserSettings, ApiConstants.FileStationList, ApiConstants.AppPortalReverseProxy, ApiConstants.CoreCertificateCrt, ApiConstants.CoreCertificateService, ApiConstants.CoreEventScheduler, ApiConstants.CoreSharePermission];

            client.ApiInformations.Replace(names.ToDictionary(name => name, _ => new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 }));
        }

        return client;
    }

    #region Cases

    static ReverseProxy Proxy(Guid? uuid, string? key) => new()
    {
        UUID = uuid,
        Key = key,
        Description = "ADWH - Blog & News",
        Frontend = new("blog.example.test", 443, 1, new(true)) { Acl = new { } },
        Backend = new("localhost", 5100, 0),
        CustomizeHeaders = [new() { Name = "Upgrade", Value = "$http_upgrade" }, new() { Name = "Connection", Value = "$connection_upgrade" }]
    };

    static IApiParameters Build(string name)
    {
        switch (name)
        {
            case "AuthLogin":
                return new AuthLoginParameters(new AuthenticateLogin("admin user", "p&ss=w+rd é%/?#", "123456"));
            case "AuthLoginWithoutOtp":
                return new AuthLoginParameters(new AuthenticateLogin("admin", "secret"));
            case "AuthLogout":
                return new AuthLogoutParameters();
            case "CoreAclGet":
                return new CoreAclGetParameters(new() { FilePath = "/volume1/web/blog site", Type = "all", IncludeNonameRules = true });
            case "CoreAclSet":
                return new CoreAclSetParameters(new()
                {
                    FilePath = "/web/blog",
                    Files = "/web/blog",
                    DirPaths = "/web",
                    ChangeAcl = true,
                    Inherited = false,
                    AclRecur = true,
                    Rules =
                    [
                        new()
                        {
                            OwnerType = "user",
                            OwnerName = "http",
                            OwnerId = 101,
                            PermissionType = "allow",
                            Permission = new() { ReadData = true, ExeFile = true, ReadAttr = true, ReadExtAttr = true, ReadPerm = true },
                            Inherit = new() { ThisFolder = true, ChildFiles = true, ChildFolders = true, AllDescendants = true }
                        }
                    ]
                });
            case "CoreAclStatus":
                return new CoreAclStatusParameters(new() { TaskId = "task-1" });
            case "CoreAclStop":
                return new CoreAclStopParameters(new() { TaskId = "task-1" });
            case "ReverseProxyCreate":
                return new ReverseProxyCreateParameters(Proxy(null, null));
            case "ReverseProxyUpdate":
                return new ReverseProxyUpdateParameters(Proxy(FirstUuid, "key-1"));
            case "ReverseProxyDelete":
                var delete = new ReverseProxyDeleteParameters();
                delete.Parameters.AddRange([FirstUuid, SecondUuid]);
                return delete;
            case "ReverseProxyList":
                return new ReverseProxyListParameters();
            case "CoreUserCreate":
                // Raw, DSM took such a password for a number, and refused the account (3103)
                return new CoreUserCreateParameters(new() { Name = "adwh-blog-1a2b", Password = "4E7+b/c=1!", Description = "Runs 'Blog'" });
            case "CoreUserDelete":
                return new CoreUserDeleteParameters(new() { Names = ["adwh-blog-1a2b"] });
            case "EventTaskRun":
                return new EventTaskParameters("run", new() { Name = "adwh-blog-1a2b" });
            case "SharePermissionList":
                return new SharePermissionParameters(new() { Account = "adwh-blog-1a2b" });
            case "SharePermissionListSettable":
                return new SharePermissionParameters(new() { Account = "adwh-blog-1a2b", ShareTypes = SharePermissionQuery.Settable });
            case "SharePermissionSet":
                return new SharePermissionParameters(new() { Account = "adwh-blog-1a2b", Permissions = [new() { Name = "photo", IsDenied = true }] });
            case "CertificateList":
                return new CertificateListParameters();
            case "CertificateServiceSet":
                var assignment = new CertificateServiceSetParameters();
                assignment.Parameters.Add(new(new JsonObject { ["isPkg"] = false, ["service"] = FirstUuid.ToString(), ["subscriber"] = "ReverseProxy" }, "sys001", "imp001"));
                return assignment;
            case "CoreUserGet":
                // The same: this administrator could not sign in
                return new CoreUserGetParameters(new CoreUserGetEntry("12345"));
            case "CoreUserSettings":
                return new CoreUserSettingsParameters();
            case "FileStationList":
                return new FileStationListParameters(new FileStationList
                {
                    FolderPath = "/web/blog",
                    Offset = 0,
                    Limit = 100,
                    SortBy = "name",
                    Pattern = "*.dll",
                    FileType = "file",
                    GotoPath = "/web",
                    Additional = "real_path,size,time"
                });
            case "FileStationListShare":
                return new FileStationListShareParameters(new FileStationListShare { Offset = 0, Limit = 50, SortBy = "name", OnlyWritable = true, Additional = "real_path,owner" });
            case "InformationsQuery":
                return new InformationsQueryParameters();
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    #endregion

    [Theory]
    [InlineData("AuthLogin", "https://dsm.test:5001/webapi/entry.cgi/SYNO.API.Auth", "api=SYNO.API.Auth&version=7&method=login&account=admin%20user&passwd=p%26ss%3Dw%2Brd%20%C3%A9%25%2F%3F%23&format=cookie&otp_code=123456")]
    [InlineData("AuthLoginWithoutOtp", "https://dsm.test:5001/webapi/entry.cgi/SYNO.API.Auth", "api=SYNO.API.Auth&version=7&method=login&account=admin&passwd=secret&format=cookie")]
    [InlineData("AuthLogout", "https://dsm.test:5001/webapi/entry.cgi/SYNO.API.Auth", "api=SYNO.API.Auth&version=6&method=logout")]
    [InlineData("CoreAclGet", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.ACL", "api=SYNO.Core.ACL&version=1&method=get&file_path=%2Fvolume1%2Fweb%2Fblog%20site&type=all&include_noname_rules=true")]
    [InlineData("CoreAclSet", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.ACL", "api=SYNO.Core.ACL&version=1&method=set&file_path=%2Fweb%2Fblog&files=%2Fweb%2Fblog&dirPaths=%2Fweb&change_acl=true&rules=%5B%7B%22owner_type%22%3A%22user%22%2C%22owner_name%22%3A%22http%22%2C%22owner_id%22%3A101%2C%22permission_type%22%3A%22allow%22%2C%22permission%22%3A%7B%22read_data%22%3Atrue%2C%22write_data%22%3Afalse%2C%22exe_file%22%3Atrue%2C%22append_data%22%3Afalse%2C%22delete%22%3Afalse%2C%22delete_sub%22%3Afalse%2C%22read_attr%22%3Atrue%2C%22write_attr%22%3Afalse%2C%22read_ext_attr%22%3Atrue%2C%22write_ext_attr%22%3Afalse%2C%22read_perm%22%3Atrue%2C%22change_perm%22%3Afalse%2C%22take_ownership%22%3Afalse%7D%2C%22inherit%22%3A%7B%22child_files%22%3Atrue%2C%22child_folders%22%3Atrue%2C%22this_folder%22%3Atrue%2C%22all_descendants%22%3Atrue%7D%7D%5D&inherited=false&acl_recur=true")]
    [InlineData("CoreAclStatus", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.ACL", "api=SYNO.Core.ACL&version=1&method=status&task_id=task-1")]
    [InlineData("CoreAclStop", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.ACL", "api=SYNO.Core.ACL&version=1&method=stop&task_id=task-1")]
    [InlineData("ReverseProxyCreate", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.AppPortal.ReverseProxy", "api=SYNO.Core.AppPortal.ReverseProxy&version=1&method=create&entry=%7B%22backend%22%3A%7B%22fqdn%22%3A%22localhost%22%2C%22port%22%3A5100%2C%22protocol%22%3A0%7D%2C%22customize_headers%22%3A%5B%7B%22name%22%3A%22Upgrade%22%2C%22value%22%3A%22%24http_upgrade%22%7D%2C%7B%22name%22%3A%22Connection%22%2C%22value%22%3A%22%24connection_upgrade%22%7D%5D%2C%22description%22%3A%22ADWH%20-%20Blog%20%5Cu0026%20News%22%2C%22frontend%22%3A%7B%22fqdn%22%3A%22blog.example.test%22%2C%22port%22%3A443%2C%22protocol%22%3A1%2C%22https%22%3A%7B%22hsts%22%3Atrue%7D%2C%22acl%22%3A%7B%7D%7D%2C%22proxy_connect_timeout%22%3A60%2C%22proxy_http_version%22%3A1%2C%22proxy_intercept_errors%22%3Afalse%2C%22proxy_read_timeout%22%3A60%2C%22proxy_send_timeout%22%3A60%7D")]
    [InlineData("ReverseProxyUpdate", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.AppPortal.ReverseProxy", "api=SYNO.Core.AppPortal.ReverseProxy&version=1&method=update&entry=%7B%22UUID%22%3A%220b6c3a52-4f0e-4c55-9d43-0d6f2f9f1e01%22%2C%22_key%22%3A%22key-1%22%2C%22backend%22%3A%7B%22fqdn%22%3A%22localhost%22%2C%22port%22%3A5100%2C%22protocol%22%3A0%7D%2C%22customize_headers%22%3A%5B%7B%22name%22%3A%22Upgrade%22%2C%22value%22%3A%22%24http_upgrade%22%7D%2C%7B%22name%22%3A%22Connection%22%2C%22value%22%3A%22%24connection_upgrade%22%7D%5D%2C%22description%22%3A%22ADWH%20-%20Blog%20%5Cu0026%20News%22%2C%22frontend%22%3A%7B%22fqdn%22%3A%22blog.example.test%22%2C%22port%22%3A443%2C%22protocol%22%3A1%2C%22https%22%3A%7B%22hsts%22%3Atrue%7D%2C%22acl%22%3A%7B%7D%7D%2C%22proxy_connect_timeout%22%3A60%2C%22proxy_http_version%22%3A1%2C%22proxy_intercept_errors%22%3Afalse%2C%22proxy_read_timeout%22%3A60%2C%22proxy_send_timeout%22%3A60%7D")]
    [InlineData("ReverseProxyDelete", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.AppPortal.ReverseProxy", "api=SYNO.Core.AppPortal.ReverseProxy&version=1&method=delete&uuids=%5B%220b6c3a52-4f0e-4c55-9d43-0d6f2f9f1e01%22%2C%22c1d2e3f4-a5b6-4c7d-8e9f-a0b1c2d3e4f5%22%5D")]
    [InlineData("ReverseProxyList", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.AppPortal.ReverseProxy", "api=SYNO.Core.AppPortal.ReverseProxy&version=1&method=list")]
    [InlineData("CoreUserCreate", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.User", "api=SYNO.Core.User&version=1&method=create&name=%22adwh-blog-1a2b%22&password=%224E7%5Cu002Bb%2Fc%3D1%21%22&description=%22Runs%20%5Cu0027Blog%5Cu0027%22&expired=%22now%22")]
    [InlineData("CoreUserDelete", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.User", "api=SYNO.Core.User&version=1&method=delete&name=%5B%22adwh-blog-1a2b%22%5D")]
    [InlineData("EventTaskRun", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.EventScheduler", "api=SYNO.Core.EventScheduler&version=1&method=run&task_name=%22adwh-blog-1a2b%22")]
    [InlineData("SharePermissionList", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.Share.Permission", "api=SYNO.Core.Share.Permission&version=1&method=list_by_user&name=adwh-blog-1a2b&user_group_type=local_user")]
    [InlineData("SharePermissionListSettable", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.Share.Permission", "api=SYNO.Core.Share.Permission&version=1&method=list_by_user&name=adwh-blog-1a2b&user_group_type=local_user&share_type=%5B%22dec%22%2C%22local%22%2C%22usb%22%2C%22sata%22%2C%22cluster%22%2C%22c2%22%2C%22cold_storage%22%2C%22worm%22%5D")]
    [InlineData("SharePermissionSet", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.Share.Permission", "api=SYNO.Core.Share.Permission&version=1&method=set_by_user_group&name=adwh-blog-1a2b&user_group_type=local_user&permissions=%5B%7B%22name%22%3A%22photo%22%2C%22is_readonly%22%3Afalse%2C%22is_writable%22%3Afalse%2C%22is_deny%22%3Atrue%2C%22is_custom%22%3Afalse%7D%5D")]
    [InlineData("CertificateList", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.Certificate.CRT", "api=SYNO.Core.Certificate.CRT&version=1&method=list")]
    [InlineData("CertificateServiceSet", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.Certificate.Service", "api=SYNO.Core.Certificate.Service&version=1&method=set&settings=%5B%7B%22service%22%3A%7B%22isPkg%22%3Afalse%2C%22service%22%3A%220b6c3a52-4f0e-4c55-9d43-0d6f2f9f1e01%22%2C%22subscriber%22%3A%22ReverseProxy%22%7D%2C%22old_id%22%3A%22sys001%22%2C%22id%22%3A%22imp001%22%7D%5D")]
    [InlineData("CoreUserGet", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.User", "api=SYNO.Core.User&version=1&method=get&name=%2212345%22")]
    [InlineData("CoreUserSettings", "https://dsm.test:5001/webapi/entry.cgi/SYNO.Core.UserSettings", "api=SYNO.Core.UserSettings&version=1&method=get")]
    [InlineData("FileStationList", "https://dsm.test:5001/webapi/entry.cgi/SYNO.FileStation.List", "api=SYNO.FileStation.List&version=2&method=list&folder_path=%2Fweb%2Fblog&offset=0&limit=100&sort_by=name&sort_direction=asc&pattern=%2A.dll&filetype=file&goto_path=%2Fweb&additional=real_path%2Csize%2Ctime")]
    [InlineData("FileStationListShare", "https://dsm.test:5001/webapi/entry.cgi/SYNO.FileStation.List", "api=SYNO.FileStation.List&version=2&method=list_share&offset=0&limit=50&sort_by=name&sort_direction=asc&onlywritable=true&additional=real_path%2Cowner")]
    [InlineData("InformationsQuery", HandshakeUrl, HandshakeBody)]
    public async Task ExecuteAsync_SendsWhatDsmReceivedBefore(string name, string url, string body)
    {
        await CreateClient().ExecuteAsync<ApiResponseBase<object>>(null, Build(name));

        AssertSent(url, body);
    }

    [Fact]
    public async Task ConfirmDsmAsync_SendsTheHandshakeDsmReceivedBefore()
    {
        await CreateClient(handshakeDone: false).ConfirmDsmAsync(CancellationToken.None);

        AssertSent(HandshakeUrl, HandshakeBody);
    }

    [Fact]
    public async Task ProbeAsync_SendsTheHandshakeDsmReceivedBefore()
    {
        await CreateClient(handshakeDone: false).ProbeAsync(CancellationToken.None);

        AssertSent(HandshakeUrl, HandshakeBody);
    }

    void AssertSent(string url, string body)
    {
        var sent = Assert.Single(_sent);

        Assert.Equal(new SentRequest("POST", url, FormContentType, body), sent);
    }

    sealed record SentRequest(string Method, string Url, string? ContentType, string? Body);
}
