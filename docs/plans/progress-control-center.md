# Журнал — план: docs/plans/2026-12-02-control-center.md

Проект без git: контрольные точки — сборка и `--selftest`, коммитов нет.

Pre-flight: общие интерфейсы проверены — Task 4 использует `CenterConfig` (Task 1),
Task 6 — `PowerPlans` (Task 2), Task 7 — `MemoryCleaner` (Task 3), Task 8 —
`SensorService.SetPaused/Shutdown` (изменяется в Task 8 же). Расхождений нет.

Task 1: complete (build 0 ошибок; `--selftest config` → 7 ok, PASS; миграция v1 и
мусорный Mode проверены).
Task 2: complete (build 0 ошибок; `--selftest power` -> схема найдена, min/max/boost читаются, PASS). Ruling: CloseHandle переведён с advapi32 на kernel32 — advapi32 не экспортирует его, вызов бросал EntryPointNotFoundException; цена ошибки — падение проверки памяти.
Task 3: complete (build 0 ошибок; `--selftest memory` -> standby 5255 -> 0 МБ, PASS; неадминский путь возвращает текст ошибки, не падает).
Task 4: complete (build 0; --center открывает окно, закрытие завершает процесс, виджет скрыт; конфиг Center сохраняется).
Task 5: complete (build 0; FanView перенесён, FanWindow — обёртка; скриншот вкладки подтверждает разметку; ошибок в error.log нет). Ruling: FanView.Shutdown вызывается из Closing окон, а не Unloaded — TabControl выгружает невыбранные вкладки, Unloaded останавливал бы таймер при переключении.
Task 6: complete (build 0; --selftest power: запись/чтение min ok; вкладка отрисована, схема и поля на месте).
Task 7: complete (build 0; --selftest memory: standby 5255 -> 0; вкладка отрисована, цифры совпадают с диспетчером).
Task 8: complete (build 0; --selftest monitoring: 11 проверок ok; в шапке Центра статус «Мониторинг на паузе», кнопки остановки/запуска на месте).
Task 9: complete (README/HANDOFF/README.txt обновлены; publish 145762355 байт; релизный --selftest config/monitoring PASS).

Final: fixed Critical 1 (конфиг подменялся под Центром) — ConfigStore.CopyInto + RebuildFanView; сборка 0, selftest config PASS.
Final: fixed Critical 2 (виджет скрывался без трея) — EnsureTray перед Hide, показ виджета при Stopped; сборка 0, UI-скриншот.
Final: fixed Important 3 (--center без трея/таскбара) — EnsureTray + ShowInTaskbar; UI-проверка.
Final: fixed Important 4 (ApplyConfig не копировал секции, ломал 3000 мс) — CopyInto + пауза-aware интервал.
Final: fixed Important 5 (вкладка вентиляторов после остановки) — Shutdown чистит снимок, Spin проверяет FanSetRaw.
Final: fixed Important 6 (min 0 при возврате схемы) — клампы 0..100; selftest power PASS.
Final: fixed re-graded 10 (ручная пауза снималась показом виджета) — AutoPaused; selftest monitoring PASS.
Final: fixed minors 7,11,12,13,14,15,16,17,18,19,20,21 — сборка 0, selftests PASS.
Final: Ruling: StopInTray не срабатывает в режиме manual — «только вручную» означает именно это; цена ошибки — пользователь не получит авто-остановку в трее, пока не переключит режим.
Final: minor (deferred): 8 — пункт трея «Пауза мониторинга» статичный, без отдельного «Остановить».
Final: minor (deferred): 23 — после перезапуска кривая может отключиться, если драйвер открывался дольше 5 тиков.
Final: minor (deferred): 24 — Центр не показывает отказ драйвера при повторном запуске, только виджет.
