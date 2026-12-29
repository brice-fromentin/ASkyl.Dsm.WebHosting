using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Info;

public class InformationsQueryParameters()
    : ApiParametersBase<ApiInformationQuery>()
{
    public override string Name => ApiConstants.Info;

    public override int Version => 1;

    public override string Method => "query";
}
