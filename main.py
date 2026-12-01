from __future__ import annotations

import argparse
import atexit
import faulthandler
import logging
from logging.handlers import RotatingFileHandler
from pathlib import Path
import signal
import sys
import threading

from xray_fluent.constants import APP_VERSION
from xray_fluent.diagnostics.startup_clock import since_process_start_ms
from xray_fluent.platform.windows.subprocess_utils import result_output_text, run_text


STARTUP_LOG_NAME = "startup.log"


class _TeeStream:
    def __init__(self, *streams) -> None:
        self._streams = [stream for stream in streams if stream is not None]

    def write(self, data: str) -> int:
        for stream in self._streams:
            try:
                stream.write(data)
            except Exception:
                pass
        return len(data)

    def flush(self) -> None:
        for stream in self._streams:
            try:
                stream.flush()
            except Exception:
                pass

    def isatty(self) -> bool:
        return any(getattr(stream, "isatty", lambda: False)() for stream in self._streams)

    @property
    def encoding(self) -> str:
        for stream in self._streams:
            encoding = getattr(stream, "encoding", None)
            if encoding:
                return encoding
        return "utf-8"


def _get_base_dir() -> Path:
    if getattr(sys, "frozen", False):
        return Path(sys.executable).resolve().parent
    return Path(__file__).resolve().parent


BASE_DIR = _get_base_dir()
STARTUP_LOG_DIR = BASE_DIR / "data" / "logs"
STARTUP_LOG_PATH = STARTUP_LOG_DIR / STARTUP_LOG_NAME
_bootstrap_logger = logging.getLogger("xray_fluent.bootstrap")
_bootstrap_stream = None


def _runtime_identity_message() -> str:
    """Return non-secret identity fields for the startup log.

    The application version is the version compiled into the running
    executable.  The executable and base-directory paths let support match a
    report to one concrete portable copy when several copies exist on disk.
    """
    executable = Path(sys.executable).resolve()
    base_dir = BASE_DIR.resolve()
    return (
        f"app_version={APP_VERSION} "
        f"executable={executable} "
        f"base_dir={base_dir}"
    )


def _setup_bootstrap_logging() -> None:
    global _bootstrap_stream

    STARTUP_LOG_DIR.mkdir(parents=True, exist_ok=True)

    if not _bootstrap_logger.handlers:
        handler = RotatingFileHandler(
            STARTUP_LOG_PATH,
            maxBytes=1 * 1024 * 1024,
            backupCount=2,
            encoding="utf-8",
        )
        handler.setFormatter(logging.Formatter("%(asctime)s  %(levelname)s  %(message)s", datefmt="%Y-%m-%d %H:%M:%S"))
        _bootstrap_logger.addHandler(handler)
        _bootstrap_logger.setLevel(logging.DEBUG)
        _bootstrap_logger.propagate = False

    if _bootstrap_stream is None:
        _bootstrap_stream = STARTUP_LOG_PATH.open("a", encoding="utf-8", buffering=1)
        sys.stdout = _TeeStream(getattr(sys, "__stdout__", None), _bootstrap_stream)
        sys.stderr = _TeeStream(getattr(sys, "__stderr__", None), _bootstrap_stream)
        try:
            faulthandler.enable(_bootstrap_stream)
        except Exception:
            pass

    _bootstrap_logger.info("----- startup begin ----- process_ms=%.0f", since_process_start_ms())
    _bootstrap_logger.info("argv=%s", sys.argv)
    _bootstrap_logger.info("frozen=%s executable=%s", getattr(sys, "frozen", False), sys.executable)
    _bootstrap_logger.info("runtime %s", _runtime_identity_message())
    if sys.platform == "win32":
        try:
            version = sys.getwindowsversion()
            _bootstrap_logger.info(
                "windows_version major=%s minor=%s build=%s platform=%s service_pack=%s",
                version.major,
                version.minor,
                version.build,
                version.platform,
                version.service_pack,
            )
        except Exception:
            _bootstrap_logger.exception("Failed to query Windows version")


def _fatal_error_message() -> str:
    return f"zapret kvn не удалось запустить.\n\nПодробности записаны в:\n{STARTUP_LOG_PATH}"


def _show_fatal_message_box() -> None:
    if sys.platform != "win32":
        return
    try:
        import ctypes

        ctypes.windll.user32.MessageBoxW(None, _fatal_error_message(), "zapret kvn", 0x10)
    except Exception:
        pass


# Set once the Qt event loop has returned: the app is closing, not starting.
_event_loop_exited = False


