# NTCS Bot Logistics

Аддон к [NTCS Bot AI Support](https://github.com/dahaka637/NTCS-Bot-AI-Support) для Barotrauma. Работает и в ванили, и с Neurotrauma CS: рецепты и предметы читаются из загруженных модов, нормы без несуществующих предметов отбрасываются.
Бот-медик сам следит за запасами медицины, ищет сырьё на своей подлодке и аванпосте, крафтит недостающее
в фабрикаторе, медфабрикаторе и деконструкторе, а при стыковке заказывает остальное.

## Устройство

| Папка | Что внутри |
|---|---|
| `src/NtcsLogistics.Core` | Чистая логика без игры: запасы, нормы, планировщик рецептов |
| `tests/NtcsLogistics.Tests` | Тесты логики (xUnit), запускаются без Barotrauma |
| `src/NtcsLogistics.Plugin` | Игровая часть: плагин через официальный загрузчик игры (без LuaCs) |
| `src/NtcsLogistics.Client`, `.Server` | Сборка плагина для одиночной игры и для сервера |
| `content/` | `filelist.xml` и `plugin.xml` мода |

## Сборка мода (на компьютере с игрой)

1. Если игра стоит не в `C:\Program Files (x86)\Steam\steamapps\common\Barotrauma`, создай файл `src/GameDir.props`:
   ```xml
   <Project><PropertyGroup><GameDir>D:\SteamLibrary\steamapps\common\Barotrauma</GameDir></PropertyGroup></Project>
   ```
2. Собери и установи мод в `LocalMods`:
   ```
   powershell -ExecutionPolicy Bypass -File tools\deploy.ps1
   ```
3. В игре включи **NTCS Bot Logistics** в списке модов (место в списке не важно). В консоли (F3) должна появиться зелёная строка `[NtcsLogistics] v0.16.1 (Client) loaded`.

## Проверка

```
dotnet test NtcsLogistics.sln
```

GitHub прогоняет те же тесты автоматически при каждом изменении (вкладка Actions).
