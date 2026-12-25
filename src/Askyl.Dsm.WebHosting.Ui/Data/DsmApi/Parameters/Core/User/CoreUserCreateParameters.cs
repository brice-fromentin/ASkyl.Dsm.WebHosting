using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.User;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.User;

/// <summary>
/// Creates a DSM account.
/// </summary>
public class CoreUserCreateParameters(CoreUserCreateEntry? entry = null)
    : ApiParametersBase<CoreUserCreateEntry>(entry)
{
    public override string Name => ApiConstants.CoreUser;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodCreate;

    protected override bool QuotesStrings => true;
}
