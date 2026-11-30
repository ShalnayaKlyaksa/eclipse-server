using Content.Server.Body.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.ActionBlocker;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class ManualVentilationSystem : EntitySystem
{
    [Dependency] private readonly ActionBlockerSystem _actions = default!;
    [Dependency] private readonly AdvancedTreatmentSystem _treatment = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly RespiratorSystem _respirator = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ManualVentilationBagComponent, AfterInteractEvent>(OnUse);
        SubscribeLocalEvent<ManualVentilationBagComponent, ManualVentilationDoAfterEvent>(OnComplete);
    }

    private void OnUse(Entity<ManualVentilationBagComponent> bag, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target
            || !TryComp<AdvancedHealthComponent>(target, out var health)
            || !CanOperate(args.User, bag, target))
            return;

        args.Handled = true;
        if (!CanSupport(target, health))
        {
            _popup.PopupEntity(Loc.GetString("medical-ventilation-unavailable"), target, args.User);
            return;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, 2.2f,
            new ManualVentilationDoAfterEvent(), bag, target: target, used: bag)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private void OnComplete(Entity<ManualVentilationBagComponent> bag, ref ManualVentilationDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Target is not { } target
            || !TryComp<AdvancedHealthComponent>(target, out var health)
            || !CanOperate(args.User, bag, target) || !CanSupport(target, health))
            return;

        args.Handled = true;
        health.ManualVentilationTime = 12f;
        health.IsManuallyVentilated = true;
        Dirty(target, health);
        _popup.PopupEntity(Loc.GetString("medical-ventilation-started"), target, args.User);
    }

    private bool CanOperate(EntityUid user, EntityUid bag, EntityUid target)
        => user != target && _hands.GetActiveItem(user) == bag && _treatment.CanTreat(user, bag)
            && _actions.CanInteract(user, target) && _interaction.InRangeUnobstructed(user, target);

    private bool CanSupport(EntityUid target, AdvancedHealthComponent health)
        => !_mobState.IsDead(target) && health.HasViableVentilationAirway
            && (health.IsHeartStopped || health.IsUnconscious || health.RespiratoryDepression >= 0.2f
                || health.Oxygenation <= health.CriticalOxygenation)
            && _respirator.HasManualVentilationGas(target);
}
