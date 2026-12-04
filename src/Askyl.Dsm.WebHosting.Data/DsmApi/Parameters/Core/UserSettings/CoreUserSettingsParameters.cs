using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.UserSettings;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.UserSettings;

/// <summary>
/// SYNO.Core.UserSettings.get, which takes no payload and returns every user setting.
/// </summary>
public class CoreUserSettingsParameters()
    : ApiParametersBase<CoreUserSettingsEntry>()
{
    public override string Name => ApiConstants.CoreUserSettings;

    public override int Version => 1;

    public override string Method => ApiConstants.MethodGet;

    public override SerializationFormats SerializationFormat => SerializationFormats.Form;
}
