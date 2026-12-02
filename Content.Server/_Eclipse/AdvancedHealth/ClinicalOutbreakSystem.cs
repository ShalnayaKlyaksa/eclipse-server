using Content.Server.StationEvents.Events;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.GameTicking.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Eclipse.AdvancedHealth;

[RegisterComponent]
public sealed partial class ClinicalOutbreakComponent : Component
{
    [DataField] public List<ProtoId<AdvancedDiseasePrototype>> Conditions = new() { "SpaceFlu", "ClinicalGastroenteritis", "ClinicalCellulitis" };
    [DataField] public bool IncludeSpeciesConditions = true;
}

/// <summary>A single patient starts a clinical incident; no station-wide instant infection.</summary>
public sealed class ClinicalOutbreakSystem : StationEventSystem<ClinicalOutbreakComponent>
{
    [Dependency] private readonly AdvancedDiseaseSystem _clinical = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;

    protected override void Started(EntityUid uid, ClinicalOutbreakComponent comp, GameRuleComponent rule, GameRuleStartedEvent args)
    {
        if (!TryGetRandomStation(out var station)) return;
        var conditions = new List<ProtoId<AdvancedDiseasePrototype>>(comp.Conditions);
        if (comp.IncludeSpeciesConditions)
            foreach (var condition in _prototypes.EnumeratePrototypes<AdvancedDiseasePrototype>())
                if (condition.RequiredSpecies != null)
                    conditions.Add(condition.ID);
        _random.Shuffle(conditions);
        var candidates = new List<EntityUid>();
        var query = EntityQueryEnumerator<ActorComponent, AdvancedHealthComponent, TransformComponent>();
        while (query.MoveNext(out var patient, out _, out _, out var transform))
            if (StationSystem.GetOwningStation(patient, transform) == station
                && (!TryComp<AdvancedDiseaseComponent>(patient, out var state) || state.Active.Count == 0))
                candidates.Add(patient);
        _random.Shuffle(candidates);
        foreach (var patient in candidates)
        foreach (var condition in conditions)
            if (_clinical.ApplyCondition(patient, condition, 0.25f))
            {
                ChatSystem.DispatchStationAnnouncement(station.Value, Loc.GetString("clinical-outbreak-announcement"));
                return;
            }
    }
}
