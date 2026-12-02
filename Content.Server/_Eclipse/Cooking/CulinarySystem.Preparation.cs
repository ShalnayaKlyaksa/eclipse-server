using System.Linq;
using Content.Server.Nutrition.Components;
using Content.Shared._Eclipse.Cooking;
using Content.Shared.Chemistry.Components;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Nutrition;
using Content.Shared.Nutrition.Components;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.Cooking;

public sealed partial class CulinarySystem
{
    private static readonly ProtoId<TagPrototype> SliceTag = "Slice";
    private const uint ChoppedFlag = 1u << (int) CulinaryMethod.Chop;
    private const uint GroundFlag = 1u << (int) CulinaryMethod.Grind;
    private const uint PeeledFlag = 1u << (int) CulinaryMethod.Peel;

    private CulinaryMethod? PreparationMethod(EntityUid tool)
    {
        if (TryComp<CulinaryPreparationToolComponent>(tool, out var preparation)) return preparation.Method;
        return TryComp<UtensilComponent>(tool, out var utensil) && (utensil.Types & UtensilType.Knife) != 0
            ? CulinaryMethod.Chop : null;
    }

    private void OnPrepareFood(Entity<EdibleComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || HasComp<CulinaryStationComponent>(ent) || HasComp<CulinaryVesselComponent>(ent)) return;
        var method = PreparationMethod(args.Used);
        if (method == null || method == CulinaryMethod.Chop && HasComp<SliceableFoodComponent>(ent)) return;
        if (!FoodSolution(ent, out var food)) return;
        Stamp(ent, food);
        var data = ReadData(food.Comp.Solution);
        if (method == CulinaryMethod.Peel &&
            (data == null || !CanPeel(ent, _foods.GetValueOrDefault(MetaData(ent).EntityPrototype?.ID ?? string.Empty), data.Methods)))
        {
            args.Handled = true;
            Notify(ent, args.User, "culinary-cannot-peel");
            return;
        }
        if (data == null) return;
        args.Handled = true;
        if ((data.Methods & (1u << (int) method.Value)) != 0)
        {
            Notify(ent, args.User, "culinary-preparation-done");
            return;
        }
        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, CulinaryMath.Seconds(method.Value),
            new CulinaryPrepareDoAfterEvent(), ent, ent, args.Used)
        {
            NeedHand = true, BreakOnMove = true, BreakOnDamage = true, BreakOnHandChange = true,
        });
    }

    private void OnPreparedFood(Entity<EdibleComponent> ent, ref CulinaryPrepareDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Used == null || PreparationMethod(args.Used.Value) is not {} method) return;
        args.Handled = ProcessFood(ent, method);
        if (args.Handled) Notify(ent, args.User, method switch
        {
            CulinaryMethod.Chop => "culinary-chopped",
            CulinaryMethod.Peel => "culinary-peeled",
            _ => "culinary-ground",
        });
    }

    private void OnSlicedFood(Entity<EdibleComponent> ent, ref BeforeFoodSlicedEvent args)
    {
        ProcessFood(ent, CulinaryMethod.Chop);
        if (MetaData(ent).EntityPrototype?.ID != "FoodDoughSlice" || !FoodSolution(ent, out var food)) return;
        var solution = food.Comp.Solution;
        foreach (var reagent in solution.Contents.ToArray())
        {
            if (reagent.Reagent.Data?.OfType<CulinaryData>().FirstOrDefault() is not {} ingredient) continue;
            var portion = (CulinaryData) ingredient.Clone();
            portion.Dumpling = true;
            ReplaceReagentData(solution, reagent, portion);
        }
        _solutions.UpdateChemicals(food);
    }

    private void OnStirred(Entity<CulinaryStationComponent> ent, ref CulinaryStirDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || ent.Comp.Working || ent.Comp.AllowedMethods.Any(CulinaryMath.IsHot)
            || args.Used == null || !TryComp<UtensilComponent>(args.Used, out var utensil)
            || (utensil.Types & UtensilType.Spoon) == 0 || !Batch(ent, out var batch) || TotalVolume(ent) <= 0) return;
        CommitIngredients(ent, batch);
        var solution = batch.Comp.Solution;
        foreach (var reagent in solution.Contents.ToArray())
        {
            if (reagent.Reagent.Data?.OfType<CulinaryData>().FirstOrDefault() is not {} ingredient) continue;
            var prepared = (CulinaryData) ingredient.Clone();
            // Cold salads can be served; stirring does not cook raw protein reagents or alter properties.
            prepared.Cooked = true;
            ReplaceReagentData(solution, reagent, prepared);
        }
        _solutions.UpdateChemicals(batch);
        ent.Comp.Ready = true; ent.Comp.Status = "culinary-status-ready";
        ent.Comp.FinishedMethod = null;
        args.Handled = true; Publish(ent);
    }

    /// <summary>Prepare a physical ingredient while retaining its item, volume, chemistry and per-reagent history.</summary>
    public bool ProcessFood(EntityUid uid, CulinaryMethod method)
    {
        if (method is not (CulinaryMethod.Chop or CulinaryMethod.Grind or CulinaryMethod.Peel) || !FoodSolution(uid, out var food)) return false;
        Stamp(uid, food);
        var solution = food.Comp.Solution;
        var data = ReadData(solution);
        var flag = 1u << (int) method;
        var profile = _foods.GetValueOrDefault(MetaData(uid).EntityPrototype?.ID ?? string.Empty);
        if (data == null || (data.Methods & flag) != 0 || method == CulinaryMethod.Peel && !CanPeel(uid, profile, data.Methods))
            return false;
        foreach (var reagent in solution.Contents.ToArray())
            if (reagent.Reagent.Data?.OfType<CulinaryData>().FirstOrDefault() is {} ingredient)
                ReplaceReagentData(solution, reagent, CulinaryMath.Process(ingredient, method, data));
        _solutions.UpdateChemicals(food);
        ApplyPreparationSprite(uid, profile, data.Methods | flag);
        return true;
    }

    private bool CanPeel(EntityUid uid, CulinaryIngredientPrototype? profile, uint methods)
        => profile?.PeelSprite != null && (methods & (ChoppedFlag | GroundFlag)) == 0 && !_tags.HasTag(uid, SliceTag);

    private void OnFoodMapInit(Entity<EdibleComponent> ent, ref MapInitEvent args)
    {
        EnsureProfiles();
        if (!_foods.TryGetValue(MetaData(ent).EntityPrototype?.ID ?? string.Empty, out var profile) ||
            profile is { PeelSprite: null, ChopSprite: null } || !FoodSolution(ent, out var food) ||
            ReadData(food.Comp.Solution) is not {} data)
            return;
        ApplyPreparationSprite(ent, profile, data.Methods);
    }

    private void ApplyPreparationSprite(EntityUid uid, CulinaryIngredientPrototype? profile, uint methods)
    {
        if (profile == null) return;
        var chopped = (methods & ChoppedFlag) != 0;
        var state = chopped ? profile.ChopSprite : (methods & PeeledFlag) != 0 ? profile.PeelSprite : null;
        if (state == null || TryComp<CulinarySpriteComponent>(uid, out var sprite) && sprite.State == state) return;

        SetCulinarySprite(uid, state);
        var name = chopped ? "culinary-name-chopped" : "culinary-name-peeled";
        _metadata.SetEntityName(uid, Loc.GetString(name, ("ingredient", MetaData(uid).EntityPrototype!.Name)));
    }

    private void SetCulinarySprite(EntityUid uid, string? state, bool overlay = false)
    {
        if (!TryComp<CulinarySpriteComponent>(uid, out var sprite))
        {
            if (state == null) return;
            sprite = EnsureComp<CulinarySpriteComponent>(uid);
        }
        if (sprite.State == state && sprite.Overlay == overlay) return;
        sprite.State = state;
        sprite.Overlay = overlay;
        Dirty(uid, sprite);
    }

    private static bool Prepared(Solution solution)
    {
        var data = solution.Contents.SelectMany(r => r.Reagent.Data?.OfType<CulinaryData>() ?? []).ToArray();
        const uint cold = (1u << (int) CulinaryMethod.Soak) | (1u << (int) CulinaryMethod.Marinate);
        return data.Length > 0 && data.All(d => d.Cooked || (d.Methods & cold) != 0);
    }

    /// <summary>Use a filled vessel to pour in; use an empty vessel to take a batch to another appliance.</summary>
    public bool TransferVessel(Entity<CulinaryStationComponent> ent, EntityUid uid, CulinaryVesselComponent vessel, EntityUid? user = null)
    {
        if (ent.Comp.Working || !FoodSolution(uid, out var contents) || !Batch(ent, out var batch)) return false;
        if (contents.Comp.Solution.Volume > 0)
        {
            var amount = FixedPoint2.Min(contents.Comp.Solution.Volume, FixedPoint2.New(ent.Comp.Capacity) - TotalVolume(ent));
            if (amount <= 0) { if (user != null) Notify(ent, user.Value, "culinary-full"); return false; }
            Stamp(uid, contents);
            ent.Comp.Composition.AddRange(vessel.Composition.Count > 0 ? vessel.Composition : [MetaData(uid).EntityName]);
            ent.Comp.Flavors.UnionWith(vessel.Flavors);
            var empty = TotalVolume(ent) <= 0;
            _solutions.AddSolution(batch, _solutions.SplitSolution(contents, amount));
            ent.Comp.Ready = ent.Comp.Ingredients.ContainedEntities.Count == 0 && Prepared(batch.Comp.Solution);
            if (empty) ent.Comp.FinishedMethod = vessel.FinishedMethod;
            if (contents.Comp.Solution.Volume <= 0)
            {
                vessel.Composition.Clear();
                vessel.Flavors.Clear();
                vessel.FinishedMethod = null;
            }
        }
        else
        {
            var amount = FixedPoint2.Min(TotalVolume(ent), contents.Comp.Solution.AvailableVolume);
            if (amount <= 0) { if (user != null) Notify(ent, user.Value, "culinary-empty"); return false; }
            CommitIngredients(ent, batch);
            vessel.Composition = new(ent.Comp.Composition); vessel.Flavors = new(ent.Comp.Flavors);
            vessel.FinishedMethod = ent.Comp.FinishedMethod;
            _solutions.AddSolution(contents, _solutions.SplitSolution(batch, amount));
            if (TryComp<FlavorProfileComponent>(uid, out var flavor)) flavor.Flavors.UnionWith(vessel.Flavors);
            if (batch.Comp.Solution.Volume <= 0)
            { MarkUnfinished(ent.Comp); ent.Comp.Composition.Clear(); ent.Comp.Flavors.Clear(); }
        }
        ent.Comp.Progress = 0;
        ent.Comp.Status = ent.Comp.Ready ? "culinary-status-ready" : "culinary-status-idle";
        Publish(ent);
        return true;
    }
}
