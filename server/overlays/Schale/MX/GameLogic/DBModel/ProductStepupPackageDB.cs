namespace Schale.MX.GameLogic.DBModel;

/// <summary>
/// Native stair-step cash-shop progress. CurrentStep is the number of completed
/// steps, so CurrentStep + 1 is the next purchasable/claimable step.
/// </summary>
public class ProductStepupPackageDB
{
    public long Id { get; set; }
    public int CurrentStep { get; set; }
}
