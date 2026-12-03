# «Центр управления» (питание, память, вентиляторы) — план реализации

> **Для исполнителя:** работать по задачам сверху вниз. Шаги с чекбоксами. Тестов
> в проекте нет — проверка = сборка + `--selftest` + ручной сценарий, указанный в
> задаче. Git в проекте нет, коммитов нет: контрольная точка — успешная сборка.

**Цель:** добавить в SysMon окно «Центр управления» с вкладками «Вентиляторы»,
«Питание», «Память» и настраиваемую паузу мониторинга.

**Архитектура:** один exe и один процесс. `MainWindow` остаётся владельцем
`SensorService`, `IFanHost` и единственным писателем `config.json`. Новое окно
`ControlCenterWindow` получает живые объекты через конструктор. Работа с системой
вынесена в отдельные модули `PowerPlans` и `MemoryCleaner`; пауза — в
`MonitoringController`. Проверяемость обеспечивает CLI `--selftest` с отдельными
проверками `config`, `power`, `memory`.

**Стек:** C# 11, .NET 7 WPF (`net7.0-windows`), LibreHardwareMonitorLib 0.9.4,
System.Management 7.0.2, P/Invoke к `powrprof.dll`, `pdh.dll`, `ntdll.dll`,
`advapi32.dll`. Новых NuGet-зависимостей не добавлять.

**Спецификация:** `docs/2026-12-02-control-center-design.md`

## Глобальные ограничения

- Целевая платформа: `net7.0-windows`, WPF, `UseWPF`. Никаких новых пакетов.
- `SysMon.csproj` уже включает `app.manifest` с `requireAdministrator` — не менять.
- `config.json` пишется только через `ConfigStore.Save` (атомарно, с бэкапом).
  Прямых `File.WriteAllText` по конфигу нет.
- Все новые поля конфига обязаны переживать загрузку старых файлов: отсутствующее
  поле = значение по умолчанию, `SchemaVersion` поднимается до 2.
- Текст интерфейса — русский, как в существующих окнах.
- Стиль окон — тёмный, как `FanWindow`/`SettingsWindow`; новые кисти и цвета
  брать из их стилей, не изобретать свою палитру.
- Никаких модальных подтверждений на каждое действие.
- Сборка обязана давать 0 ошибок. Предупреждения существующего кода не трогать.

## Фокус проверки

Ниже — то, чего спецификация прямо не описывает, но что сломает программу у
пользователя. Для каждой строки в соответствующей задаче есть шаг проверки.

1. Схему питания удалили или переименовали вручную → список обновляется, «вернуть
   исходную» показывает строку с ошибкой, приложение не падает.
2. Очистка памяти запущена без нужных привилегий (не админ) → возвращается `false`
   с понятным текстом, цифры памяти продолжают показываться.
3. Пауза включена, когда активна кривая вентилятора → кривая продолжает работать;
   полная остановка честно пишет, что кривые стоят.
4. Конфиг версии 1 без новых секций → открывается, сохраняется как версия 2, строки
   и кривые не теряются.
5. Центр открыт повторно или закрыт во время «покрутить» → второго окна нет,
   таймер покрутки останавливается, вентилятор не остаётся на 100 %.

---

## Задача 1: конфиг версии 2 и каркас `--selftest`

**Файлы:**
- Изменить: `Config.cs` (классы `AppConfig`, `ConfigStore.Validate`)
- Создать: `SelfTest.cs`
- Изменить: `App.xaml.cs` (ветка `--selftest`)

**Интерфейсы:**
- Даёт: `AppConfig.Monitoring`, `AppConfig.Power`, `AppConfig.Center` с типами
  `MonitoringConfig`, `PowerConfig`, `CenterConfig`; `SelfTest.Run(string check)`
  возвращает `int` (0 — успех, 1 — провал).

- [ ] **Шаг 1: написать проверку `config` в `SelfTest.cs`**

```csharp
public static class SelfTest
{
    public static int Run(string check)
    {
        int code = check switch
        {
            "config" => Config(),
            _ => Unknown(check),
        };
        Console.WriteLine(code == 0 ? "PASS" : "FAIL");
        return code;
    }
}
```

Проверка `Config()` обязана:
1. собрать `AppConfig` с `Monitoring.Mode = "auto"`, `Power.MinState = 5`,
   `Center.Width = 900`, сохранить во временный файл через `ConfigStore.Save`,
   прочитать через `ConfigStore.LoadSafe` и сверить три значения;
