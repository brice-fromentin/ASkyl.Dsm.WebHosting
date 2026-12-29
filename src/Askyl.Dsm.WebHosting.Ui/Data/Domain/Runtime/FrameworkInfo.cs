namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

public class FrameworkInfo(string type = "", string version = "")
{
    public string Type { get; set; } = type;
    public string Version { get; set; } = version;
}
