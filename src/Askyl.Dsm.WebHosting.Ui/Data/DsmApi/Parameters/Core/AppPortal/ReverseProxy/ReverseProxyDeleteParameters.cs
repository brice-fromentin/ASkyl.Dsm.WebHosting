using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.ReverseProxy;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;

public class ReverseProxyDeleteParameters()
    : ApiParametersBase<ReverseProxyUuids>()
{
    public override string Name => ApiConstants.AppPortalReverseProxy;

    protected override string JsonParameterName => "uuids";

    public override int Version => 1;

    public override string Method => ApiConstants.MethodDelete;
}
