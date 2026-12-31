import Foundation

public enum AppLanguage: String, Codable, CaseIterable, Identifiable {
    case ru
    case en

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .ru: return "Русский"
        case .en: return "English"
        }
    }

    public static func normalize(_ raw: String?) -> AppLanguage {
        guard let value = raw?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() else {
            return .ru
        }
        if value.hasPrefix("en") { return .en }
        return .ru
    }
}

public enum AppStrings {
    public static func text(_ key: String, lang: AppLanguage) -> String {
        let dict = lang == .en ? en : ru
        return dict[key] ?? ru[key] ?? key
    }

    public static func format(_ key: String, lang: AppLanguage, _ args: CVarArg...) -> String {
        String(format: text(key, lang: lang), locale: Locale(identifier: lang == .en ? "en_US" : "ru_RU"), arguments: args)
    }

    private static let ru: [String: String] = [
        // Nav & Common
        "nav_home": "Главная",
        "nav_games": "Игры",
        "nav_configs": "Конфиги",
        "nav_settings": "Настройки",
        "nav_logs": "Журнал",
        "common_exit": "Выход",
        "common_off": "Выкл",
        "common_cancel": "Отмена",
        "common_add": "Добавить",
        "common_delete": "Удалить",
        "common_refresh": "Обновить",
        "common_browse": "Обзор...",
        "common_download": "Скачать",
        "common_copy": "Копировать",
        "common_clear": "Очистить",
        "common_error": "Ошибка",
        "common_default": "По умолчанию",
        "common_open": "Открыть",
        "common_close": "Закрыть",
        "common_save": "Сохранить",

        // Home
        "status_disconnected": "Отключено",
        "status_switching": "Переключение...",
        "status_error": "Ошибка",
        "status_game_badge": "Игра: %@",
        "home_auto_switch": "Автопереключение",
        "home_network_reset": "Сброс сети",
        "home_reset_button": "Сбросить",
        "stats_hs": "HS %dс",
        "home_byedpi_proxy": "Системный прокси",
        "home_byedpi_tun": "TUN (все приложения)",

        // Games
        "games_auto_switch": "Автопереключение",
        "games_from_off": "Из «Выкл»",
        "games_return_delay": "Пауза возврата (сек)",
        "games_list_title": "Игры (.app / процесс)",
        "games_action": "Действие",
        "games_preset": "Пресет ByeDPI",
        "games_action_direct": "Напрямую",
        "games_action_ignore": "Не реагировать",
        "games_action_default_byedpi": "ByeDPI (по умолчанию)",
        "games_from_steam": "Из Steam",
        "games_from_apps": "Из запущенных",
        "games_add_app_title": "Выберите приложение или бинарник игры",

        // Configs
        "configs_singbox_hint": "sing-box (VLESS / HY2 / SS / Trojan)",
        "configs_awg_hint": "AmneziaWG (amneziawg-go)",
        "configs_byedpi_hint": "ByeDPI (ciadpi)",
        "configs_byedpi_mode": "Режим ByeDPI",
        "configs_byedpi_mode_proxy": "Системный прокси (SOCKS5)",
        "configs_byedpi_mode_tun": "TUN через sing-box (для игр)",
        "configs_profiles": "Профили",
        "configs_ping": "Пинг",
        "configs_ping_running": "Замер...",
        "configs_subscriptions": "Подписки",
        "configs_updating": "Обновление...",
        "configs_import_file": "Импорт файла",
        "configs_import_link": "Импорт ссылки",
        "configs_arguments": "Аргументы",
        "configs_found": "● %@ найден",
        "configs_found_tag": "● %@ найден (%@)",
        "configs_not_found": "● Не найден",
        "configs_not_specified": "● Не указан",
        "configs_download_progress": "● %@ — %.0f%% (%.1f / %.1f МБ)",
        "configs_download_error": "Ошибка загрузки",
        "configs_import_error": "Ошибка импорта",
        "configs_busy_vpn": "Сначала отключите VPN, чтобы обновить этот компонент.",
        "configs_busy_byedpi": "Сначала отключите ByeDPI, чтобы обновить ciadpi.",
        "configs_awg_hint_install": "Не удалось скачать amneziawg-go. Проверьте доступ к GitHub (или включите VPN/ByeDPI) и повторите попытку, либо укажите путь к бинарнику вручную.",
        "configs_subs_failed": "Не удалось обновить профили из подписок. Подробности в журнале.",
        "diag_timeout": "таймаут",
        "diag_ms": "%d мс",

        // Settings
        "settings_language": "Язык",
        "settings_autostart": "Запуск при входе в macOS",
        "settings_start_minimized": "Запуск в меню-баре",
        "settings_startup_mode": "Режим при запуске",
        "settings_flush_dns": "Сброс DNS при переключении",
        "settings_show_stats": "Показывать статистику на главной",
        "settings_auto_check_updates": "Проверять обновления при запуске",
        "settings_updates_title": "Обновление Relay",
        "settings_version_label": "Версия %@",
        "settings_check_updates": "Проверить",
        "settings_checking_updates": "Проверка обновлений...",
        "settings_up_to_date": "Установлена актуальная версия",
        "settings_no_releases": "Опубликованных релизов пока нет",
        "settings_update_available": "Доступна версия %@",
        "settings_update_error": "Не удалось проверить обновления",
        "settings_autostart_error": "Ошибка автозапуска",

        // Updates
        "update_banner_title": "Доступно обновление %@",
        "update_banner_default": "Нажмите «Обновить» для автоматической установки.",
        "update_install": "Обновить",
        "update_github": "GitHub",
        "update_downloading": "Скачивание %@",
        "update_verifying": "Проверка SHA-256...",
        "update_extracting": "Распаковка обновления...",
        "update_restarting": "Отключение туннелей и перезапуск...",
        "update_error_title": "Ошибка обновления",
        "update_error_msg": "Не удалось установить обновление:\n%@\n\nВы можете скачать релиз вручную со страницы GitHub.",
        "update_not_bundle": "Автозамена доступна только при запуске из Relay.app. Откроется страница релизов на GitHub.",

        // Sources
        "source_btn_vpn": "кнопка VPN",
        "source_btn_byedpi": "кнопка ByeDPI",
        "source_btn_off": "кнопка Выкл",
        "source_menubar": "меню-бар",
        "source_startup": "автозапуск",
        "source_exit": "выход из приложения",
        "source_update": "обновление приложения",

        // Dialogs
        "import_title": "Импорт профиля",
        "import_heading": "Вставьте ссылку или конфиг",
        "import_subtitle": "https:// подписка, vpn://, vless://, hy2://, trojan://, ss://, .conf или sing-box JSON",
        "import_button": "Импортировать",
        "import_loading": "Загрузка...",
        "steam_title": "Игры Steam",
        "steam_scanning": "Сканирование библиотек Steam...",
        "steam_none": "Установленные игры Steam не найдены.",
        "steam_found": "Найдено: %d",
        "apps_title": "Запущенные приложения",
        "apps_subtitle": "Выберите игру или программу",

        // Logs
        "log_ready": "Relay для macOS готов к работе.",
        "log_switching": "Переключение %@ → %@ (%@)...",
        "log_switched": "Режим %@ активен.",
        "log_switch_error": "Ошибка переключения: %@",
        "log_reset_start": "Аварийный сброс сети...",
        "log_reset_done": "Сброс сети завершён: процессы остановлены, прокси и DNS очищены.",
        "log_profile_imported": "Импортирован профиль: %@ [%@]",
        "log_sub_imported": "Подписка «%@» импортирована: %d профилей.",
        "log_sub_updated": "Подписка «%@» обновлена: %d профилей.",
        "log_sub_error": "Ошибка обновления подписки «%@»: %@",
        "log_ping_done": "Пинг завершён: доступны %d из %d профилей.",
        "log_downloaded": "Скачан %@ %@: %@",
        "log_download_error": "Ошибка скачивания %@: %@",
        "log_update_available": "Доступно обновление Relay: %@ (текущая %@).",
        "log_update_up_to_date": "Обновлений Relay не найдено (текущая %@).",
        "log_update_check_failed": "Ошибка проверки обновлений: %@",
        "log_update_applying": "Обновление %@ проверено (SHA-256: %@). Перезапуск...",
        "log_update_failed": "Ошибка обновления Relay: %@"
    ]

