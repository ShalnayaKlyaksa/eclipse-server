using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Medical.Healing;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class DressingPreparationSystem : EntitySystem
{
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedStackSystem _stacks = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ImprovisedDressingSourceComponent, GetVerbsEvent<AlternativeVerb>>(OnDressingSourceVerbs);
        SubscribeLocalEvent<AdvancedBandageRollComponent, ComponentStartup>(OnRollStartup);
    }

    private void OnDressingSourceVerbs(Entity<ImprovisedDressingSourceComponent> source, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("advanced-health-prepare-dressing"),
            Act = () =>
            {
                if (TryComp<StackComponent>(source, out var stack) && _stacks.TryUse((source.Owner, stack), 1))
                    _hands.PickupOrDrop(user, SpawnNextToOrDrop(source.Comp.Dressing, user));
            },
        });
    }

    private void OnRollStartup(Entity<AdvancedBandageRollComponent> roll, ref ComponentStartup args)
    {
        if (HasComp<StackComponent>(roll))
            Timer.Spawn(0, () => UnstackLegacyDressing(roll.Owner));
    }

    private void UnstackLegacyDressing(EntityUid uid)
    {
        if (!TryComp<AdvancedBandageRollComponent>(uid, out var roll) || !TryComp<StackComponent>(uid, out var stack))
            return;

        if (TryComp<ImprovisedDressingSourceComponent>(uid, out var source))
        {
            // A saved cloth stack may have a partly used dressing in its first unit.
            if (roll.Durability < roll.MaxDurability && _stacks.TryUse((uid, stack), 1) && roll.Durability > 0.5f)
            {
                var dressing = SpawnNextToOrDrop(source.Dressing, uid);
                var dressingRoll = Comp<AdvancedBandageRollComponent>(dressing);
                dressingRoll.Durability = roll.Durability;
                Dirty(dressing, dressingRoll);
            }
            RemComp<AdvancedBandageRollComponent>(uid);
            RemComp<AdvancedTreatmentComponent>(uid);
            RemComp<HealingComponent>(uid);
            return;
        }

        if (stack.StackTypeId.Id != "Gauze")
            return;

        var count = _stacks.GetCount((uid, stack));
        RemComp<StackComponent>(uid);
        for (var i = 1; i < count; i++)
            SpawnNextToOrDrop("Gauze", uid);
        if (count == 0 || roll.Durability <= 0.5f)
            QueueDel(uid);
    }
}
