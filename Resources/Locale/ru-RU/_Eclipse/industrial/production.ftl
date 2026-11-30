
industrial-processor-paused = Производство приостановлено.
industrial-ui-process = Рецепт
industrial-ui-machine = СТАНОК
industrial-ui-pause = Приостановить
industrial-ui-resume = Продолжить
industrial-ui-automatic = Автоподбор по сырью
industrial-ui-automatic-help = Загрузите сырьё — станок подберёт подходящий рецепт.
industrial-ui-storage-ready = Хранилище готово
industrial-examine-storage = Занято ячеек: {$count}/{$max}
industrial-ui-slot-help = Нажмите ячейку, чтобы загрузить или забрать предмет.
industrial-ui-port-help = Для изменения портов держите промышленный ключ в руке.
industrial-ui-empty-slot = Пустой слот
industrial-ui-temperature = {$current} / {$required} K
industrial-ui-power = Нагрузка: {$watts} Вт
industrial-ui-progress = {$recipe} · {$percent}% · осталось {$seconds} с
industrial-ui-recipe-option = {$name} · {$seconds} с
industrial-ui-locked = [нужны уровень или исследование]
industrial-fabrication-upgrade-assembler = Модуль автоматического сборщика
ent-IndustrialAssembler = промышленный сборщик
    .desc = Автоматически собирает компоненты и изделия. Выберите рецепт и настройте порты производственной линии.
ent-BasicIndustrialAssembler = базовый промышленный сборщик
    .desc = Автоматически собирает компоненты и изделия из физических материалов.
ent-BoxIndustrialAssemblerKit = комплект базового сборщика
    .desc = Чертёж корпуса, материалы для каркаса и модуль базового сборщика.
ent-PerfectIndustrialAssembler = совершенный промышленный сборщик
    .desc = Быстрый промышленный сборщик с увеличенными буферами.
ent-MilitaryIndustrialAssembler = военный сборщик
    .desc = Собирает оружие и боеприпасы из готовых деталей. Для выбора рецептов нужен доступ в оружейную.
ent-PerfectMilitaryIndustrialAssembler = совершенный военный сборщик
    .desc = Выпускает вооружение по самым сложным рецептам. Для выбора рецептов нужен доступ в оружейную.
ent-IndustrialUpgradeModuleMilitaryAssembler = модуль военного сборщика
ent-IndustrialUpgradeModuleMilitaryAssemblerPerfect = модуль совершенного военного сборщика
ent-IndustrialAmmunitionComponents = комплект деталей для боеприпасов
    .desc = Готовые детали для производства боеприпасов на военном сборщике.
stack-industrial-ammunition-components = комплекты деталей для боеприпасов
ent-IndustrialWeaponComponents = комплект оружейных деталей
    .desc = Готовые детали для производства оружия на военном сборщике.
stack-industrial-weapon-components = комплекты оружейных деталей
ent-WeaponPistolMk58Unloaded = { ent-WeaponPistolMk58 }
    .desc = { ent-WeaponPistolMk58.desc }
    .suffix = Без патронов
ent-WeaponSubMachineGunWt550Unloaded = { ent-WeaponSubMachineGunWt550 }
    .desc = { ent-WeaponSubMachineGunWt550.desc }
    .suffix = Без патронов
ent-WeaponRifleLecterUnloaded = { ent-WeaponRifleLecter }
    .desc = { ent-WeaponRifleLecter.desc }
    .suffix = Без патронов
ent-WeaponShotgunEnforcerUnloaded = { ent-WeaponShotgunEnforcer }
    .desc = { ent-WeaponShotgunEnforcer.desc }
    .suffix = Без патронов
ent-IndustrialBuffer = промышленное хранилище ресурсов
    .desc = 32 ячейки для материалов и деталей. Загружайте вручную или подключите порты к предметным трубам.
ent-SheetCopper = медные листы
    .desc = Листы меди для электропроводки и промышленных компонентов.
stack-copper = медь
materials-copper = медь
materials-raw-copper = медная руда

industrial-fabrication-upgrade-buffer = Изготовить модуль хранилища ресурсов
industrial-fabrication-heat-buffer = Изготовить теплообменник
industrial-chassis-anchor-first = Сначала закрепите корпус на свободном месте.
industrial-upgrade-incompatible = Нужен модуль того же типа и более высокого уровня.

ent-IndustrialUpgradeModuleCrusherIndustrial = модуль дробилки II уровня

ent-IndustrialUpgradeModuleCrusherPerfect = модуль дробилки III уровня

ent-IndustrialUpgradeModuleThermalCentrifugeIndustrial = модуль термоцентрифуги II уровня

ent-IndustrialUpgradeModuleThermalCentrifugePerfect = модуль термоцентрифуги III уровня

ent-IndustrialUpgradeModuleSmelterIndustrial = модуль плавильни II уровня

ent-IndustrialUpgradeModuleSmelterPerfect = модуль плавильни III уровня

ent-IndustrialUpgradeModuleAssembler = модуль сборщика

ent-IndustrialUpgradeModuleAssemblerIndustrial = модуль сборщика II уровня

ent-IndustrialUpgradeModuleAssemblerPerfect = модуль сборщика III уровня

ent-IndustrialUpgradeModuleBuffer = модуль промышленного хранилища ресурсов

guide-entry-eclipse-industrial = Промышленное производство
guide-entry-eclipse-industrial-start = Быстрый старт
guide-entry-eclipse-industrial-lines = Порты и предметные линии
guide-entry-eclipse-industrial-power = Тепло и электропитание
guide-entry-eclipse-industrial-recipes = Рецепты инженерного цеха
guide-entry-eclipse-industrial-troubleshooting = Если линия остановилась

industrial-processor-unresearched = Требуется исследование или станок более высокого уровня.

industrial-ui-cycle-heat = Тепло на цикл: {$kilojoules} кДж
industrial-ui-production-tab = Производство
industrial-ui-connections-tab = Подключения
industrial-ui-input = Сырьё
industrial-ui-output = Продукция
industrial-ui-stored = Содержимое
industrial-ui-insert-slot = Загрузить предмет из активной руки
industrial-ui-idle = Ожидание процесса
industrial-ui-progress-short = {$percent}% · {$seconds} с
industrial-ui-recipe-input = На цикл: {$items}
industrial-ui-recipe-output = Результат: {$items}
industrial-ui-port-modes-help = Вход принимает сырьё из труб. Выход отправляет готовую продукцию в линию. Тепловой вход принимает тепло от теплообменника или теплопередающей трубы.
industrial-ui-catalogue = Рецепты
industrial-ui-search = Рецепт или материал…
industrial-ui-available-only = Только доступные
industrial-ui-no-recipes = Подходящих рецептов нет.
industrial-ui-no-available-recipes = Подходящих доступных рецептов нет. Снимите отметку «Только доступные», чтобы увидеть все рецепты.
industrial-ui-duration = Цикл: {$seconds} с
industrial-ui-duration-short = {$seconds} с
industrial-ui-unavailable-short = Н/Д
industrial-ui-reference = Памятка
industrial-ui-unavailable = Недоступен
industrial-ui-per-cycle = Есть / нужно
industrial-ui-expected-output = Выход на цикл
industrial-ui-port-key = Нужен пром. ключ
industrial-ui-port-off = Закрыт
industrial-ui-port-input = Вход
industrial-ui-port-output = Выход
industrial-ui-port-heat = Тепло
