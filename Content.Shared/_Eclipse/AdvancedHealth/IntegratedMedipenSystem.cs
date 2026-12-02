using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Network;

namespace Content.Shared._Eclipse.AdvancedHealth;

public sealed class IntegratedMedipenSystem : EntitySystem
{
    public const string CartridgeSlot = "suit_medipen";
    private const string ActionId = "ActionActivateIntegratedMedipen";

    [Dependency] private readonly ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private readonly InjectorSystem _injector = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly ItemSlotsSystem _slots = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly INetManager _net = default!;

    public override void Initialize()
    {
        if (!_net.IsServer)
            return;

        SubscribeLocalEvent<IntegratedMedipenComponent, GetItemActionsEvent>(OnGetActions);
        SubscribeLocalEvent<IntegratedMedipenComponent, ActivateIntegratedMedipenEvent>(OnActivate);
        SubscribeLocalEvent<IntegratedMedipenComponent, ExaminedEvent>(OnExamine);
    }

    private void OnGetActions(Entity<IntegratedMedipenComponent> suit, ref GetItemActionsEvent args)
    {
        if (args.SlotFlags is { } flags && (flags & SlotFlags.OUTERCLOTHING) != 0)
            args.AddAction(ref suit.Comp.Action, ActionId);
    }

    private void OnActivate(Entity<IntegratedMedipenComponent> suit, ref ActivateIntegratedMedipenEvent args)
    {
        if (!args.Handled)
            args.Handled = TryActivate(suit, args.Performer, args.Performer);
    }

    private void OnExamine(Entity<IntegratedMedipenComponent> suit, ref ExaminedEvent args)
    {
        var cartridge = _slots.GetItemOrNull(suit, CartridgeSlot);
        var state = cartridge is not { } item ? "integrated-medipen-empty"
            : _injector.TryGetMedipenDose(item, out _) ? "integrated-medipen-loaded" : "integrated-medipen-spent";
        args.PushMarkup(Loc.GetString(state));
    }

    public void AddAssistVerb(Entity<AdvancedHealthComponent> wearer, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.User == wearer.Owner || !CanOperate(args.User, wearer)
            || GetWornSuit(wearer) is not { } suit || _slots.GetItemOrNull(suit, CartridgeSlot) is not { } cartridge
            || !_injector.TryGetMedipenDose(cartridge, out _))
            return;

        var user = args.User;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("integrated-medipen-assist"),
            Act = () => TryActivate(suit, user, wearer),
        });
    }

    private EntityUid? GetWornSuit(EntityUid wearer)
        => _inventory.TryGetSlotEntity(wearer, "outerClothing", out var suit) && HasComp<IntegratedMedipenComponent>(suit)
            ? suit : null;

    private bool CanOperate(EntityUid user, Entity<AdvancedHealthComponent> wearer)
        => !_mobState.IsDead(wearer) && _actionBlocker.CanConsciouslyPerformAction(user)
            && _actionBlocker.CanInteract(user, wearer)
            && (user == wearer.Owner
                ? !wearer.Comp.IsUnconscious && !_mobState.IsCritical(wearer)
                : (wearer.Comp.IsUnconscious || _mobState.IsCritical(wearer))
                    && _interaction.InRangeUnobstructed(user, wearer.Owner));

    private bool TryActivate(EntityUid suit, EntityUid user, EntityUid target)
    {
        if (suit != GetWornSuit(target) || !TryComp<AdvancedHealthComponent>(target, out var health)
            || !CanOperate(user, (target, health)))
            return false;

        if (_slots.GetItemOrNull(suit, CartridgeSlot) is not { } cartridge || !_injector.TryGetMedipenDose(cartridge, out _))
        {
            _popup.PopupEntity(Loc.GetString("integrated-medipen-empty"), target, user);
            return false;
        }

        if (!_injector.TryInjectIntegratedMedipen(cartridge, user, target))
        {
            _popup.PopupEntity(Loc.GetString("integrated-medipen-unavailable"), target, user);
            return false;
        }

        _popup.PopupEntity(Loc.GetString("integrated-medipen-used"), target, user);
        return true;
    }
}
