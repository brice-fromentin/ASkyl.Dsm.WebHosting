using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;

public class ApiInformationResponse : ApiResponseBase<Dictionary<string, ApiInformation>>
{
}

/*
{
    "data": {
        "SYNO.API.Auth": {
            "maxVersion": 7,
            "minVersion": 1,
            "path": "entry.cgi"
        }
    },
    "success": true
}
*/
