using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;

public class AuthLoginParameters(AuthenticateLogin? entry = null)
    : ApiParametersBase<AuthenticateLogin>(entry)
{
    public override string Name => ApiConstants.Auth;

    public override int Version => 6;

    public override string Method => "login";
}