    private static let en: [String: String] = [
        // Nav & Common
        "nav_home": "Home",
        "nav_games": "Games",
        "nav_configs": "Configs",
        "nav_settings": "Settings",
        "nav_logs": "Logs",
        "common_exit": "Exit",
        "common_off": "Off",
        "common_cancel": "Cancel",
        "common_add": "Add",
        "common_delete": "Delete",
        "common_refresh": "Refresh",
        "common_browse": "Browse...",
        "common_download": "Download",
        "common_copy": "Copy",
        "common_clear": "Clear",
        "common_error": "Error",
        "common_default": "Default",
        "common_open": "Open",
        "common_close": "Close",
        "common_save": "Save",

        // Home
        "status_disconnected": "Disconnected",
        "status_switching": "Switching...",
        "status_error": "Error",
        "status_game_badge": "Game: %@",
        "home_auto_switch": "Auto-switch",
        "home_network_reset": "Network reset",
        "home_reset_button": "Reset",
        "stats_hs": "HS %ds",
        "home_byedpi_proxy": "System Proxy",
        "home_byedpi_tun": "TUN (all apps)",

        // Games
        "games_auto_switch": "Auto-switch",
        "games_from_off": "From Off",
        "games_return_delay": "Return delay (sec)",
        "games_list_title": "Games (.app / process)",
        "games_action": "Action",
        "games_preset": "ByeDPI preset",
        "games_action_direct": "Direct",
        "games_action_ignore": "No action",
        "games_action_default_byedpi": "ByeDPI (default)",
        "games_from_steam": "From Steam",
        "games_from_apps": "From running",
        "games_add_app_title": "Select game application or executable",

        // Configs
        "configs_singbox_hint": "sing-box (VLESS / HY2 / SS / Trojan)",
        "configs_awg_hint": "AmneziaWG (amneziawg-go)",
        "configs_byedpi_hint": "ByeDPI (ciadpi)",
        "configs_byedpi_mode": "ByeDPI mode",
        "configs_byedpi_mode_proxy": "System Proxy (SOCKS5)",
        "configs_byedpi_mode_tun": "TUN via sing-box (for games)",
        "configs_profiles": "Profiles",
        "configs_ping": "Ping",
        "configs_ping_running": "Pinging...",
        "configs_subscriptions": "Subscriptions",
        "configs_updating": "Updating...",
        "configs_import_file": "Import file",
        "configs_import_link": "Import link",
        "configs_arguments": "Arguments",
        "configs_found": "● %@ found",
        "configs_found_tag": "● %@ found (%@)",
        "configs_not_found": "● Not found",
        "configs_not_specified": "● Not set",
        "configs_download_progress": "● %@ — %.0f%% (%.1f / %.1f MB)",
        "configs_download_error": "Download error",
        "configs_import_error": "Import error",
        "configs_busy_vpn": "Disconnect VPN first to update this component.",
        "configs_busy_byedpi": "Stop ByeDPI first to update ciadpi.",
        "configs_awg_hint_install": "Failed to download amneziawg-go. Check GitHub connectivity (or enable VPN/ByeDPI) and try again, or browse to the binary manually.",
        "configs_subs_failed": "Failed to update profiles from subscriptions. Check logs for details.",
        "diag_timeout": "timeout",
        "diag_ms": "%d ms",

        // Settings
        "settings_language": "Language",
        "settings_autostart": "Launch at login",
        "settings_start_minimized": "Start in menu bar",
        "settings_startup_mode": "Startup mode",
        "settings_flush_dns": "Flush DNS on switch",
        "settings_show_stats": "Show stats on Home",
        "settings_auto_check_updates": "Check for updates on startup",
        "settings_updates_title": "Relay updates",
        "settings_version_label": "Version %@",
        "settings_check_updates": "Check",
        "settings_checking_updates": "Checking for updates...",
        "settings_up_to_date": "You are up to date",
        "settings_no_releases": "No published releases yet",
        "settings_update_available": "Version %@ available",
        "settings_update_error": "Update check failed",
        "settings_autostart_error": "Autostart error",

        // Updates
        "update_banner_title": "Update %@ available",
        "update_banner_default": "Click Update to install automatically.",
        "update_install": "Update",
        "update_github": "GitHub",
        "update_downloading": "Downloading %@",
        "update_verifying": "Verifying SHA-256...",
        "update_extracting": "Extracting update...",
        "update_restarting": "Stopping tunnels and restarting...",
        "update_error_title": "Update error",
        "update_error_msg": "Failed to install update:\n%@\n\nYou can download the release manually from GitHub.",
        "update_not_bundle": "Self-replacement is only available when running from Relay.app. Opening GitHub Releases instead.",

        // Sources
        "source_btn_vpn": "VPN button",
        "source_btn_byedpi": "ByeDPI button",
        "source_btn_off": "Off button",
        "source_menubar": "menu bar",
        "source_startup": "startup",
        "source_exit": "app exit",
        "source_update": "app update",

        // Dialogs
        "import_title": "Import profile",
        "import_heading": "Paste link or config",
        "import_subtitle": "https:// subscription, vpn://, vless://, hy2://, trojan://, ss://, .conf or sing-box JSON",
        "import_button": "Import",
        "import_loading": "Loading...",
        "steam_title": "Steam games",
        "steam_scanning": "Scanning Steam libraries...",
        "steam_none": "No installed Steam games found.",
        "steam_found": "Found: %d",
        "apps_title": "Running apps",
        "apps_subtitle": "Select a game or application",

        // Logs
        "log_ready": "Relay for macOS is ready.",
        "log_switching": "Switching %@ → %@ (%@)...",
        "log_switched": "%@ mode active.",
        "log_switch_error": "Switch error: %@",
        "log_reset_start": "Emergency network reset...",
        "log_reset_done": "Network reset complete: processes stopped, proxy and DNS cleared.",
        "log_profile_imported": "Profile imported: %@ [%@]",
        "log_sub_imported": "Subscription \"%@\" imported: %d profiles.",
        "log_sub_updated": "Subscription \"%@\" updated: %d profiles.",
        "log_sub_error": "Failed to update subscription \"%@\": %@",
        "log_ping_done": "Ping complete: %d of %d profiles reachable.",
        "log_downloaded": "Downloaded %@ %@: %@",
        "log_download_error": "Download error for %@: %@",
        "log_update_available": "Relay update available: %@ (current %@).",
        "log_update_up_to_date": "Relay is up to date (current %@).",
        "log_update_check_failed": "Update check failed: %@",
        "log_update_applying": "Update %@ verified (SHA-256: %@). Restarting...",
        "log_update_failed": "Relay update error: %@"
    ]
}