2. прочитать строку-образец версии 1 (JSON без новых секций), вызвать
   `ConfigStore.Validate` через `LoadSafe` и убедиться, что `SchemaVersion >= 2`,
   `Monitoring.Mode == "auto"`, `WidgetWhilePaused == "freeze"`;
3. записать `Monitoring.Mode = "мусор"`, проверить, что после загрузки стало `auto`;
4. вернуть 0 только если все три пункта прошли.

- [ ] **Шаг 2: собрать и убедиться, что проверка не компилируется**

Run: `dotnet build .\SysMon.csproj -v:m`
Ожидается: ошибки `CS1061` про отсутствующие `Monitoring`/`Power`/`Center`.

- [ ] **Шаг 3: добавить секции конфига**

Точные типы и значения по умолчанию:

```csharp
public sealed class MonitoringConfig
{
    public string Mode { get; set; } = "auto";        // auto | always | manual
    public bool StopInTray { get; set; }              // полная остановка в трее
    public string WidgetWhilePaused { get; set; } = "freeze"; // freeze | hide
}

public sealed class PowerConfig
{
    public string OriginalSchemeGuid { get; set; }
    public int? OriginalMinState { get; set; }
    public int? OriginalMaxState { get; set; }
    public int? OriginalBoostMode { get; set; }
    public string GameSchemeGuid { get; set; }
    public int MinState { get; set; } = 5;
    public int MaxState { get; set; } = 100;
    public int BoostMode { get; set; } = 1;
    public bool RestoreOnExit { get; set; }
}

public sealed class CenterConfig
{
    public double Width { get; set; } = 900;
    public double Height { get; set; } = 700;
    public int LastTab { get; set; }
}
```

`AppConfig`: `SchemaVersion = 2`, свойства `Monitoring`, `Power`, `Center` с
инициализацией `new()`. В `Validate` добавить: `Mode` вне набора → `auto`;
`WidgetWhilePaused` вне набора → `freeze`; `MinState`/`MaxState` в 5…100 и
`MinState <= MaxState`; `BoostMode` в 0…4; `Width` в 600…1600, `Height` в 500…1200,
`LastTab` в 0…2.

- [ ] **Шаг 4: добавить `--selftest` в `App.OnStartup`**

По образцу `--dump`: `AttachConsole(-1)`, `int code = SelfTest.Run(аргумент после флага)`,
`Environment.Exit(code)`.

- [ ] **Шаг 5: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Run: `.\bin\Debug\net7.0-windows\SysMon.exe --selftest config` — печатает `PASS`,
код возврата 0 (`$LASTEXITCODE`).

- [ ] **Шаг 6: ручная проверка миграции**

Скопировать существующий `config.json` рядом с exe в `config.v1.json`, удалить
`config.json`, положить `config.v1.json` как `config.json`, запустить виджет.
Ожидается: виджет строится как раньше, в конфиге появились `Monitoring`, `Power`,
`Center`, `SchemaVersion` = 2, строки не изменились.

---

## Задача 2: `PowerPlans` — схемы питания

**Файлы:**
- Создать: `PowerPlans.cs`
- Изменить: `SelfTest.cs` (проверка `power`)

**Интерфейсы:**
- Даёт:
  - `public sealed record PowerScheme(Guid Guid, string Name, bool Active);`
  - `public sealed record PowerSettings(int MinState, int MaxState, int BoostMode);`
  - `public static IReadOnlyList<PowerScheme> PowerPlans.List();`
  - `public static Guid? PowerPlans.Active();`
  - `public static bool PowerPlans.SetActive(Guid guid);`
  - `public static bool PowerPlans.Duplicate(Guid source, out Guid created);`
  - `public static bool PowerPlans.Rename(Guid guid, string name);`
  - `public static bool PowerPlans.ReadSettings(Guid guid, out PowerSettings settings);`
  - `public static bool PowerPlans.WriteSettings(Guid guid, PowerSettings settings);`

- [ ] **Шаг 1: написать проверку `power`**

`SelfTest.Power()`: получить список, напечатать имена и активную; прочитать
настройки активной схемы; вернуть 0, если список не пуст и активная найдена.
Дополнительно: если `ReadSettings` не удалась — вернуть 1.

