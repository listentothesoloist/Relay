# Relay

**Relay** — лёгкий Windows-клиент для быстрого переключения между self-hosted **VPN** (AmneziaWG, WireGuard, VLESS Reality, Hysteria2, Shadowsocks, Trojan) и **Zapret**.

> **English summary:** Relay is a lightweight native Windows (.NET 10 / WPF) switcher between self-hosted VPN backends (AmneziaWG / WireGuard via `tunnel.dll` / `amneziawg.exe` / `wireguard.exe`, and VLESS Reality / Hysteria2 / Shadowsocks / Trojan via `sing-box`) and Zapret (`winws.exe` / `winws2.exe`), featuring automatic game switching, Windows Job Object cleanup, one-click dependency downloads, subscriptions, and latency/IP checks.

## Возможности

- **Мультипротокольный VPN**:
  - **AmneziaWG / WireGuard** — через `tunnel.dll` (включая расширенные параметры AWG 2.5+), `amneziawg.exe` или `wireguard.exe`.
  - **VLESS / Reality, Hysteria2, Shadowsocks, Trojan, sing-box JSON** — через `sing-box.exe` внутри Windows `JobObject` (`KILL_ON_JOB_CLOSE`).
- **Zapret 1 / Zapret 2 (`winws.exe` / `winws2.exe`)**:
  - Автоматический парсинг `.bat` стратегий (включая многострочные `^` и Lua-скрипты Zapret 2.0).
  - Безопасная остановка `WinDivert` только после завершения `winws`/`winws2`.
- **Умное автопереключение для игр**:
  - `VPN → Zapret` при запуске игры из списка `.exe`, отложенный возврат в `VPN` после закрытия.
  - Уважает ручное переключение, пока игра запущена.
- **Автономная настройка в один клик**:
  - Встроенное скачивание/обновление последней версии **`sing-box`** (`SagerNet/sing-box`).
  - Автоматическая загрузка **`wintun.dll`** для `sing-box` при отсутствии в системе.
  - Встроенное скачивание/обновление **Zapret** (`Flowseal/zapret-discord-youtube`) с сохранением пользовательских списков `*-user.txt`.
- **Подписки и диагностика**:
  - Импорт `https://` подписок (Base64 / plain URI), ссылок `vpn://` (AWG и XRay), `vless://`, `hy2://`, `trojan://`, `ss://`, файлов `.conf` и `.json`.
  - Проверка пинга всех профилей в один клик.
  - Автоматическая и ручная проверка внешнего IP, страны и пинга до `1.1.1.1`.
- **Удобство и стабильность**:
  - Минималистичный тёмный интерфейс (нейтральный стиль Xbox) с плавными анимациями.
  - `RenderMode.SoftwareOnly` — отсутствие микрофризов на 144/180Hz мониторах с G-Sync.
  - Трей, глобальная горячая клавиша `Ctrl+Alt+V`, автозапуск через Планировщик задач без UAC, аварийный сброс сети.

## Требования

- Windows 10 / 11 (x64)
- Права администратора (нужны для создания TUN-интерфейсов и драйвера WinDivert)
- Готовая portable-сборка из **Releases** не требует установки `.NET Runtime`.

## Быстрый старт

1. Скачайте последний архив `Relay-*-win-x64.zip` из раздела **Releases** и распакуйте.
2. Запустите `Relay.exe`.
3. Откройте вкладку **«Конфиги»**:
   - Для **AmneziaWG / WireGuard** укажите `tunnel.dll` (ставится вместе с AmneziaVPN), `amneziawg.exe` или `wireguard.exe` — Relay пытается найти их автоматически.
   - Для **VLESS / Hysteria2 / SS / Trojan** нажмите **«Скачать»** напротив `sing-box` (`wintun.dll` подтянется автоматически).
   - Для **Zapret** нажмите **«Скачать»** или укажите существующую папку с Zapret.
4. Нажмите **«Импорт файла»** или **«Импорт ссылки»**, чтобы добавить `.conf`, `.json`, `vpn://`, `vless://`, `hy2://`, `trojan://`, `ss://` или `https://` подписку.
5. Переключайтесь между **VPN**, **Zapret** и **Выкл** с главной страницы, из трея или по `Ctrl+Alt+V`.

## Сборка из исходников

Требуется [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build VpnZapretSwitcher.sln -c Release
dotnet run --project tests\VpnZapretSwitcher.Tests -c Release --no-build
```

Публикация одного self-contained `Relay.exe`:

```powershell
dotnet publish src\VpnZapretSwitcher.App\VpnZapretSwitcher.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish\Relay-win-x64
```

## Структура проекта

- `src/VpnZapretSwitcher.Core/` — Windows Core: модели, парсеры (`AmneziaUriDecoder`, `ProxyUriParser`, `ZapretBatParser`), движки (`AwgEngine`, `SingBoxEngine`, `ZapretEngine`), загрузчики, подписки, диагностика, оркестратор и Win32/JobObject обёртки.
- `src/VpnZapretSwitcher.App/` — WPF-приложение **Relay** для Windows.
- `macos/` — нативное приложение **Relay** для macOS (Swift 5.9 / SwiftUI, macOS 13+).
- `tests/VpnZapretSwitcher.Tests/` — юнит-тесты Windows Core.

## Relay для macOS (SwiftUI)

В папке `macos/` находится нативная macOS-версия **Relay** (macOS 13+ Ventura, Apple Silicon / Intel):
- **VPN**: `sing-box` (VLESS Reality, Hysteria2, Shadowsocks, Trojan, JSON) и `AmneziaWG` (`amneziawg-go` / `wireguard-go` через UAPI socket + `utun`).
- **Обход DPI**: **ByeDPI (`ciadpi`)** вместо Windows-only Zapret — в режиме системного SOCKS5-прокси или в режиме **TUN через `sing-box`** (для игр).
- **Все функции**: автопереключение для игр (Steam + запущенные приложения), импорт `vpn://` / `vless://` / `hy2://` / `trojan://` / `ss://` / подписок, пинг профилей, скачивание бинарников в один клик, меню-бар, автозапуск (`SMAppService`), RU/EN и автообновление из GitHub Releases.

Сборка и тесты на macOS:

```bash
cd macos
swift test
swift build -c release
./scripts/bundle_app.sh .build/release/Relay 1.0.0 ../publish/Relay.app
```

## Сторонние компоненты

Relay не включает в репозиторий сторонние бинарники и не распространяет их внутри релиза:
- [sing-box](https://github.com/SagerNet/sing-box) (GPL-3.0)
- [Wintun](https://www.wintun.net/)
- [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) / [zapret](https://github.com/bol-van/zapret)
- [AmneziaVPN / AmneziaWG](https://github.com/amnezia-vpn)

Пользователь подключает или скачивает их самостоятельно из официальных источников.

## Лицензия

[MIT](LICENSE)
