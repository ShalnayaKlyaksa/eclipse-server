using System.Numerics;
using Content.Shared.ActionBlocker;
using Content.Shared.Alert;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Dragon;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusEffectNew;
using Content.Shared.StatusEffectNew.Components;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Dragon;

public sealed partial class SpaceDragonCombatSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private StatusEffectsSystem _status = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly SoundPathSpecifier Roar = new("/Audio/Animals/space_dragon_roar.ogg");
    private static readonly EntProtoId FuryEffect = "StatusEffectSpaceDragonFury";
    private static readonly ProtoId<AlertPrototype> FuryAlert = "SpaceDragonFury";
    private static readonly TimeSpan FuryDuration = TimeSpan.FromSeconds(60);
    private static readonly DamageSpecifier SweepDamage = new() { DamageDict = { ["Blunt"] = 18 } };
    private const float HearingRange = 18f;
    private const float BattleRoarHearingRange = 26f;
    private const float SweepRange = 2.7f;
    private const int MaxFuryStacks = 3;
    private const float FuryDamagePerStack = 0.1f;

    public override void Initialize()
    {
        SubscribeLocalEvent<SpaceDragonCombatComponent, SpaceDragonRoarActionEvent>(OnRoar);
        SubscribeLocalEvent<SpaceDragonCombatComponent, SpaceDragonBattleRoarActionEvent>(OnBattleRoar);
        SubscribeLocalEvent<SpaceDragonCombatComponent, SpaceDragonTailSweepActionEvent>(OnTailSweep);
        SubscribeLocalEvent<SpaceDragonCombatComponent, GetMeleeDamageEvent>(OnGetMeleeDamage);
        SubscribeLocalEvent<SpaceDragonFuryComponent, StatusEffectRemovedEvent>(OnFuryRemoved);
    }

    private void OnRoar(Entity<SpaceDragonCombatComponent> ent, ref SpaceDragonRoarActionEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        PlayRoar(ent, AudioParams.Default.WithMaxDistance(HearingRange));
    }

    private void OnBattleRoar(Entity<SpaceDragonCombatComponent> ent, ref SpaceDragonBattleRoarActionEvent args)
    {
        if (args.Handled)
            return;

        var stacks = GetFuryStacks(ent);
        if (!_status.TrySetStatusEffectDuration(ent, FuryEffect, out var effect, FuryDuration)
            || !TryComp<SpaceDragonFuryComponent>(effect, out var fury))
            return;

        args.Handled = true;
        fury.Stacks = Math.Min(MaxFuryStacks, stacks + 1);
        _alerts.UpdateAlert(ent.Owner, FuryAlert, (short) fury.Stacks, cooldown: _timing.CurTime + FuryDuration);
        PlayRoar(ent, AudioParams.Default.WithMaxDistance(BattleRoarHearingRange).WithVolume(3f).WithPitchScale(0.86f));
    }

    private void OnFuryRemoved(Entity<SpaceDragonFuryComponent> ent, ref StatusEffectRemovedEvent args)
    {
        _alerts.ClearAlert(args.Target, FuryAlert);
    }

    private void OnGetMeleeDamage(Entity<SpaceDragonCombatComponent> ent, ref GetMeleeDamageEvent args)
    {
        if (args.User != ent.Owner)
            return;

        var stacks = GetFuryStacks(ent);
        if (stacks > 0)
            args.Damage *= 1f + FuryDamagePerStack * stacks;
    }

    private int GetFuryStacks(EntityUid dragon)
    {
        if (!_status.TryGetStatusEffect(dragon, FuryEffect, out var effect)
            || !TryComp<StatusEffectComponent>(effect, out var status)
            || status.EndEffectTime <= _timing.CurTime
            || !TryComp<SpaceDragonFuryComponent>(effect, out var fury))
            return 0;

        return fury.Stacks;
    }

    private void PlayRoar(EntityUid dragon, AudioParams parameters)
    {
        var origin = Transform(dragon).Coordinates;
        if (_audio.PlayStatic(Roar, Filter.Pvs(dragon, rangeMultiplier: 3f), origin, true, parameters) is { } audio)
        {
            audio.Component.Flags |= AudioFlags.NoOcclusion;
            Dirty(audio.Entity, audio.Component);
        }
    }

    private void OnTailSweep(Entity<SpaceDragonCombatComponent> ent, ref SpaceDragonTailSweepActionEvent args)
    {
        if (args.Handled || !_blocker.CanAttack(ent))
            return;

        args.Handled = true;
        var origin = _transform.GetMapCoordinates(ent.Owner);
        var damage = SweepDamage * (1f + FuryDamagePerStack * GetFuryStacks(ent));
        foreach (var target in _lookup.GetEntitiesInRange<MobStateComponent>(origin, SweepRange))
        {
            if (target.Owner == ent.Owner
                || _mobState.IsDead(target.Owner, target.Comp)
                || !_interaction.InRangeAndAccessible(ent.Owner, target.Owner, SweepRange)
                || !_blocker.CanAttack(ent, target.Owner))
                continue;

            var offset = _transform.GetWorldPosition(target.Owner) - origin.Position;
            _damage.TryChangeDamage(target.Owner, damage, origin: ent.Owner);
            if (offset.LengthSquared() > 0.001f)
                _throwing.TryThrow(target.Owner, Vector2.Normalize(offset) * 1.5f, 6f, ent.Owner,
                    pushbackRatio: 0f, recoil: false, animated: false, playSound: false, doSpin: false);
        }
    }
}