- [ ] **Шаг 2: собрать, убедиться, что `PowerPlans` не существует**

Run: `dotnet build .\SysMon.csproj -v:m` → ошибки про `PowerPlans`.

- [ ] **Шаг 3: реализовать `PowerPlans`**

P/Invoke: `PowerEnumerate`, `PowerGetActiveScheme`, `PowerSetActiveScheme`,
`PowerDuplicateScheme`, `PowerReadFriendlyName`, `PowerWriteFriendlyName`,
`PowerReadACValueIndex`, `PowerWriteACValueIndex`, `LocalFree` из `powrprof.dll`
и `kernel32.dll`. GUID: `GUID_PROCESSOR_THROTTLE_MINIMUM`
(`893dee8e-2bef-41e0-89c6-b55d0929964c`), `GUID_PROCESSOR_THROTTLE_MAXIMUM`
(`bc5038f7-23e0-4960-96da-33abaf5935ec`), `GUID_PROCESSOR_PERF_BOOST_MODE`
(`be337238-0d82-4146-a960-4f3749d470c7`), подгруппа
`GUID_PROCESSOR_SETTINGS_SUBGROUP` (`54533251-82be-4824-96c1-47b60b740d00`).
`PowerEnumerate` вызывать с `ACCESS_SCHEME`; при `ERROR_MORE_DATA` увеличивать
буфер и повторять. `PowerDuplicateScheme` — копия указанной схемы, имя задаётся
через `Rename`.

- [ ] **Шаг 4: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Run: `.\bin\Debug\net7.0-windows\SysMon.exe --selftest power` — `PASS`, в выводе
список схем совпадает с `powercfg /list`.

---

## Задача 3: `MemoryCleaner` — цифры и очистка

**Файлы:**
- Создать: `MemoryCleaner.cs`
- Изменить: `SelfTest.cs` (проверка `memory`)

**Интерфейсы:**
- Даёт:
  - `public sealed record MemoryStats(long TotalBytes, long AvailableBytes, long StandbyNormalBytes, long StandbyReserveBytes, long StandbyCoreBytes, long ModifiedBytes);`
  - `public enum MemoryCommand { EmptyWorkingSets = 2, FlushModifiedList = 3, PurgeStandbyList = 4 }`
  - `public static MemoryStats MemoryCleaner.Read();`
  - `public static bool MemoryCleaner.Run(MemoryCommand command, out string error);`

- [ ] **Шаг 1: написать проверку `memory`**

`SelfTest.Memory()`: прочитать статистику, напечатать МБ; вызвать
`Run(PurgeStandbyList)`, снова прочитать; вернуть 0, если `TotalBytes > 0` и
`Run` вернула `true` либо `false` с непустым `error` (не админ — допустимо).
Проверка не должна требовать, чтобы standby непременно упал: на свежей системе
он может быть мал.

- [ ] **Шаг 2: собрать, убедиться, что `MemoryCleaner` не существует**

Run: `dotnet build .\SysMon.csproj -v:m` → ошибки про `MemoryCleaner`.

- [ ] **Шаг 3: реализовать `MemoryCleaner`**

- `Read()`: `GlobalMemoryStatusEx` для всего/свободно; PDH через
  `PdhOpenQuery`/`PdhAddEnglishCounter`/`PdhCollectQueryData`/
  `PdhGetFormattedCounterValue` (одиночный счётчик, не массив) по путям
  `\Memory\Standby Cache Normal Priority Bytes`, `\Memory\Standby Cache Reserve Bytes`,
  `\Memory\Standby Cache Core Bytes`, `\Memory\Modified Page List Bytes`.
  Образец работы с PDH — `DiskPerformance.cs`; запрос создавать один раз,
  сбрасывать при ошибке.
- `Run()`: включить в текущем токене `SeProfileSingleProcessPrivilege` и
  `SeIncreaseQuotaPrivilege` (`OpenProcessToken` + `AdjustTokenPrivileges`),
  затем `NtSetSystemInformation(SystemMemoryListInformation = 80, ...)` с
  `ULONG`-командой. Ненулевой NTSTATUS → `error` с расшифровкой
  (`STATUS_PRIVILEGE_NOT_HELD` и т.п.), вернуть `false`.

- [ ] **Шаг 4: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Run: `.\bin\Debug\net7.0-windows\SysMon.exe --selftest memory` — `PASS`, цифры
похожи на диспетчер задач. Запустить без админа — `PASS` с текстом ошибки, без
падения.

