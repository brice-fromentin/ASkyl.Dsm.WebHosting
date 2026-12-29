using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Acl;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Acl;

public class CoreAclSetParameters(CoreAclSet? entry = null)
    : ApiParametersBase<CoreAclSet>(entry)
{
    public override string Name => ApiConstants.CoreAcl;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodSet;
}
