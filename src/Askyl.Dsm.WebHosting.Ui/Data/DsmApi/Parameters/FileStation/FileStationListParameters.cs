using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.FileStation;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.FileStation;

public class FileStationListParameters(FileStationList? entry = null)
    : ApiParametersBase<FileStationList>(entry)
{
    public override string Name => ApiConstants.FileStationList;

    public override int Version => 2;

    public override string Method => ApiConstants.MethodList;
}
