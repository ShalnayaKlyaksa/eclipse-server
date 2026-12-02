#nullable enable annotations

using Content.Client._Eclipse.Cooking;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.Cooking;
using Content.Server.Power.Components;
using Content.Shared._Eclipse.Cooking;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Nutrition.EntitySystems;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Eclipse.Cooking;

public sealed class CulinaryOvenRecipeTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public Task RoastRootVegetables()
        => BakeRecipe(["FoodPotato", "FoodCarrot", "EclipseFoodParsnip", "FoodGarlic"]);

    [Test]
    public Task BakeEggplantWithTomatoesAndCheese()
        => BakeRecipe(["FoodEggplant"], ["FoodTomato", "FoodCheeseSlice"]);

    [Test]
    public Task RoastChickenWithSweetPotatoAndParsnip()
        => BakeRecipe(["EclipseFoodSweetPotato", "EclipseFoodParsnip", "FoodGarlic"], ["FoodMeatChicken"]);

    private async Task BakeRecipe(string[] firstBatch, string[]? secondBatch = null)
    {
        var map = await Pair.CreateTestMap();
        EntityUid cook = default, oven = default, tray = default, knife = default;
        NetEntity ovenNet = default;
        var firstVolume = FixedPoint2.Zero;
        var rawProtein = FixedPoint2.Zero;

        await Server.WaitAssertion(() =>
        {
            cook = Spawn("MobHuman");
            // The one-tile test map has no breathable atmosphere.
            SEntMan.System<SharedGodmodeSystem>().EnableGodmode(cook);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, cook);
            oven = Spawn("EclipseCulinaryOven");
            ovenNet = SEntMan.GetNetEntity(oven);
            SEntMan.GetComponent<ApcPowerReceiverComponent>(oven).NeedsPower = false;
            tray = Spawn("EclipseCulinaryBakingTray");
            knife = Spawn("KitchenKnife");
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(cook, knife), Is.True);
        });

        await AddIngredients(firstBatch);
        await Server.WaitAssertion(() =>
        {
            var oil = Spawn("ReagentContainerOliveoil");
            Assert.That(SEntMan.System<OpenableSystem>().TryOpen(oil, user: cook), Is.True);
            Use(oil, tray);
            var trayComponent = SEntMan.GetComponent<CulinaryStationComponent>(tray);
            Assert.That(SEntMan.System<CulinarySystem>().Start((tray, trayComponent)), Is.False,
                "A loaded tray on the counter cannot bake by itself.");
            Use(tray, oven);
            Assert.That(SEntMan.GetComponent<CulinaryStationComponent>(oven).Burner?.ContainedEntity, Is.EqualTo(tray));
            Assert.That(SEntMan.System<SharedUserInterfaceSystem>().TryOpenUi(oven, CulinaryUiKey.Key, cook), Is.True);
        });
        await Pair.RunTicksSync(10);
        await Bake();

        if (secondBatch != null)
        {
            await ClientAction(CulinaryAction.RemoveCookware);
            await Pair.RunTicksSync(10);
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.GetComponent<CulinaryStationComponent>(oven).Burner?.ContainedEntity, Is.Null);
                Assert.That(SEntMan.GetComponent<CulinarySpriteComponent>(oven).State, Is.EqualTo("oven-idle"));
                firstVolume = TrayFood().Volume;
            });
            await AddIngredients(secondBatch);
            await Server.WaitAssertion(() => Use(tray, oven));
            await Pair.RunTicksSync(10);
            await Bake();
        }

        await Server.WaitAssertion(() =>
        {
            var food = TrayFood();
            Assert.That(food.GetTotalPrototypeQuantity("OilOlive"), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(food.Volume, Is.GreaterThan(firstVolume));
            Assert.That(food.GetTotalPrototypeQuantity("UncookedAnimalProteins"), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(food.GetTotalPrototypeQuantity("Protein"), Is.GreaterThanOrEqualTo(rawProtein));

            var hands = SEntMan.System<SharedHandsSystem>();
            Assert.That(hands.TryDrop(cook, knife), Is.True);
            var bowl = Spawn("FoodBowlBig");
            Assert.That(hands.TryPickupAnyHand(cook, bowl), Is.True);
            Assert.That(hands.GetActiveItem(cook), Is.EqualTo(bowl));
        });
        await ClientAction(CulinaryAction.Serve);
        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            var serving = SEntMan.System<SharedHandsSystem>().GetActiveItem(cook);
            Assert.That(serving, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(serving!.Value).EntityPrototype?.ID, Is.EqualTo("EclipseCulinaryBake"));
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(serving.Value, "food", out var food), Is.True);
            var portion = food!.Value.Comp.Solution;
            Assert.That(portion.GetTotalPrototypeQuantity("OilOlive"), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(CulinarySystem.ReadData(portion)?.Cooked, Is.True);
        });

        async Task AddIngredients(string[] ingredients)
        {
            foreach (var id in ingredients)
            {
                EntityUid vegetable = default;
                await Server.WaitAssertion(() =>
                {
                    var ingredient = Spawn(id);
                    if (id is "FoodCheeseSlice" or "FoodMeatChicken")
                    {
                        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
                        Assert.That(solutions.TryGetSolution(ingredient, "food", out var food), Is.True);
                        var raw = food!.Value.Comp.Solution;
                        if (id == "FoodMeatChicken")
                        {
                            rawProtein = raw.GetTotalPrototypeQuantity("UncookedAnimalProteins");
                            Assert.That(rawProtein, Is.GreaterThan(FixedPoint2.Zero));
                        }
                        Use(ingredient, tray);
                        return;
                    }
                    vegetable = ingredient;
                    Use(knife, vegetable);
                });
                if (vegetable == default) continue;
                await Pair.RunSeconds(CulinaryMath.Seconds(CulinaryMethod.Chop) + 2);
                await Server.WaitAssertion(() =>
                {
                    Assert.That(SEntMan.HasComponent<CulinarySpriteComponent>(vegetable), Is.True, id);
                    Assert.That(SEntMan.GetComponent<CulinarySpriteComponent>(vegetable).State, Does.EndWith("-chopped"));
                    Use(vegetable, tray);
                });
            }
        }

        async Task Bake()
        {
            await ClientAction(CulinaryAction.Start);
            await Pair.RunTicksSync(10);
            await Client.WaitAssertion(() =>
            {
                var sprites = CEntMan.System<SpriteSystem>();
                Assert.That(sprites.LayerGetRsiState(CEntMan.GetEntity(ovenNet), 0).ToString(), Is.EqualTo("oven-heating"));
            });
            await Pair.RunSeconds(CulinaryMath.Seconds(CulinaryMethod.Bake) + 3);
            await Server.WaitAssertion(() =>
            {
                var ui = SEntMan.System<SharedUserInterfaceSystem>();
                Assert.That(ui.TryGetUiState<CulinaryState>(oven, CulinaryUiKey.Key, out var state), Is.True);
                Assert.That(state!.Ready, Is.True, $"{state.Status}, progress {state.Progress:P0}, power {state.Powered}");
                Assert.That(state.History, Does.Contain(nameof(CulinaryMethod.Bake)));
                Assert.That(SEntMan.GetComponent<CulinarySpriteComponent>(oven).State, Is.EqualTo("oven-loaded"));
            });
        }

        Task ClientAction(CulinaryAction action) => Client.WaitAssertion(() =>
        {
            var ui = CEntMan.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetOpenUi<CulinaryBoundUserInterface>(CEntMan.GetEntity(ovenNet), CulinaryUiKey.Key, out var bui), Is.True);
            bui!.SendMessage(new CulinaryActionMessage(action));
        });

        Solution TrayFood()
        {
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(tray, "food", out var food), Is.True);
            return food!.Value.Comp.Solution;
        }

        EntityUid Spawn(string prototype) => SEntMan.SpawnEntity(prototype, map.MapCoords);

        void Use(EntityUid used, EntityUid target)
        {
            var interaction = new InteractUsingEvent(cook, used, target, SEntMan.GetComponent<TransformComponent>(target).Coordinates);
            SEntMan.EventBus.RaiseLocalEvent(target, interaction);
            Assert.That(interaction.Handled, Is.True);
        }
    }
}