---

## Задача 4: окно «Центр управления» и точки входа

**Файлы:**
- Создать: `ControlCenterWindow.xaml`, `ControlCenterWindow.xaml.cs`
- Изменить: `MainWindow.xaml.cs` (кнопка «Ц», пункт трея, `--center` через `App`)
- Изменить: `App.xaml.cs` (ветка `--center`)

**Интерфейсы:**
- Даёт: `public ControlCenterWindow(AppConfig cfg, IFanHost host, Action requestSave)`;
  свойство `public int SelectedTab { get; set; }`.
- Использует: `AppConfig.Center` из задачи 1.

- [ ] **Шаг 1: создать окно-каркас**

`Window` с тёмным фоном, `WindowStartupLocation=CenterScreen`, размеры из
`cfg.Center.Width/Height` (кламп 600…1600 × 500…1200), `TabControl` с тремя
вкладками-заглушками: «Вентиляторы», «Питание», «Память». При закрытии сохранять
`Width`, `Height`, `SelectedTab` в `cfg.Center` и вызывать `requestSave()`.
Окно немодальное, один экземпляр: `MainWindow` хранит ссылку и при повторном
открытии активирует существующее.

- [ ] **Шаг 2: добавить точки входа**

- В шапке виджета — кнопка «Ц» (`HeaderButton`) рядом с шестерёнкой.
- В меню трея — пункт «Центр управления…».
- `--center`: создать `MainWindow`, вызвать `Show()` и сразу `Hide()` (так
  отрабатывает инициализация датчиков и трея), затем открыть
  `ControlCenterWindow`. При закрытии Центра — `Shutdown()`.

- [ ] **Шаг 3: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Run: `.\bin\Debug\net7.0-windows\SysMon.exe --center` — открывается Центр без
виджета; вкладки переключаются; закрытие завершает процесс.
В обычном запуске: «Ц» и пункт трея открывают то же окно, повторное нажатие не
создаёт второе окно; размер и вкладка запоминаются после перезапуска.

---

## Задача 5: перенос вентиляторов в `FanView`

**Файлы:**
- Создать: `FanView.xaml`, `FanView.xaml.cs` (содержимое из `FanWindow`)
- Изменить: `FanWindow.xaml`, `FanWindow.xaml.cs` (тонкая обёртка)
- Изменить: `ControlCenterWindow.xaml(.cs)` (вкладка «Вентиляторы»)

**Интерфейсы:**
- Даёт: `public partial class FanView : UserControl` с конструктором
  `public FanView(AppConfig cfg, IFanHost host, string focusId = null)`.
- `FanWindow` сохраняет публичный конструктор
  `public FanWindow(AppConfig cfg, IFanHost host, string focusId = null)` и
  внутри размещает `FanView`.

- [ ] **Шаг 1: вынести разметку и код**

Содержимое `FanWindow.xaml` (корневой `Grid`, стили, `ListBox`, редактор кривой)
перенести в `FanView.xaml` как `UserControl`; код `FanWindow.xaml.cs` — в
`FanView.xaml.cs` без изменения логики. Всё, что относилось к `Window`
(`Title`, `WindowStartupLocation`, размеры, `Owner`), остаётся в `FanWindow`.

- [ ] **Шаг 2: сделать `FanWindow` обёрткой**

`FanWindow.xaml` = `Window` с `<local:FanView x:Name="View"/>`; конструктор
передаёт аргументы в `View`. `--curve` продолжает работать как раньше
(`host = null`).

- [ ] **Шаг 3: встроить в Центр**

Вкладка «Вентиляторы» создаёт `FanView(cfg, host)` и кладёт в содержимое. Кнопка
«Профили…» открывает существующий `ProfilesWindow` с `Owner` = окно Центра.

- [ ] **Шаг 4: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Ручной сценарий: открыть Центр → «Вентиляторы»; переименовать канал, нажать
«Покрутить 100 %» (8 с, возврат прежнего режима), задать ручной процент, собрать
кривую с предпросмотром, открыть профили. Всё работает как в старом окне.
Отдельно: `--curve` открывает окно, вентиляторы не крутит, кривая редактируется.
Закрыть Центр во время «покрутить» — таймер останавливается, вентилятор не
остаётся на 100 %.

---

