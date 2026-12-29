using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;

public class ReverseProxyCreateParameters(Models.ReverseProxy.ReverseProxy? entry = null)
    : ApiParametersBase<Models.ReverseProxy.ReverseProxy>(entry)
{
    public override string Name => ApiConstants.AppPortalReverseProxy;

    protected override string JsonParameterName => "entry";

    public override int Version => 1;

    public override string Method => ApiConstants.MethodCreate;
}
