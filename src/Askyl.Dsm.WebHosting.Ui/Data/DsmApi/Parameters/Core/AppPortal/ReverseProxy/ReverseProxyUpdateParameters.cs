using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;

public class ReverseProxyUpdateParameters(Models.ReverseProxy.ReverseProxy proxy)
    : ApiParametersBase<Models.ReverseProxy.ReverseProxy>(proxy)
{
    public override string Name => ApiConstants.AppPortalReverseProxy;

    protected override string JsonParameterName => "entry";

    public override int Version => 1;

    public override string Method => "update";
}
