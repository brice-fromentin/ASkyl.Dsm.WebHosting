using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;

public class AuthLoginParameters(AuthenticateLogin? entry = null)
    : ApiParametersBase<AuthenticateLogin>(entry)
{
    public override string Name => ApiConstants.Auth;

    /// <summary>
    /// With an older version, DSM refuses the session every change to accounts and share permissions (105, 3300; measured).
    /// </summary>
    public override int Version => 7;

    public override string Method => "login";
}
