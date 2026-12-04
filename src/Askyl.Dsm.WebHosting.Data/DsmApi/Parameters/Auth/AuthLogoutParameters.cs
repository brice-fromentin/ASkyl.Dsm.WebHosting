using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Auth;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Auth;

/// <summary>
/// SYNO.API.Auth.logout, which invalidates the SID on the NAS.
/// Version 6, as in <see cref="AuthLoginParameters"/>: the version this API is already known to accept.
/// </summary>
public class AuthLogoutParameters()
    : ApiParametersBase<AuthenticateLogout>()
{
    public override string Name => ApiConstants.Auth;

    public override int Version => 6;

    public override string Method => ApiConstants.MethodLogout;

    public override SerializationFormats SerializationFormat => SerializationFormats.Form;
}
