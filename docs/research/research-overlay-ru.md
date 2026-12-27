# Overlay-окно для Windows 10/11 на C# — исследование

**TL;DR.** Для 5–20 строк при 10–30 обновлениях/с не нужны ни DirectComposition, ни WPF. Самый дешёвый по памяти и достаточно быстрый вариант — сырой Win32 + `WS_EX_LAYERED` + `UpdateLayeredWindow` + GDI/DirectWrite в DIB. Замерено на этой машине (.NET 10.0.7, Release): **7.0 МБ private / 24.8 МБ WS, 0.00 % CPU в покое, 0.31 мс на полную перерисовку кадра** (окно 320×260, 20 строк; при реальных 30 к/с это ≈0.9 % одного ядра). Один `D3D11CreateDevice` стоит **+49.4 МБ private** — GPU-путь в 7 раз дороже по памяти. Всё, что помечено «не подтверждено», я проверить не смог.

## Замеры (эта машина, .NET 10.0.7, Release, 6–10 с после старта)

| Сценарий | Working Set | Private | CPU |
|---|---|---|---|
| пустая консоль .NET 10 | 17.9 МБ | 4.7 МБ | 0 |
| WinForms + `NotifyIcon` | 30.5 МБ | 6.7 МБ | 0 |
| WPF, `AllowsTransparency=true` | 91.7 МБ | 58.7 МБ | 0 (старт 453 мс, 15 потоков) |
| GDI layered 320×260, 20 строк, простой | 24.5 МБ | 6.8 МБ | **0.00 %** |
| то же, полная перерисовка каждые 33 мс | 24.8 МБ | 7.0 МБ | **0.44 %** (0.31 мс/кадр, факт. 21 к/с) |
| + `D3D11CreateDevice` (HARDWARE, FL 11_0) | 54.1 МБ | 55.4 МБ | — |

Код замеров сохранён в [`.research/mem/`](../../.research/mem/) (console/winforms/wpf/d3d/gdi). Private bytes для D3D включают аллокации драйвера — цифра зависит от GPU/драйвера, но порядок величины показателен.

## 1. Click-through + no-activate + topmost

Минимально необходимый набор: `WS_EX_LAYERED` (альфа) + `WS_EX_TRANSPARENT` (клики сквозь) + `WS_EX_NOACTIVATE` (не забирает фокус) + `WS_EX_TOOLWINDOW` (нет в панели задач и Alt+Tab) + topmost.

```csharp
const int WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020,
          WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                cls, "overlay", WS_POPUP, x, y, w, h, 0, 0, hInst, 0);
ShowWindow(hwnd, SW_SHOWNOACTIVATE);                    // не активировать при показе
SetWindowPos(hwnd, HWND_TOPMOST, 0,0,0,0, SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
```

- `WS_EX_TRANSPARENT`: «если у layered-окна есть стиль WS_EX_TRANSPARENT, форма окна игнорируется, а сообщения мыши уходят окнам под ним» — [Window Features / Layered Windows](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features).
- `WS_EX_NOACTIVATE`: окно не становится foreground при клике и не попадает в панель задач — [Extended Window Styles](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles).
- `WS_EX_TOOLWINDOW`: нет в taskbar/Alt+Tab, там же.
- Стили ставятся и после создания через [`SetWindowLongPtr(GWL_EXSTYLE)`](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowlongptrw); z-order — [`SetWindowPos`](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos).
- Ограничения: `WS_EX_LAYERED` несовместим с class styles `CS_OWNDC`/`CS_CLASSDC`; после `SetLayeredWindowAttributes` вызовы `UpdateLayeredWindow` падают, пока не переустановить бит слоя — [SetLayeredWindowAttributes](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setlayeredwindowattributes).

**Важно:** `WS_EX_TRANSPARENT` глушит мышь для всего окна — кнопок быть не может. Если нужны клики по строкам, `WS_EX_TRANSPARENT` убирают и полагаются на per-pixel hit-testing: «области, чей alpha равен нулю, пропускают сообщения мыши» (тот же Window Features). Для непрозрачных пикселей можно вернуть `HTTRANSPARENT` из `WM_NCHITTEST`.

## 2. Per-pixel alpha: цена вариантов

