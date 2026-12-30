using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.User;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;

/// <summary>
/// SYNO.Core.User.get for one user, the call that validates the signed-in session.
/// </summary>
public class CoreUserGetParameters(CoreUserGetEntry? entry = null)
    : ApiParametersBase<CoreUserGetEntry>(entry)
{
    public override string Name => ApiConstants.CoreUser;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodGet;

    protected override bool QuotesStrings => true;
}