def _log_unhandled_exception(exc_type, exc_value, exc_traceback) -> None:
    if issubclass(exc_type, KeyboardInterrupt):
        sys.__excepthook__(exc_type, exc_value, exc_traceback)
        return
    if _event_loop_exited:
        # An error while closing (for example when the update installer restarts the app) is logged only: the
        # «не удалось запустить» box would claim a failed start although the next start is fine (owner, 2026-11-19).
        _bootstrap_logger.exception(
            "Unhandled exception after the event loop exited", exc_info=(exc_type, exc_value, exc_traceback)
        )
        return
    _bootstrap_logger.exception("Unhandled exception", exc_info=(exc_type, exc_value, exc_traceback))
    _note_crash(exc_type, exc_traceback)
    _show_fatal_message_box()


def _log_background_exception(args: threading.ExceptHookArgs) -> None:
    if issubclass(args.exc_type, KeyboardInterrupt):
        return
    _bootstrap_logger.exception(
        "Unhandled background exception",
        exc_info=(args.exc_type, args.exc_value, args.exc_traceback),
    )
    _note_crash(args.exc_type, args.exc_traceback)


def _note_crash(exc_type, exc_traceback) -> None:
    """The crash as an app error: its type and frames only (vpnbot «app_error live» 2026-11-20); never raises."""
    try:
        from xray_fluent.client_reports import app_errors

        app_errors.note_crash(exc_type, exc_traceback)
    except Exception:
        pass


def _on_exe_replaced() -> None:
    _bootstrap_logger.warning("[update] The program file was replaced while running; modules keep loading from the original")
    try:
        from xray_fluent.client_reports import app_errors
        from xray_fluent.platform.frozen_archive import APP_ERROR

        app_errors.note(app_errors.AppError(app_errors.STEP_UPDATE, APP_ERROR))
    except Exception:
        pass


def _pin_module_archive() -> None:
    """Lazy imports read this build's exe even after it is replaced (xray_fluent/platform/frozen_archive.py)."""
    try:
        from xray_fluent.platform import frozen_archive

        if frozen_archive.install(_on_exe_replaced):
            _bootstrap_logger.info("Module archive pinned to the running exe")
    except Exception:
        _bootstrap_logger.exception("Failed to pin the module archive")


def _install_exception_hooks() -> None:
    sys.excepthook = _log_unhandled_exception
    threading.excepthook = _log_background_exception
    atexit.register(_disable_system_proxy_on_exit)
    atexit.register(_log_process_exit)


def _disable_system_proxy_on_exit() -> None:
    """Safety net: restore OUR system proxy and clean up TUN adapter."""
    if sys.platform != "win32":
        return
    # Disable system proxy only when it is ours (or a backup exists to restore).
    try:
        from xray_fluent.platform.windows.proxy_manager import ProxyManager

        if ProxyManager().release_if_owned(restore_previous=True):
            _bootstrap_logger.info("System proxy restored on exit (safety)")
    except Exception:
        pass
    # Disable leftover TUN adapter if our interface is still present.
    try:
        r = run_text(["netsh", "interface", "show", "interface"], timeout=5, creationflags=0x08000000)
        if "ZapretKVN_TUN" in result_output_text(r):
            import subprocess as _sp
            _sp.run(["netsh", "interface", "set", "interface", "ZapretKVN_TUN", "admin=disable"], capture_output=True, timeout=5, creationflags=0x08000000)
            _bootstrap_logger.info("TUN adapter disabled on exit (safety)")
    except Exception:
        pass


def _log_process_exit() -> None:
    _bootstrap_logger.info("----- process exit -----")


def _can_start_in_tray() -> bool:
    try:
        from xray_fluent.profiles.storage import StateStorage

        storage = StateStorage()
        if storage.is_encrypted():
            _bootstrap_logger.info("Tray startup disabled: encrypted state requires passphrase")
            return False

        state = storage.load()
        if state.security.enabled:
            _bootstrap_logger.info("Tray startup disabled: master password requires unlock")
            return False
        return True
    except Exception:
        _bootstrap_logger.exception("Failed to preflight tray startup requirements")
        return False


def _ignore_console_interrupt() -> None:
    """Ctrl+C в консоли собранного приложения не должен его завершать.

    Приложение консольное и прячет своё окно консоли только после старта.
    Пока окно на экране, оно получает фокус, и привычное Ctrl+C (копирование
    в другой программе) приходит сюда как SIGINT. Так сорвалась установка
    v0.8.18: KeyboardInterrupt посреди импорта, код 1, откат обновления.
    """
    if not getattr(sys, "frozen", False):
        return
    try:
        signal.signal(signal.SIGINT, signal.SIG_IGN)
    except (ValueError, OSError):
        pass


