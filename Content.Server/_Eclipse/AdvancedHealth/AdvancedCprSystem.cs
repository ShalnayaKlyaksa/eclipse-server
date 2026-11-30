using System.Linq;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.ActionBlocker;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.Verbs;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class AdvancedCprSystem : EntitySystem
{
    [Dependency] private readonly AdvancedTreatmentSystem _treatments = default!;
    [Dependency] private readonly ActionBlockerSystem _actions = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly SharedMedicalConditionSystem _conditions = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedRottingSystem _rotting = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private static readonly TimeSpan SessionDuration = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan InactivityTimeout = TimeSpan.FromSeconds(6);

    private sealed class Session(int id, Entity<AdvancedHealthComponent> patient, TimeSpan startedAt)
    {
        public readonly int Id = id;
        public readonly Entity<AdvancedHealthComponent> Patient = patient;
        public readonly TimeSpan StartedAt = startedAt;
        public readonly AdvancedCprRhythm Rhythm = new();
        public TimeSpan LastInput = startedAt;
        public int Hits;
    }

    private readonly Dictionary<EntityUid, Session> _operators = new();
    private readonly HashSet<EntityUid> _patients = new();
    private int _nextId;

    public override void Initialize()
    {
        SubscribeNetworkEvent<AdvancedCprInputEvent>(OnInput);
    }

    private string? GetBlocker(EntityUid user, Entity<AdvancedHealthComponent> patient)
    {
        if (_mobState.IsDead(patient) || patient.Comp.IsBrainDestroyed || _rotting.IsRotten(patient))
            return "advanced-cpr-blocked-dead";
        if (!patient.Comp.IsHeartStopped)
            return "advanced-cpr-blocked-pulse";
        if (user == patient.Owner || !patient.Comp.ExpectedInternalOrgans.Contains("Heart")
            || !patient.Comp.BodyParts.TryGetValue(BodyPartSlot.Chest, out var chest) || chest.IsDestroyed || chest.IsSurgicalOpen)
            return "advanced-cpr-blocked-chest";
        if (!_actions.CanInteract(user, patient) || !_interaction.InRangeUnobstructed(user, patient.Owner)
            || !_treatments.CanTreat(user, null))
            return "advanced-cpr-blocked-access";
        if (_hands.EnumerateHands(user).Count(hand => _hands.GetHeldItem(user, hand) == null && _conditions.CanUseHand(user, hand)) < 2)
            return "advanced-cpr-blocked-hands";

        return null;
    }

    internal void AddVerb(Entity<AdvancedHealthComponent> patient, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        var health = patient.Comp;
        if (!args.CanAccess || user == patient.Owner || !health.ExpectedInternalOrgans.Contains("Heart")
            || !(health.IsHeartStopped || health.IsUnconscious || _standing.IsDown(patient.Owner) || _mobState.IsDead(patient)))
            return;

        var blocker = _patients.Contains(patient) ? "advanced-cpr-blocked-active" : GetBlocker(user, patient);
        if (blocker == null && !args.CanInteract)
            blocker = "advanced-cpr-blocked-access";

        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("advanced-cpr-start"),
            Priority = 10,
            Disabled = blocker != null,
            Message = blocker == null ? null : Loc.GetString(blocker),
            Act = () => Start(user, patient),
        });
    }

    private void Start(EntityUid user, Entity<AdvancedHealthComponent> patient)
    {
        if (!TryComp<ActorComponent>(user, out var actor) || GetBlocker(user, patient) != null || !_patients.Add(patient))
            return;

        Stop(user);
        var session = new Session(++_nextId, patient, _timing.RealTime);
        _operators.Add(user, session);
        RaiseNetworkEvent(new AdvancedCprOpenEvent(session.Id), Filter.SinglePlayer(actor.PlayerSession));
    }

    private void OnInput(AdvancedCprInputEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user || !_operators.TryGetValue(user, out var session)
            || session.Id != ev.Id)
            return;

        var now = _timing.RealTime;
        if (ev.Input == AdvancedCprInput.Cancel || IsExpired(session, now) || GetBlocker(user, session.Patient) != null)
        {
            Stop(user);
            return;
        }

        if (ev.Input == AdvancedCprInput.Press)
        {
            if (session.Rhythm.Press(now.TotalSeconds))
                session.LastInput = now;
            return;
        }

        if (ev.Input != AdvancedCprInput.Release)
            return;

        // A steady connection delay shifts both transition times by the same amount.
        var feedback = session.Rhythm.Release(now.TotalSeconds);
        if (feedback == AdvancedCprFeedback.Ignored)
            return;

        session.LastInput = now;
        if (feedback == AdvancedCprFeedback.Good)
        {
            session.Hits++;
            session.Patient.Comp.CprSupport = Math.Min(1f, session.Patient.Comp.CprSupport + 0.34f);
            Dirty(session.Patient);

            if (session.Hits >= AdvancedCprRhythm.TargetCompressions)
            {
                Stop(user, feedback);
                return;
            }
        }

        SendStatus(session, feedback, false, args.SenderSession);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.RealTime;
        foreach (var (user, session) in _operators)
        {
            if (!HasComp<ActorComponent>(user) || !HasComp<AdvancedHealthComponent>(session.Patient)
                || IsExpired(session, now) || GetBlocker(user, session.Patient) != null)
                Stop(user);
        }
    }

    private static bool IsExpired(Session session, TimeSpan now)
        => now - session.StartedAt >= SessionDuration || now - session.LastInput >= InactivityTimeout;

    private void Stop(EntityUid user, AdvancedCprFeedback feedback = AdvancedCprFeedback.Ignored)
    {
        if (!_operators.Remove(user, out var session))
            return;

        _patients.Remove(session.Patient);
        if (TryComp<ActorComponent>(user, out var actor))
            SendStatus(session, feedback, true, actor.PlayerSession);
    }

    private void SendStatus(Session session, AdvancedCprFeedback feedback, bool stopped, ICommonSession player)
        => RaiseNetworkEvent(new AdvancedCprStatusEvent(session.Id, session.Hits, feedback,
            session.Rhythm.CompressionsPerMinute, stopped), Filter.SinglePlayer(player));
}
