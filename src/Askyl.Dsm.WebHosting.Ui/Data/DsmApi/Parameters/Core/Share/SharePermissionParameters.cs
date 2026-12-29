using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Share;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Share;

/// <summary>
/// Lists an account's permission on every shared folder, or sets those the entry carries.
/// </summary>
public class SharePermissionParameters(SharePermissionQuery? entry = null)
    : ApiParametersBase<SharePermissionQuery>(entry)
{
    #region Constants

    private const string MethodListByUser = "list_by_user";

    private const string MethodSetByUser = "set_by_user_group";

    #endregion

    public override string Name => ApiConstants.CoreSharePermission;

    public override int Version => 1;

    public override string Method => Parameters.Permissions is null ? MethodListByUser : MethodSetByUser;
}
