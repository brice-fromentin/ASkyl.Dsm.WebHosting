using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;

/// <summary>
/// SYNO.API.Auth.logout, which invalidates the SID on the NAS.
/// Version 6 ends a session opened at version 7 (measured on DSM 7.2.2).
/// </summary>
public class AuthLogoutParameters()
    : ApiParametersBase<AuthenticateLogout>()
{
    public override string Name => ApiConstants.Auth;

    public override int Version => 6;

    public override string Method => "logout";
}