| Подход | Рендер | Альфа | Цена | Вывод |
|---|---|---|---|---|
| `UpdateLayeredWindow` | GDI, CPU | premultiplied BGRA | 0.31 мс/кадр (320×260), всегда весь кадр | **лучший для статики/малого окна** |
| WPF `AllowsTransparency=true` | layered-путь WPF | per-pixel | 92 МБ WS / 58.7 private | не брать |
| DComp + DXGI flip-своп + D2D | GPU | premultiplied | +49 МБ за D3D11-девайс, CPU ≈ 0 | если нужны анимации |
| WinUI 3 | XAML composition | backdrop (Mica/Acrylic) | тяжёлый рантайм | не для оверлея |

- `UpdateLayeredWindow` «всегда обновляет окно целиком» и требует `WS_EX_LAYERED` — [док](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-updatelayeredwindow). Стоимость ∝ площади × частоте, поэтому окно должно быть маленьким (наш случай: список из 20 строк).
- WPF: `AllowsTransparency` включает layered-путь ([Window.AllowsTransparency](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.allowstransparency)); официальной фразы «отключает аппаратное ускорение» в актуальных docs я не нашёл — **не подтверждено**, но есть жалобы на деградацию (dotnet/wpf#7857) и замер выше (92 МБ, 15 потоков).
- GPU-путь: per-pixel alpha требует composition-свопчейна — `CreateSwapChainForComposition` + `DXGI_ALPHA_MODE_PREMULTIPLIED`; у HWND-свопчейна прозрачность не поддерживается ([CreateSwapChainForComposition](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgifactory2-createswapchainforcomposition), [DXGI_ALPHA_MODE](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ne-dxgi1_2-dxgi_alpha_mode)).
- WinUI 3: «WinUI XAML composition и классический `WS_EX_LAYERED` не сочетаются» — [Microsoft UI Reactor, Advanced Windowing](https://github.com/microsoft/microsoft-ui-reactor/blob/main/docs/guide/windowing-advanced.md); прозрачность там — backdrop, а не альфа контента.

**Почему при статике везде ~0:** DWM хранит последний скомпонованный кадр. Нет `UpdateLayeredWindow`/`Present` — нет работы. Пока игра рендерит borderless, DWM всё равно блендит оверлей каждый кадр, но это малая величина, пропорциональная его площади.

## 3. DirectComposition и обёртки

DComp — правильная база **только если нужен GPU** (анимации, размытие, HDR). Для 20 строк он не нужен: документально он про «high-performance bitmap composition with transforms, effects, and animations» ([портал](https://learn.microsoft.com/en-us/windows/win32/directcomp/directcomposition-portal)), а его же док рекомендует для Win10 `Windows.UI.Composition`. Окно под DComp делают с `WS_EX_NOREDIRECTIONBITMAP` (стиль «не рендерить в redirection surface»).

| Библиотека | Лицензия | Размер/статус |
|---|---|---|
| [Vortice.Direct2D1 3.8.3](https://www.nuget.org/packages/Vortice.Direct2D1) | MIT | 1.28 МБ, релиз 04.03.2026, репозиторий живой (коммиты 10.2026), 465k загрузок |
| [Silk.NET 2.23.0](https://www.nuget.org/packages/Silk.NET.Direct2D) | MIT | есть Direct2D, DirectComposition, DXGI, D3D11 |
| [TerraFX.Interop.Windows 10.0.26100.6](https://www.nuget.org/packages/TerraFX.Interop.Windows) | MIT | 14.32 МБ, релиз 12.12.2025, сырые биндинги |
| [CsWin32 0.3.367](https://www.nuget.org/packages/Microsoft.Windows.CsWin32) | MIT | source generator, 0 runtime-зависимостей, тянет Win32Metadata |

Рукописный COM-interop реалистичен: ~10–12 интерфейсов (`IDCompositionDevice/Target/Visual`, `ID2D1Factory1/Device/DeviceContext`, `IDWriteFactory/TextFormat`) с точным порядком vtable. Ошибка в слоте — падение; проще взять CsWin32 (генерирует структуры/vtable) или Vortice.

## 4. Текст и DPI

- **DirectWrite** — лучший мелкий текст: субпиксельный/грейскейл AA, нормальный shaping ([портал](https://learn.microsoft.com/en-us/windows/win32/directwrite/direct-write-portal)).
- **GDI+** не умеет per-monitor DPI вообще — таблица «GDI+: None» в [High DPI Desktop Application Development](https://learn.microsoft.com/en-us/windows/win32/hidpi/high-dpi-desktop-application-development-on-windows).
- Для нашего layered-пути: либо GDI `TextOut` с `ANTIALIASED_QUALITY` (не ClearType — на прозрачном фоне даёт цветные каёмки), либо DirectWrite через `IDWriteBitmapRenderTarget1` (grayscale) в тот же DIB — качество лучше при той же памяти. В обоих случаях нужен проход «alpha = max(R,G,B)», иначе GDI оставляет alpha=0 и текст невидим (в прототипе это ~0.1 мс на 83k пикселей).
- DPI: манифест `dpiAware=true/pm` + `dpiAwareness=PerMonitorV2` ([Application manifests](https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests)); обрабатывать `WM_DPICHANGED` **с предложенным прямоугольником** (иначе цикл DPI-изменений), размеры шрифта считать от `GetDpiForWindow`, пересоздавать `IDWriteTextFormat`/размер DIB при смене DPI.

## 5. Layered-окно и игры

- **(a) Borderless/windowed — да.** DWM владеет дисплеем и композитит все окна.
- **(b) Exclusive fullscreen (DXGI FSE) — нет.** «FSE даёт игре полное владение дисплеем», DWM выключен из цикла — [Demystifying Fullscreen Optimizations, DirectX Blog](https://devblogs.microsoft.com/directx/demystifying-full-screen-optimizations/).
- Fullscreen Optimizations (Win10+) превращает «эксклюзив» в полноэкранное borderless-окно, и оверлеи в нём работают (там же).
- Steam / Discord / RTSS рисуют **внутри процесса игры**: инжектят DLL (`gameoverlayrenderer.dll`, DiscordHook, RTSSHooks) и встраиваются в свопчейн игры — поэтому переживают FSE. Официально Valve/Riot механизм не документируют — **не подтверждено официально**, но репозитории-хуки это подтверждают ([SteamOverlay_Hooker](https://github.com/infirms/SteamOverlay_Hooker), [DiscordOverlayHook](https://github.com/PicoShot/DiscordOverlayHook)).
- **Без инжекта поверх настоящего FSE показать нельзя.** Практическое правило: просить в игре borderless/windowed; FSE — единственный случай, где нужен in-process оверлей.

## 6. Анти-чит

- Отдельное topmost-окно — другой процесс, без инжекта, хуков и чтения памяти; типичные анти-читы нацелены на модификацию процесса игры. Riot прямо пишет: «Overlays and internal tools using the API, game client, and in-game APIs should continue to function. External tools reading memory will no longer work» — [Vanguard, Developer Relations](https://support-developer.riotgames.com/hc/en-us/articles/28021427366163-Vanguard).
- Документированный кейс банов — как раз **внутрипроцессная** модификация: AMD Anti-Lag+ (правка кода игры драйвером) приводила к VAC-банам в CS2, октябрь 2023 ([Guru3D](https://www.guru3d.com/story/amd-in-counterstrike-2-can-result-in-vac-ban/)).
- Публично документированных банов именно за внешнее topmost-окно я не нашёл — **не подтверждено**. Оговорки: ToS конкретной игры, EAC/BattlEye не раскрывают детекты, часть игр блокирует оверлеи политикой; не читать память, не инжектить, не ставить хуки.

## 7. Трей, хоткеи, single instance — без сторонних библиотек

- `NotifyIcon` есть **только** в WinForms ([System.Windows.Forms.NotifyIcon](https://learn.microsoft.com/en-us/dotnet/api/system.windows.forms.notifyicon)) → в WPF/Win32-проекте это `<UseWindowsForms>true</UseWindowsForms>` и +13 МБ WS (замер: 30.5 против 17.9). Альтернатива без WinForms — сырой [`Shell_NotifyIcon`](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shell_notifyiconw) (`NIM_ADD`, `NIF_ICON|NIF_MESSAGE|NIF_TIP`, callback `WM_APP+1`) — 0 зависимостей и лёгкий процесс.
- [`RegisterHotKey`](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey) + `WM_HOTKEY`, `MOD_NOREPEAT`; при конфликте возвращает FALSE — нужен fallback/сообщение пользователю.
- Single instance: `new Mutex(true, @"Global\MyOverlay", out bool created)` ([Mutex](https://learn.microsoft.com/en-us/dotnet/api/system.threading.mutex)); если `!created` — послать сообщение первому экземпляру и выйти. `Global\` нужен, если ловим несколько сессий.
- Минимальный набор: свой message loop + `Shell_NotifyIcon` + `RegisterHotKey` + `Mutex`. Пакетов — ноль.

## 8. Конфиг

- `System.Text.Json` с source-gen (`JsonSerializerContext`) — без рефлексии, AOT-совместимо, ошибки на этапе компиляции ([source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation)). Ручной INI — ~40 строк, но валидацию и типы писать самому.
- `FileSystemWatcher` ненадёжен by design: переполнение буфера → «компонент теряет отслеживание изменений», несколько событий на одно сохранение, запись через temp+rename ([FileSystemWatcher](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher)). Рецепт: debounce 300 мс + повторное чтение всего файла + fallback-таймер (5 с) + перечитывание по горячей клавише.

## 9. HDR, мультимонитор, mixed DPI

- **HDR:** SDR-оверлей поверх HDR-игры DWM сам поднимает до SDR reference white (~200 нит у десктопных HDR-мониторов) — яркость/цвет могут не совпасть с игрой. Если делать HDR-контент самим — только FP16 scRGB: HDR10/BT.2100 («Option 2») требует «swap chain doesn't require blending with alpha/transparency», т.е. несовместим с per-pixel alpha ([Use DirectX with Advanced Color](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range)).
- **Мультимонитор:** виртуальный экран может иметь отрицательные координаты ([The Virtual Screen](https://learn.microsoft.com/en-us/windows/win32/gdi/the-virtual-screen)) — позиционировать по `SM_XVIRTUALSCREEN/SM_YVIRTUALSCREEN`; advanced color определяется монитором, содержащим центр окна (тот же HDR-док).
- **Mixed DPI:** PMv2 + `WM_DPICHANGED`, окно и DIB — в физических пикселях; иначе Windows растянет битмап и текст будет мыльным.

## 10. Вердикт

**Рекомендуемый стек (0 NuGet-пакетов):** `net10.0-windows`, сырой Win32-окно (`WS_EX_LAYERED|TRANSPARENT|NOACTIVATE|TOOLWINDOW` + topmost), `UpdateLayeredWindow` с DIB, текст GDI/DirectWrite в тот же DIB, перерисовка по dirty-флагу с коалесингом ~30 Гц, трей через `Shell_NotifyIcon`, `RegisterHotKey`, `Mutex`, конфиг на STJ source-gen.

**Результат:** 7.0 МБ private / 24.8 МБ WS, 0 % CPU в покое, 0.31 мс на кадр (≈0.9 % одного ядра при 30 к/с; WM_TIMER в фоне коалесится до ~21 к/с); зависимостей — только user32/gdi32/dwmapi.

**Чего избегать:** WPF с `AllowsTransparency` (92 МБ), WinUI 3 (не даёт контентную альфу), DComp/D2D без нужды (+49 МБ за D3D-девайс).

## 11. Поправка после проверки прототипа (проверено вручную)

Прототип `.research/mem/gdi` **собирается и создаёт окно** (hwnd получен, `exstyle=0x80800A8`,
rect 100,100–420,360, `IsWindowVisible=true`, `UpdateLayeredWindow` возвращает true), и его
цифры памяти/кадра корректны. **Но текст в нём невидим на прозрачном фоне:** GDI пишет глифы
как `0x00000000` (чёрный, альфа 0), поэтому трюк `A = max(R,G,B)` превращает буквы в дырки.
Проверено: на прозрачном фоне `nonzero=0` по всему DIB; с отладочной белой заливкой видны
чёрные буквы. Причина (почему `SetTextColor` не даёт белый) не локализована — до конца не
выяснена. Вывод: текст в DIB — **отдельный спайк** (DirectWrite grayscale через
`IDWriteBitmapRenderTarget1` либо GDI+ с `SourceCopy`), а не готовое решение «из коробки».

**Про «2–5 МБ»:** в .NET это недостижимо — пустая консоль уже 4.7 МБ private / 17.9 МБ WS. Реалистичный минимум для оверлея — ~6–8 МБ private / ~25 МБ WS (замерено). 2–5 МБ — только нативный C++ без CLR. Если бюджета памяти нет, а нужны анимации/блюр — тот же оконный каркас, но рендер на DComp+D2D (+~50 МБ).
