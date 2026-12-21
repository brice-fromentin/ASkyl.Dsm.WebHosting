namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// A loopback port nothing listens on, in every run. Below 1024, so no test can bind it without root: a port reserved and
/// released instead can be handed to anything that asks for port 0 before the check runs.
/// </summary>
static class ClosedLoopbackPort
{
    #region Constants

    public const int Value = 1;

    #endregion
}
