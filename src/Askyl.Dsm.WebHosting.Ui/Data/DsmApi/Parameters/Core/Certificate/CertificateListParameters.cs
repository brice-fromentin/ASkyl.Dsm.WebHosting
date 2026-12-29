using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Certificate;

/// <summary>
/// DSM's certificates, each with the services bound to it (a reverse-proxy rule is one, by its UUID).
/// </summary>
public class CertificateListParameters()
    : ApiParametersBase<ApiParametersNone>()
{
    public override string Name => ApiConstants.CoreCertificateCrt;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodList;
}