## Задача 6: вкладка «Питание»

**Файлы:**
- Изменить: `ControlCenterWindow.xaml(.cs)`
- Использует: `PowerPlans` из задачи 2, `PowerConfig` из задачи 1.

**Интерфейсы:**
- Использует: `PowerPlans.List()`, `Active()`, `SetActive()`, `Duplicate()`,
  `Rename()`, `ReadSettings()`, `WriteSettings()`.

- [ ] **Шаг 1: собрать разметку вкладки**

Список схем (`ListBox`), метка активной, поля «мин. состояние», «макс.
состояние», выпадающий список boost (0 — выкл., 1 — вкл., 2 — агрессивный,
3 — эффективный), кнопки «Применить», «Создать копию Игровая», «Вернуть
исходную». Строка «исходная схема: <имя>, сохранена <дата>» — дату хранить в
`Power.OriginalSchemeGuid` нельзя, поэтому выводить только имя; дату не показывать.

- [ ] **Шаг 2: реализовать действия**

- «Применить»: если `OriginalSchemeGuid` пуст — записать GUID выбранной схемы и
  её текущие `MinState/MaxState/BoostMode` в `Power.Original*`; записать
  `Power.MinState/MaxState/BoostMode` в схему и активировать её.
- «Создать копию Игровая»: если `Power.GameSchemeGuid` существует в списке —
  выбрать её; иначе `Duplicate(выбранная)` → `Rename(..., "Игровая (SysMon)")`,
  сохранить GUID, выбрать, применить текущие значения.
- «Вернуть исходную»: если GUID сохранён и найден — активировать и записать
  `Original*` значения; иначе показать строку «исходная схема не найдена»,
  не падать.

- [ ] **Шаг 3: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Ручной сценарий: применить «Игровую» → `powercfg /getactivescheme` показывает её;
изменить мин./макс. и boost → `powercfg /query` отражает значения; «Вернуть
исходную» → активная схема прежняя и её параметры восстановлены.
Удалить копию через `powercfg /delete` и нажать «Вернуть исходную» — строка с
ошибкой, приложение живо.

---

## Задача 7: вкладка «Память»

**Файлы:**
- Изменить: `ControlCenterWindow.xaml(.cs)`
- Использует: `MemoryCleaner` из задачи 3.

**Интерфейсы:**
- Использует: `MemoryCleaner.Read()`, `MemoryCleaner.Run(...)`,
  `MemoryStats`, `MemoryCommand`.

- [ ] **Шаг 1: собрать разметку**

Пять строк цифр (всего, свободно, standby нормальный/резерв/ядро, изменённые
страницы) в МБ; кнопки «Очистить standby», «Сбросить изменённые страницы»;
галочка «обрезать рабочие наборы (агрессивно)» с мелким текстом «после этого
приложения могут подгружаться с диска»; строка результата «было N МБ → стало M МБ».
Обновление цифр — раз в 2 секунды, только когда вкладка видима.

- [ ] **Шаг 2: реализовать действия**

Каждая кнопка: снять `Read()` до, вызвать `Run(...)`, снять после, показать
разницу. При `false` — показать `error` в строке результата, цифры не трогать.

- [ ] **Шаг 3: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Ручной сценарий: цифры совпадают с диспетчером задач (±5 %); «Очистить standby»
уменьшает standby и увеличивает свободную память; на неадминском запуске
появляется текст ошибки, приложение работает.

---

## Задача 8: пауза мониторинга и настройки

**Файлы:**
- Создать: `MonitoringController.cs`
- Изменить: `SensorService.cs` (`SetPaused`, `Shutdown`, `Restart`)
- Изменить: `MainWindow.xaml.cs` (пауза, таймер кривых, индикатор, скрытие)
- Изменить: `ControlCenterWindow.xaml(.cs)` (события открытия/закрытия, кнопка
  «Остановить мониторинг»)
- Изменить: `SettingsWindow.xaml(.cs)` (секция «Мониторинг»)

**Интерфейсы:**
- Даёт:
  - `public enum MonitoringMode { Auto, Always, Manual }`
  - `public enum PauseLevel { None, Soft, Stopped }`
  - `public sealed class MonitoringController`
    - `public MonitoringController(AppConfig cfg, SensorService sensors, Action<PauseLevel> onChanged)`
    - `public PauseLevel Level { get; }`
    - `public void EnterCenter()`
    - `public void LeaveCenter()`
    - `public bool StopNow(out string error)`
    - `public bool StartNow(out string error)`
