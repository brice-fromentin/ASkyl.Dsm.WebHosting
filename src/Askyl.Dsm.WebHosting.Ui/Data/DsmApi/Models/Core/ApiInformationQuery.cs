using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;

public record ApiInformationQuery
{
    #region Constants

    /// <summary>
    /// Queried together in the SYNO.API.Info handshake.
    /// </summary>
    private static readonly string RequiredApisJoined = $"{ApiConstants.Auth},{ApiConstants.FileStationList},{ApiConstants.CoreAcl},{ApiConstants.CoreUser},{ApiConstants.CoreUserSettings},{ApiConstants.AppPortalReverseProxy},{ApiConstants.CoreCertificateCrt},{ApiConstants.CoreCertificateService},{ApiConstants.CoreEventScheduler},{ApiConstants.CoreSharePermission}";

    #endregion

    [JsonPropertyName("query")]
    public string Query { get; init; } = RequiredApisJoined;
}
