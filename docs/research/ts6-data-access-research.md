# TeamSpeak 6 Client: как стороннему приложению получить live-данные (talk / mute / каналы)

## TL;DR
- **ClientQuery в TS6 отсутствует.** Штатный локальный канал данных один — **Remote Apps WebSocket** (`ws://127.0.0.1:5899`, включён по умолчанию).
- **Плагинного SDK у TS6 нет** (на июль 2026: «Once the TeamSpeak 6 API is released…»). Расширения TS6 = только темы (CSS).
- Для read-only оверлея в 2026 самый надёжный путь: **Remote Apps WS + собственное окно-оверлей**, с настраиваемым портом и повторным подключением.

## 1. ClientQuery в TeamSpeak 6 — нет
- В установленном TS6 (`TeamSpeak.exe` ProductVersion **6.0.0.0**) нет каталога `plugins`, нет `clientquery_plugin.*`, строки `clientquery` и порт `25639` в бинарниках клиента отсутствуют (локальная проверка `%LOCALAPPDATA%\Programs\TeamSpeak`). Порт 25639 + `auth apikey=…` — это плагин **TS3-клиента**.
- Комплектная документация клиента перечисляет только два механизма: `docs/Remote Apps.md` (WebSocket API) и `docs/Extensions.md` (темы), третьего (ClientQuery) нет.
- Официальная статья поддержки: «сейчас способа добавлять свои скрипты/боты/аддоны/remote apps нет», доступны только «Skins» — https://support.teamspeak.com/hc/en-us/articles/360002744858-Can-I-add-my-own-scripts-bots-addons-remote-apps-to-TeamSpeak-6 (обновлена 20.03.2025; в части remote apps статья устарела — они есть, см. §2).
- Итог: **включать ClientQuery в TS6 нечего**, шагов «Settings → … → ClientQuery» и порта 25639 в TS6 не существует. Всё, что ниже, — про TS3-клиент и приводится только для сравнения.

## 2. Remote Apps WebSocket (штатный API TS6)
Первичный источник — файл, поставляемый с клиентом: `…\Programs\TeamSpeak\docs\Remote Apps.md`:
- «Remote applications work over a websocket connection, which by default is active on port 5899… the user can change the port and / or disable remote applications».
- Первый коннект: JSON `{"type":"auth","payload":{"identifier":"net.example.myapp","version":"1.0.0","name":"…","description":"…","content":{"apiKey":""}}}`; пользователь подтверждает в клиенте, в ответ приходит `apiKey` + полный снимок `connections / channels / clientInfos`. Ключ сохраняется и используется дальше.
- Статус API в самой документации: **alpha state, subject to change**.
- События приходят автоматически, отдельной «подписки» не нужно; формат `{"type":"someEvent","payload":{…}}`.

Настройки в UI (строки локализации `html\client_ui\locales\en.json` + дефолты в `main.js`):
`settings.remote_apps.title = "Remote Apps"`, `settings.remote_apps.port.info = "Third party applications can connect to TeamSpeak on this port."`, `settings.remote_apps.enabled.info = "Toggle the TeamSpeak WebSockets server on or off."`, `settings.remote_apps.remote_access.title = "Allow LAN Access"` → «Coming Soon».
Дефолт в коде UI: `{name:"remoteApps", enabled:!0, port:5899, allowLanAccess:!1, apps:{}}` — т.е. **включено, порт 5899, только локально**.

Практические шаги (совпадает с инструкцией актуального оверлея 2026): **Settings → Remote Apps** → убедиться, что доступ включён → проверить локальный порт (по умолчанию **5899**) → при первом подключении приложения подтвердить запрос в клиенте (иконка-колокольчик / Permission Requests → Allow). Источник: https://github.com/eliora90/ternion-voice-overlay-TeamSpeak-6 (README, «Settings → Remote Apps», «connects over 127.0.0.1»).

### События (проверено в бинарниках TS6 и в рабочей библиотеке)
Строки `talkStatusChanged`, `clientPropertiesUpdated`, `clientSelfPropertyUpdated`, `connectStatusChanged`, `channelCreated`, `remoteApp` присутствуют в `TeamSpeak.dll` и `html\client_ui\main.js` установленного TS6 — значит TS6 их реально шлёт.
Разбор протокола (обратная разработка, совместим с TS5/TS6): https://github.com/DerTyp7/react-teamspeak-remote-app-api/blob/main/src/handlers/teamspeak/connectionHandler.ts

