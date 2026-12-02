using Content.Server.Power.Components;
using Content.Server.Power.NodeGroups;
using Content.Shared.NodeContainer;
using Content.Shared.Power;
using Robust.Shared.Timing;

namespace Content.Server.Power.EntitySystems;

public sealed class AutomaticTransferPowerSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly PowerNetSystem _powerNet = default!;

    public override void Initialize()
    {
        base.Initialize();

        UpdatesAfter.Add(typeof(PowerNetSystem));
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<AutomaticTransferPowerComponent>();
        while (query.MoveNext(out var uid, out var component))
        {
            UpdateTransfer(uid, component);
        }
    }

    private void UpdateTransfer(EntityUid uid, AutomaticTransferPowerComponent component)
    {
        if (_timing.CurTime < component.NextSwitchTime ||
            !TryComp(uid, out BatteryChargerComponent? charger) ||
            !TryComp(uid, out PowerNetworkBatteryComponent? battery) ||
            !TryComp(uid, out NodeContainerComponent? container) ||
            !container.Nodes.TryGetValue(component.MainNode, out var main) ||
            !container.Nodes.TryGetValue(component.EmergencyNode, out var emergency))
            return;

        // Prefer the main input whenever it can sustain the output, even while the local buffer recharges.
        var inputDemand = Math.Max(component.SupplyThreshold,
            Math.Min(battery.LoadingNetworkDemand, battery.MaxSupply) / battery.Efficiency);
        var mainCanCarryLoad = main.NodeGroup is IPowerNet primary &&
            _powerNet.HasAvailableSupply(primary.NetworkNode, inputDemand, battery.NetworkBattery.Id);
        var reserveAvailable = !mainCanCarryLoad && emergency.NodeGroup is IPowerNet reserve &&
            _powerNet.HasAvailableSupply(reserve.NetworkNode, null, battery.NetworkBattery.Id);
        var desired = reserveAvailable ? emergency : main;
        component.ActiveNode = desired.Name;
        if (charger.NodeId == desired.Name && charger.Voltage == (Voltage) desired.NodeGroupID)
            return;

        charger.NodeId = desired.Name;
        charger.Voltage = (Voltage) desired.NodeGroupID;

        component.NextSwitchTime = _timing.CurTime + component.SwitchCooldown;
    }
}
