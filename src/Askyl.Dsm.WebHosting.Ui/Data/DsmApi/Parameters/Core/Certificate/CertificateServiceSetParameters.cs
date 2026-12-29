using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Certificate;

/// <summary>
/// Moves services to another certificate, as DSM's Certificate > Settings screen does: the settings as one JSON field.
/// </summary>
public class CertificateServiceSetParameters()
    : ApiParametersBase<CertificateServiceSettings>()
{
    public override string Name => ApiConstants.CoreCertificateService;

    protected override string JsonParameterName => "settings";

    public override int Version => 1;

    public override string Method => ApiConstants.MethodSet;
}
