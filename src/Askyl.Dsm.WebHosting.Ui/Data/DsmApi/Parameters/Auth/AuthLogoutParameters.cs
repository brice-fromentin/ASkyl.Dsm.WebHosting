using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;

/// <summary>
/// SYNO.API.Auth.logout, which invalidates the SID on the NAS.
/// Version 6, as in <see cref="AuthLoginParameters"/>: the version this API is already known to accept.
/// </summary>
public class AuthLogoutParameters()
    : ApiParametersBase<AuthenticateLogout>()
{
    public override string Name => ApiConstants.Auth;

    public override int Version => 6;

    public override string Method => "logout";
}