def _recover_system_proxy_from_previous_run() -> None:
    """Restore a leaked app-managed system proxy from a previous crashed run."""
    if sys.platform != "win32":
        return
    try:
        from xray_fluent.platform.windows.proxy_manager import ProxyManager

        if ProxyManager().release_if_owned(restore_previous=True):
            _bootstrap_logger.info("Recovered leaked system proxy from previous run")
    except Exception:
        _bootstrap_logger.exception("Failed to recover leaked system proxy")


def _enforce_frozen() -> None:
    if not getattr(sys, "frozen", False):
        raise SystemExit(
            "ОШИБКА: Прямой запуск не поддерживается.\n"
            "Сначала соберите приложение:  python build.py\n"
            "Затем запустите:              dist\\ZapretKVN\\ZapretKVN.exe"
        )


def _sync_packaged_templates() -> None:
    try:
        from xray_fluent.application.template_sync import sync_packaged_templates

        result = sync_packaged_templates()
        if result.changed:
            _bootstrap_logger.info(
                "Packaged template sync complete: templates=%s configs=%s",
                list(result.templates_updated),
                list(result.configs_updated),
            )
        if result.configs_preserved:
            _bootstrap_logger.info(
                "Preserved user-edited sections during template sync: %s",
                list(result.configs_preserved),
            )
        if any("dns" in sections for _key, sections in result.stale_sections):
            from xray_fluent.application import startup_notices

            # Раздел DNS приложение не переписывает никогда; но без подсказки
            # пользователь не узнает, что исправление до него не дошло.
            startup_notices.add(
                "warning",
                "В шаблоне обновился раздел DNS, а у вас он изменён вручную, поэтому новые "
                "защищённые DNS-серверы не применены. Вернуть раздел к шаблону можно в "
                "«Маршрутизация» → «DNS».",
            )
    except Exception:
        # Keep the previous data/ contents as a runtime fallback and retry the
        # packaged sync on the next launch instead of blocking the whole app.
        _bootstrap_logger.exception("Failed to synchronize packaged templates")


def _purge_update_leftovers() -> None:
    # Выполняется в StartupWorker: удаление сотен мегабайт не должно
    # задерживать GUI-поток.
    try:
        from xray_fluent.updates.auto_update import purge_update_leftovers

        removed = purge_update_leftovers()
        if removed:
            _bootstrap_logger.info("Removed %d stale update leftovers", removed)
    except Exception:
        _bootstrap_logger.exception("Failed to purge stale update leftovers")


def _update_plan_argument() -> str | None:
    """Путь к плану установки, если exe запущен как установщик обновления."""
    from xray_fluent.updates.installer import APPLY_UPDATE_FLAG

    arguments = sys.argv[1:]
    if APPLY_UPDATE_FLAG not in arguments:
        return None
    position = arguments.index(APPLY_UPDATE_FLAG)
    return arguments[position + 1] if position + 1 < len(arguments) else None


def _show_after_update_window(show) -> None:
    """Показать окно сразу или, при запуске из установщика, после его окна."""
    import time

    from PyQt6.QtCore import QTimer
    from zapret_update import handoff

    hold = handoff.claim()
    if hold is None:
        show()
        return
    _bootstrap_logger.info("Started by the update installer; waiting for its window to close")
    handoff.confirm_ready(hold)
    deadline = time.monotonic() + handoff.MAX_HOLD_S

    def poll() -> None:
        if hold.exists() and time.monotonic() < deadline:
            QTimer.singleShot(100, poll)
            return
        show()

    poll()


