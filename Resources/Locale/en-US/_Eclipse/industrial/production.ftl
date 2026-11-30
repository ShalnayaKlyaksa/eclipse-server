
industrial-processor-paused = Production paused.
industrial-ui-process = Recipe
industrial-ui-machine = MACHINE
industrial-ui-pause = Pause
industrial-ui-resume = Resume
industrial-ui-automatic = Match loaded materials
industrial-ui-automatic-help = Load raw materials to select a matching recipe automatically.
industrial-ui-storage-ready = Storage ready
industrial-examine-storage = Storage slots used: {$count}/{$max}
industrial-ui-slot-help = Click a slot to load or retrieve an item.
industrial-ui-port-help = Hold an industrial port wrench to change the connections.
industrial-ui-empty-slot = Empty slot
industrial-ui-temperature = {$current} / {$required} K
industrial-ui-power = Load: {$watts} W
industrial-ui-progress = {$recipe} · {$percent}% · {$seconds} s remaining
industrial-ui-recipe-option = {$name} · {$seconds} s
industrial-ui-locked = [tier or research required]
industrial-fabrication-upgrade-assembler = Automatic assembler module
ent-IndustrialAssembler = industrial assembler
    .desc = Automatically assembles components and products. Select a recipe and configure the production line ports.
ent-BasicIndustrialAssembler = basic industrial assembler
    .desc = Automatically assembles components and products from physical materials.
ent-PerfectIndustrialAssembler = perfect industrial assembler
    .desc = A fast industrial assembler with enlarged buffers.
ent-MilitaryIndustrialAssembler = military assembler
    .desc = Assembles weapons and ammunition from prefabricated components. Recipe controls require armory access.
ent-PerfectMilitaryIndustrialAssembler = perfect military assembler
    .desc = Handles advanced armament recipes. Recipe controls require armory access.
ent-IndustrialUpgradeModuleMilitaryAssembler = military assembler module
ent-IndustrialUpgradeModuleMilitaryAssemblerPerfect = perfect military assembler module
ent-IndustrialAmmunitionComponents = ammunition component kit
    .desc = Prefabricated parts for the military assembler's ammunition recipes.
stack-industrial-ammunition-components = ammunition component kits
ent-IndustrialWeaponComponents = armament component kit
    .desc = Prefabricated parts for the military assembler's weapon recipes.
stack-industrial-weapon-components = armament component kits
ent-IndustrialBuffer = industrial resource storage
    .desc = A 32-slot store for materials and parts. Load it by hand or connect its ports to an item pipe line.
ent-SheetCopper = copper sheets
    .desc = Copper sheets for wiring and industrial components.
stack-copper = copper
materials-copper = copper
materials-raw-copper = copper ore

industrial-fabrication-upgrade-buffer = Fabricate resource storage module
industrial-fabrication-heat-buffer = Fabricate heat exchanger
industrial-chassis-anchor-first = Anchor the chassis in a clear location first.
industrial-upgrade-incompatible = Use a higher-tier module for the same machine type.

ent-IndustrialUpgradeModuleCrusherIndustrial = industrial crusher module

ent-IndustrialUpgradeModuleCrusherPerfect = perfect crusher module

ent-IndustrialUpgradeModuleThermalCentrifugeIndustrial = industrial thermalcentrifuge module

ent-IndustrialUpgradeModuleThermalCentrifugePerfect = perfect thermalcentrifuge module

ent-IndustrialUpgradeModuleSmelterIndustrial = industrial smelter module

ent-IndustrialUpgradeModuleSmelterPerfect = perfect smelter module

ent-IndustrialUpgradeModuleAssembler = basic assembler module

ent-IndustrialUpgradeModuleAssemblerIndustrial = industrial assembler module

ent-IndustrialUpgradeModuleAssemblerPerfect = perfect assembler module

ent-IndustrialUpgradeModuleBuffer = industrial resource storage module

guide-entry-eclipse-industrial = Industrial production
guide-entry-eclipse-industrial-start = Quick start
guide-entry-eclipse-industrial-lines = Ports and item lines
guide-entry-eclipse-industrial-power = Heat and electricity
guide-entry-eclipse-industrial-recipes = Engineering Workshop Recipes
guide-entry-eclipse-industrial-troubleshooting = Troubleshooting

industrial-processor-unresearched = Research or a higher machine tier is required.

industrial-ui-cycle-heat = Heat per cycle: {$kilojoules} kJ
industrial-ui-production-tab = Production
industrial-ui-connections-tab = Connections
industrial-ui-input = Raw materials
industrial-ui-output = Products
industrial-ui-stored = Contents
industrial-ui-insert-slot = Load an item from your active hand
industrial-ui-idle = Waiting for a process
industrial-ui-progress-short = {$percent}% · {$seconds} s
industrial-ui-recipe-input = Per cycle: {$items}
industrial-ui-recipe-output = Produces: {$items}
industrial-ui-port-modes-help = Inputs receive raw materials from pipes. Outputs send products down the line. A heat input receives heat from a heat exchanger or a heat pipe.
industrial-ui-catalogue = Recipes
industrial-ui-search = Recipe or material…
industrial-ui-available-only = Available only
industrial-ui-no-recipes = No matching recipes.
industrial-ui-no-available-recipes = No matching available recipes. Uncheck “Available only” to see all recipes.
industrial-ui-duration = Cycle: {$seconds} s
industrial-ui-duration-short = {$seconds} s
industrial-ui-unavailable-short = N/A
industrial-ui-reference = Reference
industrial-ui-unavailable = Unavailable
industrial-ui-per-cycle = Available / needed
industrial-ui-expected-output = Output per cycle
industrial-ui-port-key = Port wrench required
industrial-ui-port-off = Closed
industrial-ui-port-input = Input
industrial-ui-port-output = Output
industrial-ui-port-heat = Heat
