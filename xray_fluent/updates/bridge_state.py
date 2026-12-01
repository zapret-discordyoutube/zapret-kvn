"""Мост на новое приложение: что осталось на диске после попытки.

Последний выпуск Python-версии (мост) ставит рядом новое приложение Zapret KVN
(C#) и передаёт ему работу. Итог попытки пишется сюда, в ``data/runtime``:
каталог ``data`` переживает замену файлов, поэтому его видят и сам мост, и
Python-приложение при следующем запуске.

Файл читают три места:

* установщик (``installer/bridge.py``) — не пробовать переезд дважды для одной
  версии и не уговаривать того, кто вернулся сам;
* экран «Zapret KVN переехал в новое приложение» (``moved_screen``);
* автозапуск (``platform/windows/startup.repair``): после переезда он не должен
  включать задание Python-версии обратно.
"""

from __future__ import annotations

import json
import logging
import os
import re
import time
from dataclasses import asdict, dataclass, field
from pathlib import Path

_log = logging.getLogger(__name__)

STATE_FILE_NAME = "bridge_state.json"
# Короткий код, который уходит серверу в отчёте клиента: тот же вид, что у
# причин обновления (``auto_update.WHY_RE``).
CODE_RE = re.compile(r"\A[a-z][a-z0-9]{0,15}\Z")

# Итог попытки.
MIGRATED = "migrated"  # новое приложение поставлено, подтвердило себя и работает
ROLLED_BACK = "rolledback"  # не вышло, всё возвращено, Python-приложение работает как прежде
SKIPPED = "skipped"  # до установки выяснилось, что переезжать нельзя (ничего не менялось)
RETURNED = "returned"  # человек сам вернулся на Python-версию кнопкой экрана

# Коды причин (до 16 знаков, строчные латинские буквы и цифры).
CODE_MIGRATED = "bmig"
CODE_OS = "bos"  # Windows старше 10 1809 или не x64
CODE_DISK = "bdisk"  # мало места на диске
CODE_FILES = "bfiles"  # в сборке нет установщика нового приложения или его описания
CODE_HASH = "bhash"  # сумма установщика не совпала с подписанной
CODE_DIR = "bdir"  # папка нового приложения совпала с папкой этого или лежит в ней
CODE_NEWER = "bnewer"  # у человека уже стоит новое приложение не старше нашего
CODE_SETUP = "bsetup"  # установщик вернул ошибку, не отработал вовремя или не положил файлы
CODE_START = "bstart"  # новое приложение не запустилось или упало сразу
CODE_NOCONFIRM = "bnoconf"  # новое приложение не подтвердило себя за 3 минуты
CODE_OTHER = "bother"  # любой другой сбой


@dataclass
class BridgeState:
    """Запись о переезде. ``attempted_version`` — версия моста, при которой была попытка."""

    outcome: str = ""
    code: str = ""
    detail: str = ""
    attempted_version: str = ""
    next_version: str = ""
    next_root: str = ""
    next_exe: str = ""
    # Задание автозапуска Python-версии было включено до переезда: после
    # возврата его включают обратно, а новому приложению автозапуск ставят,
    # только если он стоял.
    autostart_was_on: bool = False
    # Задание автозапуска нового приложения создал мост (его снимают при откате и возврате).
    next_task_made: bool = False
    # Новое приложение поставил мост с нуля (а не обновил готовую установку).
    fresh_install: bool = False
    at: float = 0.0
    # Итог ещё не сообщён серверу в отчёте клиента.
    reported: bool = False
    extra: dict = field(default_factory=dict)

    @property
    def migrated(self) -> bool:
        return self.outcome == MIGRATED

    def to_dict(self) -> dict:
        return asdict(self)


def state_path(app_dir: Path | str) -> Path:
    return Path(app_dir) / "data" / "runtime" / STATE_FILE_NAME


def load(app_dir: Path | str) -> BridgeState | None:
    try:
        data = json.loads(state_path(app_dir).read_text(encoding="utf-8"))
        known = set(BridgeState.__dataclass_fields__)
        state = BridgeState(**{key: value for key, value in data.items() if key in known})
        if not isinstance(state.extra, dict):
            state.extra = {}
        return state
    except FileNotFoundError:
        return None
    except (OSError, ValueError, TypeError):
        _log.warning("Запись о переезде не читается, пропускаем", exc_info=True)
        return None


def save(app_dir: Path | str, state: BridgeState) -> None:
    path = state_path(app_dir)
    path.parent.mkdir(parents=True, exist_ok=True)
    state.at = state.at or time.time()
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(state.to_dict(), ensure_ascii=False, indent=1), encoding="utf-8")
    os.replace(temporary, path)


def moved_away(app_dir: Path | str) -> bool:
    """Приложение переехало и человек не возвращался: Python-версия не должна сама ставить себе автозапуск."""
    state = load(app_dir)
    return state is not None and state.migrated


def already_tried(app_dir: Path | str, bridge_version: str) -> BridgeState | None:
    """Запись, из-за которой переезд для ``bridge_version`` не повторяется; иначе None.

    Одна версия моста пробует переезд один раз. Вернувшийся сам не получает
    уговоров ни при какой версии: это его выбор.
    """
    state = load(app_dir)
    if state is None:
        return None
    if state.outcome == RETURNED:
        return state
    if state.attempted_version == bridge_version and state.outcome in (MIGRATED, ROLLED_BACK, SKIPPED):
        return state
    return None


def report_params(app_dir: Path | str) -> dict[str, str]:
    """Что добавить в отчёт серверу обновлений: ``{"bridge": код}``; пусто, если сообщать нечего."""
    state = load(app_dir)
    if state is None or state.reported or not CODE_RE.fullmatch(state.code or ""):
        return {}
    return {"bridge": state.code}


def mark_reported(app_dir: Path | str) -> None:
    state = load(app_dir)
    if state is None or state.reported:
        return
    state.reported = True
    try:
        save(app_dir, state)
    except OSError:
        _log.warning("Не удалось отметить отчёт о переезде отправленным", exc_info=True)


__all__ = [
    "BridgeState",
    "CODE_RE",
    "MIGRATED",
    "RETURNED",
    "ROLLED_BACK",
    "SKIPPED",
    "already_tried",
    "load",
    "mark_reported",
    "moved_away",
    "report_params",
    "save",
    "state_path",
]
