using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Clothing.Components;
using Content.Shared.Inventory;
using Content.Shared.Popups;
using Robust.Shared.Network;

namespace Content.Shared.Armor;

public sealed class HardFullstackArmorSystem : EntitySystem
{
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly INetManager _net = default!;

    public BodyPartSlot GetAimedPart(EntityUid user)
        => TryComp<AimTargetComponent>(user, out var aim) && aim.CurrentTarget != BodyPartTarget.Auto
            ? aim.CurrentTarget.ToSlot() : BodyPartSlot.Chest;

    public bool IsNeedleBlocked(EntityUid target, BodyPartSlot part = BodyPartSlot.Chest)
    {
        const SlotFlags body = SlotFlags.OUTERCLOTHING | SlotFlags.INNERCLOTHING;
        var coveringSlots = part switch
        {
            BodyPartSlot.Head => SlotFlags.HEAD | SlotFlags.MASK,
            BodyPartSlot.Neck => SlotFlags.HEAD | SlotFlags.NECK,
            BodyPartSlot.LeftHand or BodyPartSlot.RightHand => body | SlotFlags.GLOVES,
            BodyPartSlot.LeftFoot or BodyPartSlot.RightFoot => body | SlotFlags.FEET,
            BodyPartSlot.LeftShin or BodyPartSlot.RightShin or BodyPartSlot.LeftThigh or BodyPartSlot.RightThigh
                => body | SlotFlags.LEGS,
            _ => body,
        };

        var worn = _inventory.GetSlotEnumerator(target, coveringSlots);
        while (worn.NextItem(out var item, out var slot))
        {
            if (TryComp<HardFullstackArmorComponent>(item, out var armor)
                && (armor.Slots & slot.SlotFlags & coveringSlots) != 0
                && (!TryComp<MaskComponent>(item, out var mask) || !mask.IsToggled))
                return true;
        }

        return false;
    }

    public bool TryBlockNeedle(EntityUid user, EntityUid target, BodyPartSlot part = BodyPartSlot.Chest)
    {
        if (!IsNeedleBlocked(target, part))
            return false;

        if (_net.IsServer)
            _popup.PopupEntity(Loc.GetString("advanced-health-needle-blocked-by-armor"), target, user, PopupType.SmallCaution);
        return true;
    }
}