def main() -> int:
    # Установщик работает из временного каталога, пока приложение закрыто:
    # ему не нужны ни журнал запуска, ни возврат системного прокси на выходе.
    _ignore_console_interrupt()
    plan_path = _update_plan_argument()
    if plan_path is not None:
        from xray_fluent.updates.installer.entry import main as install_update

        return install_update(plan_path)

    _setup_bootstrap_logging()
    _install_exception_hooks()
    _pin_module_archive()
    _enforce_frozen()

    parser = argparse.ArgumentParser(description="zapret kvn")
    parser.add_argument("--tray", action="store_true", help="start in tray")
    args = parser.parse_args()

    _bootstrap_logger.info("parsed arguments: tray=%s", args.tray)
    _bootstrap_logger.info("Importing Qt and application modules")

    from xray_fluent.diagnostics import qt_message_log

    # До QApplication: фатальное сообщение Qt иначе теряется вместе с процессом.
    qt_log = qt_message_log.install(STARTUP_LOG_DIR, _bootstrap_logger)
    if qt_log is not None:
        _bootstrap_logger.info("Qt message log: %s", qt_log.path)

    from PyQt6.QtCore import QTimer
    from PyQt6.QtGui import QIcon
    from PyQt6.QtWidgets import QApplication, QSystemTrayIcon
    from xray_fluent.constants import APP_ICON_PATH, APP_NAME
    from xray_fluent.ui.main_window import MainWindow
    from xray_fluent.ui.theme import apply_theme
    from xray_fluent.application.startup_service import StartupLoader

    _bootstrap_logger.info("imports_done process_ms=%.0f", since_process_start_ms())
    app = QApplication(sys.argv)
    from xray_fluent.constants import DATA_DIR
    from xray_fluent.network.bootstrap_dns import configure_cache

    # Запомненные адреса VPN-серверов: запас на случай, когда защищённый DNS
    # недоступен, а системный резолвер отвечает «домена нет».
    configure_cache(DATA_DIR / "bootstrap-lkg.json")
    from xray_fluent.network import browser_fetch

    # Прямые запросы (DoH сервера, подписка) — сетевым стеком Chromium из
    # нашего ядра: на проводе это Chrome, а не TLS Python. Процесс ядра
    # поднимается при первом запросе.
    browser_fetch.SERVICE.enable()
    from xray_fluent.ui.fluent_fixes import install_translations

    install_translations(app)
    app.setApplicationName(APP_NAME)
    app.setWindowIcon(QIcon(str(APP_ICON_PATH)))
    # После переезда на новое приложение (последний выпуск Python-версии, «мост»): один экран
    # с выбором — открыть новое приложение или вернуться к этому.
    from xray_fluent.updates import moved_screen

    if moved_screen.offer(app, BASE_DIR) == moved_screen.QUIT:
        _bootstrap_logger.info("Moved to the new application; exiting")
        return 0
    tray_available = QSystemTrayIcon.isSystemTrayAvailable()
    app.setQuitOnLastWindowClosed(not tray_available)

    def prepare_runtime():
        _recover_system_proxy_from_previous_run()
        _sync_packaged_templates()
        _purge_update_leftovers()

    from xray_fluent.diagnostics.gui_stall_watchdog import install_from_environment

    stall_watchdog = install_from_environment(STARTUP_LOG_DIR, parent=app)
    if stall_watchdog is not None:
        _bootstrap_logger.info("GUI stall watchdog enabled: threshold=%.0f ms", stall_watchdog.threshold_ms)

    loader = StartupLoader(app, prepare=prepare_runtime)
    windows = []

    def show_shell(settings, locked):
        if windows:
            return
        apply_theme(settings.theme, settings.accent_color, force=True)
        window = MainWindow(defer_init=True)
        windows.append(window)
        window.initialize(load_state=False)
        window._startup_loader = loader
        window._apply_window_geometry(settings)
        if not (args.tray and tray_available and not locked):
            _show_after_update_window(window.show)
        else:
            _show_after_update_window(lambda: None)
        _bootstrap_logger.info(
            "main shell ready; tray=%s process_ms=%.0f",
            args.tray and tray_available and not locked,
            since_process_start_ms(),
        )

    def loaded(state, history):
        if windows:
            windows[0].complete_initialization(state, history)

    def need_password():
        if windows:
            windows[0]._ask_startup_password()

    def failed(message):
        if not windows:
            from xray_fluent.profiles.models import AppSettings
            show_shell(AppSettings(), True)
        windows[0]._startup_failed(message)

    loader.early.connect(show_shell)
    loader.loaded.connect(loaded)
    loader.password_needed.connect(need_password)
    loader.failed.connect(failed)
    QTimer.singleShot(0, loader.start)
    _bootstrap_logger.info("Entering Qt event loop process_ms=%.0f", since_process_start_ms())
    exit_code = app.exec()
    global _event_loop_exited
    _event_loop_exited = True
    loader.finish_shutdown()
    for window in windows:
        window.finish_background_shutdown()
    _bootstrap_logger.info("Qt event loop exited with code %s", exit_code)
    # Окна разрушаются здесь, пока жив QApplication, а не при финализации
    # интерпретатора в случайном порядке (см. xray_fluent/ui/qt_lifecycle.py).
    from xray_fluent.ui.qt_lifecycle import dispose_all_widgets

    dispose_all_widgets(windows, _bootstrap_logger)
    return exit_code


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except SystemExit:
        raise
    except Exception:
        _bootstrap_logger.exception("Fatal startup error")
        _show_fatal_message_box()
        raise SystemExit(1)
