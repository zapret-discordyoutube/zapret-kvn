"""Экран «Zapret KVN переехал в новое приложение».

Показывается при запуске Python-приложения после переезда: мост
(``installer/bridge``) поставил новое приложение, а это осталось на диске как
путь назад. Два выхода, третьего нет:

* «Открыть новое приложение» — запускается новое, это закрывается;
* «Вернуться к этому приложению» — автозапуск Python-версии включается
  обратно, автозапуск нового приложения убирается, новое закрывается; это
  приложение продолжает запуск и больше экран не показывает.

Крестик окна и Esc — то же, что «Открыть новое приложение»: ничего само не
возвращается.
"""

from __future__ import annotations

import logging
from pathlib import Path

from . import bridge_state as bs

_log = logging.getLogger(__name__)

CONTINUE = "continue"  # продолжить запуск этого (Python) приложения
QUIT = "quit"  # этот процесс закрывается: открыто новое приложение

TITLE = "Zapret KVN переехал в новое приложение"
TEXT = (
    "Zapret KVN теперь работает в новом приложении, оно уже установлено.\n\n"
    "Ваши серверы и настройки новое приложение предложит перенести при первом запуске; "
    "ничего из этого приложения не удалено.\n\n"
    "Это приложение остаётся на диске: если новое вам не подходит, вернитесь к нему."
)
OPEN_NEW = "Открыть новое приложение"
RETURN_BACK = "Вернуться к этому приложению"


def pending(app_dir: Path | str) -> bs.BridgeState | None:
    """Запись о переезде, если экран надо показать; иначе None."""
    state = bs.load(app_dir)
    return state if state is not None and state.migrated else None


def open_new_app(state: bs.BridgeState, host=None) -> bool:
    """Запустить новое приложение (если оно ещё не работает). True — оно запущено или уже было."""
    from .installer import bridge

    host = host or bridge.Host()
    exe = Path(state.next_exe)
    root = Path(state.next_root) if state.next_root else exe.parent
    if host.running_under(root):
        return True
    try:
        host.start([str(exe)], root)
    except OSError:
        _log.exception("Новое приложение не запустилось из %s", exe)
        return False
    return True


def return_to_python(app_dir: Path | str, state: bs.BridgeState, host=None) -> None:
    """Вернуться: автозапуск Python-версии — обратно, автозапуск нового — прочь, новое приложение закрыть."""
    from .installer import bridge

    host = host or bridge.Host()
    root = Path(state.next_root) if state.next_root else Path(state.next_exe).parent
    try:
        if root.is_dir():
            host.stop_under(root)
    except Exception:  # noqa: BLE001
        _log.exception("Новое приложение не закрылось")
    try:
        bridge.delete_next_task(host)
    except Exception:  # noqa: BLE001
        _log.exception("Автозапуск нового приложения не убран")
    if state.autostart_was_on:
        try:
            from ..platform.windows import startup

            startup.enable()
        except Exception:  # noqa: BLE001
            _log.exception("Автозапуск Python-версии не включён")
    state.outcome, state.code, state.next_task_made = bs.RETURNED, "breturn", False
    state.at = 0.0
    bs.save(app_dir, state)


def offer(app, app_dir: Path | str, host=None) -> str:
    """Показать экран, если он нужен. ``QUIT`` — процессу пора закрыться."""
    from .installer import bridge

    try:
        bridge.recover_interrupted(Path(app_dir), host)
    except Exception:  # noqa: BLE001
        _log.exception("Недоведённый переезд не исправлен")
    state = pending(app_dir)
    if state is None:
        return CONTINUE
    if not Path(state.next_exe).is_file():
        # Новое приложение удалили: тащить человека на пустое место нельзя.
        _log.info("Нового приложения нет на месте (%s): остаёмся в этом", state.next_exe)
        return_to_python(app_dir, state, host)
        return CONTINUE
    from PyQt6.QtWidgets import QMessageBox

    box = QMessageBox()
    box.setIcon(QMessageBox.Icon.Information)
    box.setWindowTitle("Zapret KVN")
    box.setText(f"<b>{TITLE}</b>")
    box.setInformativeText(TEXT)
    open_button = box.addButton(OPEN_NEW, QMessageBox.ButtonRole.AcceptRole)
    back_button = box.addButton(RETURN_BACK, QMessageBox.ButtonRole.RejectRole)
    box.setDefaultButton(open_button)
    box.setEscapeButton(open_button)
    box.exec()
    if box.clickedButton() is back_button:
        return_to_python(app_dir, state, host)
        return CONTINUE
    if open_new_app(state, host):
        return QUIT
    # Новое приложение не открылось: человека не запираем снаружи, Python-приложение продолжает работать.
    return CONTINUE


__all__ = ["CONTINUE", "QUIT", "offer", "open_new_app", "pending", "return_to_python"]
