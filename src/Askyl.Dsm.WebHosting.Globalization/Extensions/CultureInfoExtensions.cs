using System.Globalization;
using Askyl.Dsm.WebHosting.Constants.Globalization;

namespace Askyl.Dsm.WebHosting.Globalization.Extensions;

public static class CultureInfoExtensions
{
    extension(CultureInfo culture)
    {
        public string GetTextDirection()
        {
            return culture.TextInfo.IsRightToLeft ? GlobalizationConstants.TextDirectionRtl : GlobalizationConstants.TextDirectionLtr;
        }
    }
}