- `SensorService`: `public void SetPaused(bool paused)`,
  `public bool Shutdown()`. Перезапуск делает `MainWindow`: старый экземпляр
  `Shutdown()`, затем `new SensorService()` + `Start()`.

- [ ] **Шаг 1: добавить в `SensorService` паузу и остановку**

`SetPaused(true)` — цикл пропускает `Accept`/`Collect`, спит 500 мс, значения
остаются последними. `Shutdown()` — остановить поток, закрыть `Computer`,
`ResetAllControls()`; вернуть `true`, если драйвер закрыт.

- [ ] **Шаг 2: реализовать `MonitoringController`**

`EnterCenter()`: при `Mode=Auto` — `Soft`; при `Always`/`Manual` — без изменений.
`Soft` = `SetPaused(true)` + остановка UI-таймера виджета + запуск таймера кривых
2 с. `LeaveCenter()` — обратно `None` (если не было ручной остановки).
`StopNow()` = `Shutdown()` + `Stopped`; `StartNow()` = новый `SensorService` +
`Start()` + `None`. Событие `onChanged` вызывает `MainWindow` для индикатора.

- [ ] **Шаг 3: подключить в виджете**

- Таймер кривых 2 с вызывает только `ApplyManualPercents` и `ApplyCurves`.
- При `Soft`/`Stopped` UI-таймер не тикает; в шапке строка «⏸ пауза».
- `WidgetWhilePaused=hide` → `Hide()` при входе в паузу; `ShowWidget()` при
  `LeaveCenter()`. `freeze` → виджет остаётся, значения заморожены.
  Скрытие по паузе не считается уходом в трей и не запускает `StopInTray`.
- `StopInTray` — при `HideToTray()` и отсутствии активных кривых вызывать
  `StopNow()`; при `ShowWidget()` — `StartNow()`.
- Ручная остановка виджет не скрывает.

- [ ] **Шаг 4: настройки**

В `SettingsWindow` добавить секцию «Мониторинг»: выпадающий список режима
(`auto`/`always`/`manual`), галочка «останавливать в трее», выпадающий список
поведения виджета (`freeze`/`hide`). Значения пишутся в `Monitoring`.

- [ ] **Шаг 5: проверить**

Run: `dotnet build .\SysMon.csproj -v:m` — 0 ошибок.
Ручной сценарий:
1. `auto` + `freeze`: открыть Центр → цифры в виджете стоят, есть «⏸ пауза»;
   закрыть Центр → обновление вернулось.
2. Включить кривую на канал, открыть Центр → обороты продолжают меняться по
   температуре (проверить по RPM).
3. `hide`: открыть Центр → виджет скрыт; закрыть → показан на прежнем месте.
4. «Остановить мониторинг» → драйвер выгружен (память процесса упала), вентиляторы
   под BIOS; «Запустить» → данные вернулись за 1–3 с.
5. `manual`: при старте мониторинг работает, авто-паузы нет.

---

## Задача 9: документация и сборка

**Файлы:**
- Изменить: `README.md` (секции «Центр управления», поля `Monitoring`, `Power`,
  `Center`, `--selftest`, `--center`)
- Изменить: `HANDOFF.md` (что сделано, как проверять)
- Изменить: `C:\Users\В2 софт\Documents\SysMon-release\README.txt` (кратко для
  пользователя)
- Собрать: `C:\Users\В2 софт\Documents\SysMon-release\SysMon.exe`

- [ ] **Шаг 1: обновить документацию**

Описать вкладки, режимы паузы, поля конфига, что делает «вернуть исходную», что
память чистится только вручную, что `--center`/`--selftest` — диагностические.

- [ ] **Шаг 2: собрать релиз**

Удалить `dist-single`, закрыть запущенный `SysMon.exe` (через `taskkill` от
администратора), выполнить `dotnet publish .\SysMon.csproj -c Release -r win-x64
--self-contained true -o dist-single`, скопировать `dist-single\SysMon.exe` в
`SysMon-release`.

- [ ] **Шаг 3: финальная проверка**

Запустить релизный exe: виджет строится, Центр открывается, три вкладки работают,
старый конфиг читается. Проверить `--selftest config`, `--selftest power`,
`--selftest memory` на релизной сборке.
