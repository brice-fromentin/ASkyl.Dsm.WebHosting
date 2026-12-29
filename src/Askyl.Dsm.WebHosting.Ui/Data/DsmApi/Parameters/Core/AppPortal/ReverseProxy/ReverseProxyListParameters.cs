using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;

public class ReverseProxyListParameters()
    : ApiParametersBase<ApiParametersNone>()
{
    public override string Name => ApiConstants.AppPortalReverseProxy;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodList;
}
