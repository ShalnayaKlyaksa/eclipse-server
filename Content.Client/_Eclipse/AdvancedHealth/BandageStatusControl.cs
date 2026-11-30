using Content.Client.Stylesheets;
using Content.Shared._Eclipse.AdvancedHealth;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client._Eclipse.AdvancedHealth;

internal sealed class BandageStatusControl : Label
{
    private readonly AdvancedBandageRollComponent _roll;
    private int _shownPercent = -1;

    public BandageStatusControl(AdvancedBandageRollComponent roll)
    {
        _roll = roll;
        AddStyleClass(StyleClass.ItemStatus);
        UpdatePercent();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        UpdatePercent();
    }

    private void UpdatePercent()
    {
        var percent = Math.Clamp((int) MathF.Round(_roll.Durability), 0, 100);
        if (_shownPercent == percent)
            return;

        _shownPercent = percent;
        Text = Loc.GetString("advanced-health-bandage-durability", ("percent", percent));
    }
}
