using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.User;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;

/// <summary>
/// Deletes DSM accounts.
/// </summary>
public class CoreUserDeleteParameters(CoreUserDeleteEntry? entry = null)
    : ApiParametersBase<CoreUserDeleteEntry>(entry)
{
    public override string Name => ApiConstants.CoreUser;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodDelete;
}