| `type` | Когда | Ключевые поля payload |
|---|---|---|
| `auth` | ответ на авторизацию | `apiKey`, `connections[]` (`id`, `clientId`, `channelInfos`, `clientInfos[]`, `properties`) |
| `talkStatusChanged` | начал/перестал говорить | `connectionId`, `clientId`, `status` |
| `clientPropertiesUpdated` | смена mute/ника/описания и т.п. | `connectionId`, `clientId`, `properties` |
| `clientSelfPropertyUpdated` | изменение своих свойств (в т.ч. `inputHardware`) | `connectionId`, `flag` |
| `clientMoved` | вход/выход/переход в канал | `connectionId`, `clientId`, `oldChannelId`, `newChannelId`, `properties` |
| `channels`, `channelCreated` | список/создание каналов | `connectionId`, `info` / `channelId`, `parentId`, `properties` |
| `connectStatusChanged` | подключение/отключение от сервера | `connectionId`, `status` (0 — отключён, 4 — подключён) |
| `serverPropertiesUpdated` | свойства сервера | `connectionId`, `properties` |

### Какие поля закрывают вопросы задачи
Из типов клиента (https://github.com/DerTyp7/react-teamspeak-remote-app-api — `IClientProperties`, `IChannelProperties`):
- кто говорит: `talkStatus` (у клиента) и `properties.flagTalking`;
- микрофон: `properties.inputMuted` (+ `inputHardware`, `inputDeactivated`);
- выход/наушники: `properties.outputMuted`, `outputOnlyMuted`, `isMuted`;
- канал клиента: `client.channel.id` / `channelId` в `clientInfos`;
- ник и ID: `properties.nickname`, `uniqueIdentifier` (UID), `databaseId` (clientDBID), `id` (clid); свой clid — `connection.clientId`;
- каналы: `id`, `parentId`, `order`, `properties.name`.

## 3. Плагинный SDK TS6 — нет
- Июль 2026, автор TS3-плагина: «**Once the TeamSpeak 6 API is released**, I will be porting this plugin to TeamSpeak 6» — https://community.teamspeak.com/t/plugin-teamspeak-3-website-preview-open-graph-protocol-15-years-late/64902
- 2022, модератор: «currently not possible to install TS3 plugins for the TS5 client… Plugins will come in the future» — https://community.teamspeak.com/t/ts5-addon-plugin/35910
- Официальный SDK существует только для TS3 (C, `plugin.h`, `ts3plugin_onTalkStatusChangeEvent`) — https://github.com/teamspeak/ts3client-pluginsdk (последний push 2023).
- «Расширения» TS6 — это **темы**: `package.json` + CSS, без кода и без доступа к сети (`docs/Extensions.md`: «remote content is **not allowed** to be loaded or accessed by extensions»). Рисовать оверлей внутри клиента нельзя ни плагином, ни темой.
- Вывод: нативный плагин в TS6 — **отсутствует** (статус: нет, не beta).

## 4. Другие локальные интерфейсы
- `remote-app` — это **не** отдельный продукт, а community-тег форума для тем про Remote Apps: https://community.teamspeak.com/tag/remote-app (там же все оверлеи). То есть «remote app» = приложение, подключающееся к WebSocket-серверу клиента.
- Deep links: схемы `ts3server://` и `teamspeak://` в TS6 всё ещё обрабатываются (строки есть в `TeamSpeak.dll` и `main.js`) — но это только подключение к серверу, данных не отдают.
- Локального HTTP/RPC API у клиента нет (в документации клиента и в UI такого нет). ServerQuery/WebQuery — серверные, к клиенту отношения не имеют.
- Сторонние реверс-интерфейсы: только разбор Remote Apps JSON (см. §2); для TS3 — ClientQuery (TCP 25639) и плагин `axXez/ts3-websocket-plugin`, эмулирующий WS-сервер TS5/6 на стороне TS3.

## 5. Как работают существующие оверлеи
| Проект | Источник данных |
|---|---|
| DerTyp7, OBS-оверлей (TS5/6) — https://github.com/DerTyp7/teamspeak-obs-overlay | Remote Apps WS; в README прямо: «uses the new Remote Apps feature of TeamSpeak5/6» |
| axXez Stream Overlay (TS3/5/6) — https://community.teamspeak.com/t/obs-stream-overlay-for-teamspeak-3-5-6/61024 | TS5/6 — встроенный WS-сервер; TS3 — свой C++-плагин, «эмулирующий» его поверх ClientQuery |
| PandaDex in-game overlay (C++/Qt) — https://community.teamspeak.com/t/in-game-overlay-for-teamspeak-5-and-6/58797 | Remote Apps WS, подтверждение в клиенте |
| EkzoMan TeamSpeak6-Overlay (C#/WPF) — https://github.com/EkzoMan/TeamSpeak6-Overlay | Remote Apps WS; известные баги: «TS забывает api key», список пользователей обновляется не всегда |
| Ternion Voice Overlay (2026, C#/WinForms) — https://github.com/eliora90/ternion-voice-overlay-TeamSpeak-6 | Remote Apps WS на `127.0.0.1`, порт настраивается; apikey в `%AppData%\…\apikey.txt` |

## 6. Формат, лимиты, «подписка»
- Формат — **JSON** (UTF-8), без TS3-экранирования (`\s`, `\/`, `\p` и т.п. — это ServerQuery/ClientQuery-протокол, к Remote Apps не относится).
- «Подписка»: после `auth` клиент сам шлёт все события; команд «register/unregister» нет (в отличие от TS3 ClientQuery: `clientnotifyregister schandlerid=<id> event=notifytalkstatuschange`, `clientnotifyunregister`).
- Rate limits / max payload / heartbeat — **не подтверждено**: ни в `Remote Apps.md`, ни в документации ограничений не описано.
- Опрос (polling) не нужен и не предусмотрен: снимок приходит в `auth`, дальше — дельты событиями.

## 7. Свёрнутое окно / трей, localhost и IPv6
- Клиент умеет жить в трее: лог `…\Logs\Default\ts5client_2026-11-02_02-33.log` содержит «TeamSpeak is still running in the background. You can disable this in Settings -> Behavior», т.е. закрытие окна не завершает процесс (WS-сервер живёт в нём же). Что события идут именно при свёрнутом в трей клиенте — **прямого подтверждения в документации нет** (косвенно: оверлеи работают поверх игр, когда клиент не в фокусе).
- Адрес: оверлеи подключаются к `127.0.0.1` (Ternion) или `localhost` (DerTyp7); `Allow LAN Access` в UI помечен «Coming Soon», значит по умолчанию слушается только loopback. Точный bind-адрес (127.0.0.1 vs ::1) — **не подтверждено**.
- Классическая проблема TS3 «localhost → ::1» и «ServerQuery whitelist» (`query_ip_whitelist.txt`) относится к TS3-клиенту/серверу; для Remote Apps whitelist не нужен (Ternion: «No TeamSpeak server-side configuration is required»). При проблемах в браузерном источнике OBS помогает явный `127.0.0.1` и https-страница → mixed-content/PNA ограничения браузера (последнее — **не подтверждено** для TS6).

## 8. Что выбрать в 2026 и главный риск
**Рекомендация:** Remote Apps WebSocket — единственный штатный и уже проверенный community путь: авторизация по `apiKey`, снимок + события `talkStatusChanged` / `clientPropertiesUpdated` / `clientMoved`, в полях есть всё нужное (inputMuted, outputMuted, nickname, uniqueIdentifier, channelId). Реализуется как отдельное WS-клиент + своё topmost/click-through окно (WinForms/WPF), с настраиваемым портом, авто-reconnect и сохранением apikey.
**Главный риск:** API официально **alpha и не документирован по составу событий** (в `Remote Apps.md` нет списка событий и полей) — имена/поля могут измениться в любом релизе; плюс пользователь может выключить Remote Apps или сменить порт, а ключ иногда «теряется» (баг-репорты выше). Плагинный путь как fallback в TS6 недоступен. Для TS3 fallback — ClientQuery (25639).

## Источники
- `…\Programs\TeamSpeak\docs\Remote Apps.md`, `docs\Extensions.md`, `html\client_ui\locales\en.json`, `html\client_ui\main.js`, `TeamSpeak.dll` (локальная установка TS6 6.0.0.0 — первичные артефакты вендора)
- https://support.teamspeak.com/hc/en-us/articles/360002744858-Can-I-add-my-own-scripts-bots-addons-remote-apps-to-TeamSpeak-6
- https://github.com/DerTyp7/react-teamspeak-remote-app-api (+ `connectionHandler.ts`, README с типами)
- https://github.com/DerTyp7/teamspeak-obs-overlay
- https://community.teamspeak.com/t/obs-stream-overlay-for-teamspeak-3-5-6/61024
- https://community.teamspeak.com/t/in-game-overlay-for-teamspeak-5-and-6/58797
- https://community.teamspeak.com/t/plugin-teamspeak-3-website-preview-open-graph-protocol-15-years-late/64902
- https://community.teamspeak.com/t/ts5-addon-plugin/35910
- https://community.teamspeak.com/t/private-message-in-ts6-websocket/63452
- https://community.teamspeak.com/tag/remote-app
- https://github.com/teamspeak/ts3client-pluginsdk
- https://github.com/eliora90/ternion-voice-overlay-TeamSpeak-6
- https://github.com/EkzoMan/TeamSpeak6-Overlay
- https://noirth.com/threads/teamspeak-3-client-query.284/ (вывод `help` TS3 ClientQuery — для сравнения)
