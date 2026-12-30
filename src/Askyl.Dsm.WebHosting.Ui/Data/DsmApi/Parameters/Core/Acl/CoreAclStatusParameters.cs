using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Acl;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Acl;

public class CoreAclStatusParameters(CoreAclTask? entry = null)
    : ApiParametersBase<CoreAclTask>(entry)
{
    public override string Name => ApiConstants.CoreAcl;

    public override int Version => 1;

    public override string Method => "status";

    protected override bool QuotesStrings => true;
}
