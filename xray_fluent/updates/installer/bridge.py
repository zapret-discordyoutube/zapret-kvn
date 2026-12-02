"""Переезд на новое приложение: последний шаг последнего выпуска Python-версии.

Сборка-мост везёт рядом со своими файлами подписанный установщик нового
приложения Zapret KVN (``bridge/ZapretKVN-Setup-<версия>.exe`` и описание
``bridge/bridge.json``: версия, размер, SHA-256). Оба файла входят в
подписанный список выпуска, как любые файлы сборки, и приходят обычным
обновлением, поэтому сети при установке не нужно.

Порядок. Сначала установщик ядра ``zapret_update.apply`` заменяет файлы и
проверяет, что сама сборка-мост запускается. Только после этого, отдельной
сделкой, идёт переезд (``maybe_migrate``):

1. проверка машины, ничего не меняя: Windows 10 1809+ x64, место на диске,
   сумма установщика из описания; не прошла — переезда нет, Python-версия
   остаётся как есть (итог ``skipped``);
2. Python-приложение закрывается; автозапуск Python-версии выключается (автозапуском
   нового приложения владеет оно само: переносит настройку при импорте);
3. установщик нового приложения работает тихо в свою папку
   ``%LOCALAPPDATA%\\Programs\\Zapret KVN`` (``/S /DIR=… /NODESKTOP``);
4. новому приложению пишется подсказка ``import-from-python.json`` (где данные
   Python-версии) и запись «обновление применено», по которой оно через
   несколько секунд жизни само пишет файл ``ok`` (так же, как после обычного
   файлового обновления);
5. новое приложение запускается, мост ждёт ``update\\ok`` не дольше 3 минут.

Любой сбой после шага 2 откатывает всё: автозапуск возвращается как был,
созданное мостом убирается, Python-приложение запускается как прежде. Папка
Python-версии никогда не удаляется — это путь назад. Для одной версии моста
попытка одна: итог записан в ``bridge_state`` и повтора нет.

Модуль ничего не знает про Qt. Всё, что он делает с системой, идёт через
``Host``: настоящая реализация — для Windows, на проверках подставляется своя.
"""

from __future__ import annotations

import hashlib
import json
import logging
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass
from enum import Enum
from pathlib import Path
from typing import Callable
from xml.etree import ElementTree

from zapret_update import apply, handoff, processes

from .. import bridge_state as bs
from .plan import InstallPlan

_log = logging.getLogger("xray_fluent.update_installer")

BRIDGE_DIR_NAME = "bridge"
DESCRIPTOR_NAME = "bridge.json"
DESCRIPTOR_SCHEMA = 1

PYTHON_TASK_NAME = "ZapretKVN Autostart"
NEXT_TASK_NAME = "ZapretKVN Next Autostart"  # так называет своё задание новое приложение
ATTEMPT_FILE_NAME = "app_update_attempt.json"
NEXT_ROOT_NAME = "Zapret KVN"
NEXT_EXE_NAME = "ZapretKVN.exe"  # пусковой файл в корне установки нового приложения
NEXT_APP_DATA_NAME = "ZapretKVN-next"  # %APPDATA%\ZapretKVN-next — данные нового приложения
UNINSTALL_KEY = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN"

MIN_WINDOWS_BUILD = 17763  # Windows 10 1809
SETUP_TIMEOUT_S = 10 * 60.0
CONFIRM_WAIT_S = 3 * 60.0
# Пока новое приложение вообще не видно в процессах, ждать три минуты нечего.
NO_PROCESS_GRACE_S = 75.0
STOP_WAIT_S = 30.0
UNINSTALL_TIMEOUT_S = 2 * 60.0
# Свободного места нужно сверх размера установщика: распакованная программа
# заметно больше него, а замеры на машине сборки добавляют запас.
DISK_FACTOR = 3
DISK_MARGIN_BYTES = 512 * 1024 * 1024
POLL_S = 1.0


class BridgeStage(Enum):
    """Шаг окна обновления, которого нет у общего ядра."""

    MIGRATE = "migrate"


Report = Callable[[object, float], None]


class BridgeError(Exception):
    """Сбой переезда; ``code`` — короткая причина для отчёта серверу."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


class Skip(Exception):
    """Переезд невозможен ещё до первого изменения на машине."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


# ── описание сборки-моста ──────────────────────────────────────────────


@dataclass(frozen=True)
class Descriptor:
    version: str  # «0.9.1»: так называет себя установщик (Major.Minor.Build)
    assembly: str  # «0.9.1.0»: версия, под которой новое приложение пишет подтверждение (три или четыре числа)
    setup: str  # имя файла установщика в папке bridge
    size: int
    sha256: str

    @property
    def version_key(self) -> tuple[int, ...]:
        return version_key(self.version)


def version_key(text: str) -> tuple[int, ...]:
    parts = []
    for item in str(text).strip().lstrip("vV").split("."):
        digits = "".join(ch for ch in item if ch.isdigit())
        parts.append(int(digits) if digits else 0)
    return tuple(parts)


def bridge_dir(app_dir: Path) -> Path:
    return Path(app_dir) / BRIDGE_DIR_NAME


def read_descriptor(app_dir: Path) -> Descriptor | None:
    """None — это обычная сборка без моста. Битое описание — ``BridgeError``."""
    path = bridge_dir(app_dir) / DESCRIPTOR_NAME
    if not path.is_file():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if int(data.get("schema", 0)) != DESCRIPTOR_SCHEMA:
            raise ValueError("неизвестная схема описания")
        descriptor = Descriptor(
            version=str(data["version"]),
            assembly=str(data["assembly"]),
            setup=str(data["setup"]),
            size=int(data["size"]),
            sha256=str(data["sha256"]).lower(),
        )
    except (OSError, ValueError, KeyError, TypeError) as error:
        raise Skip(bs.CODE_FILES, f"описание моста не читается: {error}") from error
    if (
        not descriptor.version
        or not descriptor.assembly
        or "/" in descriptor.setup
        or "\\" in descriptor.setup
        or not descriptor.setup.lower().endswith(".exe")
        or descriptor.size <= 0
        or len(descriptor.sha256) != 64
    ):
        raise Skip(bs.CODE_FILES, "описание моста неполное")
    return descriptor


def file_sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for chunk in iter(lambda: stream.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


# ── система ────────────────────────────────────────────────────────────


class Host:
    """Всё, что мост делает с Windows. Настоящая реализация; на проверках подменяется."""

    IS_WINDOWS = sys.platform == "win32"

    def windows_build(self) -> int:
        if not self.IS_WINDOWS:
            return 0
        return int(getattr(sys.getwindowsversion(), "build", 0))

    def is_x64(self) -> bool:
        import platform

        return platform.machine().lower() in ("amd64", "x86_64")

    def free_bytes(self, path: Path) -> int:
        probe = Path(path)
        while not probe.exists() and probe.parent != probe:
            probe = probe.parent
        return shutil.disk_usage(probe).free

    def local_app_data(self) -> Path:
        return Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local")

    def roaming_app_data(self) -> Path:
        return Path(os.environ.get("APPDATA") or Path.home() / "AppData" / "Roaming")

    def existing_install(self) -> tuple[Path, str] | None:
        """Папка и версия нового приложения, уже поставленного человеком (по записи установщика)."""
        if not self.IS_WINDOWS:
            return None
        import winreg

        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, UNINSTALL_KEY) as key:
                location = str(winreg.QueryValueEx(key, "InstallLocation")[0] or "").strip().rstrip("\\")
                version = str(winreg.QueryValueEx(key, "DisplayVersion")[0] or "").strip()
        except OSError:
            return None
        if len(location) > 3 and (Path(location) / NEXT_EXE_NAME).is_file():
            return Path(location), version
        return None

    def run(self, command: list[str], *, timeout: float, cwd: Path | None = None) -> int:
        """Выполнить команду без окна и дождаться; ``subprocess.TimeoutExpired`` — не уложилась."""
        completed = subprocess.run(
            command,
            cwd=str(cwd) if cwd else None,
            env=processes.clean_environment(),
            timeout=timeout,
            creationflags=processes.CREATE_NO_WINDOW if self.IS_WINDOWS else 0,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        return completed.returncode

    def schtasks(self, *arguments: str) -> tuple[int, str]:
        from ...platform.windows.subprocess_utils import CREATE_NO_WINDOW, result_output_text, run_text

        result = run_text(["schtasks", *arguments], timeout=30.0, creationflags=CREATE_NO_WINDOW)
        return result.returncode, result_output_text(result)

    def current_user(self) -> str:
        from ...platform.windows import startup

        return startup._current_user()

    def start(self, command: list[str], cwd: Path, env: dict[str, str] | None = None):
        return processes.start_detached(command, cwd=cwd, env=env)

    def stop_under(self, root: Path) -> list[str]:
        return processes.stop_processes_under(root, STOP_WAIT_S)

    def running_under(self, root: Path) -> list[tuple[int, str]]:
        return processes.processes_under(root)

    def clock(self) -> float:
        return time.monotonic()

    def sleep(self, seconds: float) -> None:
        time.sleep(seconds)


# ── задания автозапуска ────────────────────────────────────────────────


def python_task_state(host: Host) -> tuple[bool, bool]:
    """(задание есть, оно включено): по XML задания, он не зависит от языка Windows."""
    code, text = host.schtasks("/Query", "/TN", PYTHON_TASK_NAME, "/XML")
    if code != 0:
        return False, False
    # В объявлении XML стоит UTF-16, а текст уже разобран: ElementTree со строкой и объявлением не работает.
    body = re.sub(r"\A\s*(?:\ufeff)?\s*<\?xml[^>]*\?>", "", text, count=1)
    try:
        root = ElementTree.fromstring(body.strip())
    except ElementTree.ParseError:
        return True, True
    for element in root.iter():
        if element.tag.endswith("}Settings") or element.tag == "Settings":
            for child in element:
                if child.tag.split("}")[-1] == "Enabled":
                    return True, (child.text or "").strip().lower() != "false"
    return True, True


def set_python_task(host: Host, enabled: bool) -> None:
    code, text = host.schtasks("/Change", "/TN", PYTHON_TASK_NAME, "/ENABLE" if enabled else "/DISABLE")
    if code != 0:
        raise BridgeError(bs.CODE_OTHER, f"задание автозапуска Python-версии не переключено: {text.strip()[:200]}")


def delete_next_task(host: Host) -> None:
    host.schtasks("/Delete", "/TN", NEXT_TASK_NAME, "/F")


# ── файлы нового приложения ────────────────────────────────────────────


def next_data_dir(host: Host, root: Path) -> Path:
    """Где новое приложение держит данные: как ``AppPaths.Discover`` — ``<корень>\\data``, если папка есть."""
    inside = Path(root) / "data"
    return inside if inside.is_dir() else host.roaming_app_data() / NEXT_APP_DATA_NAME


def write_hint(data_dir: Path, python_data: Path) -> None:
    data_dir.mkdir(parents=True, exist_ok=True)
    (data_dir / "import-from-python.json").write_text(
        json.dumps({"data": str(python_data)}, ensure_ascii=False), encoding="utf-8"
    )


def write_swapped_journal(root: Path, assembly: str) -> None:
    """Запись «обновление применено, ждём подтверждения»: по ней новое приложение само напишет ``ok``.

    Формат — как у ``AppSwap.Write`` нового приложения (ключи журнала и файл ``ok``).
    """
    update = Path(root) / "update"
    update.mkdir(parents=True, exist_ok=True)
    (update / "ok").unlink(missing_ok=True)
    payload = {"phase": "swapped", "version": assembly, "attempts": 0, "bad_version": "", "apply_at": ""}
    (update / "journal.json").write_text(json.dumps(payload, indent=2), encoding="utf-8")


def same_version(left: str, right: str) -> bool:
    """«0.9.1» и «0.9.1.0» — одна версия: у нового приложения она пишется то тремя, то четырьмя числами."""

    def trimmed(text: str) -> tuple[int, ...]:
        parts = list(version_key(text))
        while len(parts) > 3 and parts[-1] == 0:
            parts.pop()
        return tuple(parts)

    return bool(str(left).strip()) and trimmed(left) == trimmed(right)


def confirmation(root: Path) -> str:
    try:
        return (Path(root) / "update" / "ok").read_text(encoding="utf-8").strip()
    except OSError:
        return ""


# ── переезд ────────────────────────────────────────────────────────────


class Migration:
    def __init__(
        self,
        plan: InstallPlan,
        descriptor: Descriptor,
        host: Host,
        report: Report | None = None,
        attempt_snapshot: bytes | None = None,
    ) -> None:
        # Запись о попытке обновления (``app_update_attempt.json``) прочла и стёрла проверочно запущенная сборка-мост;
        # снимок, снятый до замены файлов, нужен, чтобы вернуть её при откате (тогда прежнее приложение скажет серверу «дошла»).
        self.attempt_snapshot = attempt_snapshot
        self.plan = plan
        self.descriptor = descriptor
        self.host = host
        self.report = report or (lambda stage, fraction: None)
        self.app_dir = Path(plan.app_dir)
        self.state = bs.BridgeState(attempted_version=plan.version, next_version=descriptor.version)
        self._undo: list[tuple[str, Callable[[], None]]] = []

    # шаги ---------------------------------------------------------------

    def _progress(self, fraction: float) -> None:
        try:
            self.report(BridgeStage.MIGRATE, fraction)
        except Exception:
            _log.exception("Окно обновления не приняло ход переезда")

    def target_dir(self) -> tuple[Path, bool]:
        """Папка нового приложения и признак «ставим с нуля»."""
        existing = self.host.existing_install()
        if existing is not None:
            folder, version = existing
            if version and version_key(version) >= self.descriptor.version_key:
                raise Skip(bs.CODE_NEWER, f"новое приложение {version} уже стоит в {folder}")
            return folder, False
        return self.host.local_app_data() / "Programs" / NEXT_ROOT_NAME, True

    def preflight(self) -> tuple[Path, bool, Path]:
        """Проверки без единого изменения. Возвращает папку, признак «с нуля» и путь установщика."""
        build = self.host.windows_build()
        if build < MIN_WINDOWS_BUILD or not self.host.is_x64():
            raise Skip(bs.CODE_OS, f"Windows сборки {build}, нужна {MIN_WINDOWS_BUILD}+ x64")
        setup = bridge_dir(self.app_dir) / self.descriptor.setup
        if not setup.is_file() or setup.stat().st_size != self.descriptor.size:
            raise Skip(bs.CODE_FILES, f"установщик {self.descriptor.setup} не лежит рядом или другого размера")
        target, fresh = self.target_dir()
        resolved = os.path.normcase(os.path.abspath(str(target)))
        python = os.path.normcase(os.path.abspath(str(self.app_dir)))
        if resolved == python or resolved.startswith(python + os.sep) or python.startswith(resolved + os.sep):
            raise Skip(bs.CODE_DIR, f"папка нового приложения {target} совпала с папкой этого")
        needed = self.descriptor.size * DISK_FACTOR + DISK_MARGIN_BYTES
        free = self.host.free_bytes(target)
        if free < needed:
            raise Skip(bs.CODE_DISK, f"свободно {free // (1 << 20)} МБ, нужно {needed // (1 << 20)} МБ")
        if file_sha256(setup) != self.descriptor.sha256:
            raise Skip(bs.CODE_HASH, "SHA-256 установщика не совпал с описанием в подписанной сборке")
        return target, fresh, setup

    def run(self) -> bs.BridgeState:
        self._progress(0.0)
        try:
            target, fresh, setup = self.preflight()
        except Skip as skip:
            _log.warning("Переезд не нужен или невозможен: %s (%s)", skip, skip.code)
            self.state.outcome, self.state.code, self.state.detail = bs.SKIPPED, skip.code, str(skip)
            bs.save(self.app_dir, self.state)
            return self.state

        python_exists, python_on = python_task_state(self.host)
        self.state.autostart_was_on = bool(python_exists and python_on)
        self.state.fresh_install = fresh
        self.state.next_root = str(target)
        self.state.next_exe = str(target / NEXT_EXE_NAME)
        # Запись до первого изменения: оборвётся установщик на середине — следующий запуск
        # Python-версии найдёт «inprogress» и вернёт автозапуск (recover_interrupted).
        self.state.outcome = "inprogress"
        bs.save(self.app_dir, self.state)
        try:
            self._transaction(target, fresh, setup, python_exists, python_on)
        except Exception as error:  # noqa: BLE001 — любой сбой откатывается
            code = error.code if isinstance(error, (BridgeError, Skip)) else bs.CODE_OTHER
            _log.exception("Переезд не удался (%s): %s", code, error)
            self._rollback(code, str(error))
        else:
            self.state.outcome, self.state.code, self.state.detail = bs.MIGRATED, bs.CODE_MIGRATED, ""
            self.state.at = time.time()
            bs.save(self.app_dir, self.state)
            _log.info("Новое приложение %s работает: %s", self.descriptor.version, target)
        return self.state

    def _transaction(self, target: Path, fresh: bool, setup: Path, python_exists: bool, python_on: bool) -> None:
        host = self.host
        # 1. Python-приложение, которое сборка-мост только что проверочно запустила, закрывается.
        self._progress(0.05)
        survivors = host.stop_under(self.app_dir)
        if survivors:
            raise BridgeError(bs.CODE_OTHER, "Python-приложение не закрылось: " + "; ".join(survivors[:3]))

        # 2. Автозапуск Python-версии выключается (задание остаётся, его можно включить обратно).
        if python_exists and python_on:
            set_python_task(host, False)
            self._undo.append(("автозапуск Python-версии", lambda: set_python_task(host, True)))

        # 3. Установщик нового приложения.
        self._progress(0.15)
        command = [str(setup), "/S", f"/DIR={target}", "/NODESKTOP"]
        self._undo.append(("новое приложение", lambda: self._remove_next(target, fresh)))
        try:
            code = host.run(command, timeout=SETUP_TIMEOUT_S, cwd=setup.parent)
        except subprocess.TimeoutExpired as error:
            raise BridgeError(bs.CODE_SETUP, f"установщик не уложился в {SETUP_TIMEOUT_S:.0f} с") from error
        except OSError as error:
            raise BridgeError(bs.CODE_SETUP, f"установщик не запустился: {error}") from error
        self.state.extra["setup_exit"] = code
        if code != 0:
            raise BridgeError(bs.CODE_SETUP, f"установщик вернул код {code}")
        launcher = target / NEXT_EXE_NAME
        if not launcher.is_file() or not (target / "app" / NEXT_EXE_NAME).is_file():
            raise BridgeError(bs.CODE_SETUP, "после установщика нет программы нового приложения")
        self._progress(0.6)

        # 4. Подсказка для импорта и запись «ждём подтверждения».
        python_data = self.app_dir / "data"
        data_dir = next_data_dir(host, target)
        hint = data_dir / "import-from-python.json"
        before = hint.read_bytes() if hint.is_file() else None
        write_hint(data_dir, python_data)
        self._undo.append(("подсказка импорта", lambda: self._restore_file(hint, before)))
        journal = target / "update" / "journal.json"
        journal_before = journal.read_bytes() if journal.is_file() else None
        write_swapped_journal(target, self.descriptor.assembly)
        self._undo.append(("запись обновления", lambda: self._restore_journal(journal, journal_before, target / "update" / "ok")))

        # 4b. Автозапуск: у нового приложения «запускать при входе» по умолчанию выключено, а перенос настроек
        # человек запускает сам (одно предложение при первом запуске). Если автозапуск стоял у Python-версии,
        # новое приложение получает его в своём первом файле настроек: само приложение создаёт и сверяет задание.
        settings = data_dir / "settings.json"
        if self.state.autostart_was_on and not settings.exists():
            settings.write_text(json.dumps({"LaunchOnStartup": True}), encoding="utf-8")
            self._undo.append(("начальные настройки нового приложения", lambda: settings.unlink(missing_ok=True)))

        # 5. Задание автозапуска мост не создаёт: им владеет само приложение («ZapretKVN Next
        # Autostart» оно ставит и сверяет при каждом запуске по настройке LaunchOnStartup). Задание, которое оно успеет создать до сбоя, откат убирает.
        self._undo.append(("автозапуск нового приложения", lambda: delete_next_task(host)))

        # 6. Запуск и ожидание подтверждения. Без ``--tray``: окно с предложением перенести данные должно
        # быть видно — после этого человек решает, нужен ли новому приложению автозапуск.
        self._progress(0.7)
        start = [str(launcher)]
        try:
            process = host.start(start, target)
        except OSError as error:
            raise BridgeError(bs.CODE_START, f"новое приложение не запустилось: {error}") from error
        self._undo.append(("запущенное новое приложение", lambda: host.stop_under(target)))
        self._wait_confirmed(target, process)

    def _wait_confirmed(self, target: Path, process) -> None:
        host = self.host
        started = host.clock()
        while True:
            elapsed = host.clock() - started
            if same_version(confirmation(target), self.descriptor.assembly):
                return
            if elapsed >= CONFIRM_WAIT_S:
                raise BridgeError(bs.CODE_NOCONFIRM, f"новое приложение не подтвердило себя за {CONFIRM_WAIT_S:.0f} с")
            if elapsed >= NO_PROCESS_GRACE_S and not host.running_under(target):
                raise BridgeError(bs.CODE_START, "новое приложение не работает и не подтвердило себя")
            self._progress(0.7 + 0.28 * min(1.0, elapsed / CONFIRM_WAIT_S))
            host.sleep(POLL_S)

    # откат --------------------------------------------------------------

    @staticmethod
    def _restore_file(path: Path, before: bytes | None) -> None:
        if before is None:
            path.unlink(missing_ok=True)
        else:
            path.write_bytes(before)

    @staticmethod
    def _restore_journal(journal: Path, before: bytes | None, ok: Path) -> None:
        ok.unlink(missing_ok=True)
        if before is None:
            journal.unlink(missing_ok=True)
        else:
            journal.write_bytes(before)

    def _remove_next(self, target: Path, fresh: bool) -> None:
        """Убрать то, что поставил мост. Готовую установку человека не трогаем: она остаётся как была до сбоя."""
        self.host.stop_under(target)
        if not fresh:
            return
        launcher = target / NEXT_EXE_NAME
        if launcher.is_file():
            try:
                self.host.run([str(launcher), "--uninstall", "--silent"], timeout=UNINSTALL_TIMEOUT_S, cwd=target.parent)
            except (subprocess.TimeoutExpired, OSError):
                _log.warning("Удаление нового приложения не завершилось, папка остаётся", exc_info=True)

    def _rollback(self, code: str, detail: str) -> None:
        for name, action in reversed(self._undo):
            try:
                action()
                _log.info("Откат: %s — готово", name)
            except Exception:  # noqa: BLE001 — откат идёт до конца
                _log.exception("Откат: %s — не удалось", name)
        self._undo.clear()
        self.state.outcome, self.state.code, self.state.detail = bs.ROLLED_BACK, code, detail[:300]
        self.state.next_task_made = False
        self.state.at = time.time()
        bs.save(self.app_dir, self.state)
        self._restart_python()

    def _restart_python(self) -> None:
        """Python-приложение запускается как прежде (так же, как после отката обычного обновления)."""
        exe = self.app_dir / self.plan.exe_name
        if not exe.is_file():
            return
        if self.attempt_snapshot is not None:
            try:
                path = self.app_dir / "data" / "runtime" / ATTEMPT_FILE_NAME
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(self.attempt_snapshot)
            except OSError:
                _log.warning("Запись о попытке обновления не возвращена", exc_info=True)
        try:
            command = [str(exe), *self.plan.restart_args]
            hold = handoff.arm(self.plan.hold_marker)
            process = self.host.start(command, self.app_dir, hold)
            started = self.host.clock()
            while self.host.clock() - started < apply.OLD_VERSION_READY_WAIT_S:
                if process.poll() is not None or handoff.is_ready(self.plan.hold_marker):
                    break
                self.host.sleep(0.1)
        except OSError:
            _log.exception("Не удалось запустить Python-приложение после отката переезда")


def maybe_migrate(
    plan: InstallPlan,
    report: Report | None = None,
    host: Host | None = None,
    attempt_snapshot: bytes | None = None,
) -> bs.BridgeState | None:
    """Переезд, если эта сборка — мост. Никогда не бросает: итог — запись ``bridge_state``.

    None — это не мост, или переезд для этой версии уже пробовали, или человек вернулся сам.
    """
    app_dir = Path(plan.app_dir)
    host = host or Host()
    try:
        descriptor = read_descriptor(app_dir)
    except Skip as skip:
        state = bs.BridgeState(
            outcome=bs.SKIPPED, code=skip.code, detail=str(skip), attempted_version=plan.version
        )
        bs.save(app_dir, state)
        return state
    if descriptor is None:
        return None
    previous = bs.already_tried(app_dir, plan.version)
    if previous is not None:
        _log.info("Переезд уже пробовали (%s, %s): повтора нет", previous.outcome, previous.code)
        return None
    try:
        return Migration(plan, descriptor, host, report, attempt_snapshot).run()
    except Exception:  # noqa: BLE001
        _log.exception("Переезд завершился непредвиденной ошибкой")
        return None


# ── отчёт серверу ─────────────────────────────────────────────────────


def arrival_params(
    plan: InstallPlan, state: bs.BridgeState, attempt_snapshot: bytes | None = None, now: float | None = None
) -> dict[str, str]:
    """Что сказать серверу обновлений: «версия дошла» (как после обычного обновления) и итог моста.

    Без этого сервер, раздающий версию по ступеням, не увидел бы ни одной дошедшей программы: после
    переезда Python-приложение больше не запускается и само «дошла» не скажет.
    """
    from ..auto_update import _success_report, load_attempt

    params: dict[str, str] = {}
    record = None
    if attempt_snapshot is not None:
        with tempfile.TemporaryDirectory(prefix="zapretkvn_attempt_") as folder:
            copy = Path(folder) / ATTEMPT_FILE_NAME
            copy.write_bytes(attempt_snapshot)
            record = load_attempt(copy)
    if record is not None and record.version == plan.version:
        params.update(_success_report(record, plan.version, time.time() if now is None else now) or {})
    if bs.CODE_RE.fullmatch(state.code or ""):
        params["bridge"] = state.code
    return params


def send_arrival_report(
    plan: InstallPlan, state: bs.BridgeState, attempt_snapshot: bytes | None = None, attempts: int = 3
) -> bool:
    """Один короткий вопрос серверу с отчётом; не вышло — отчёт остаётся на Python-приложение.

    Возвращает True, если сервер ответил. Ничего не бросает.
    """
    from urllib.parse import urlencode

    try:
        params = arrival_params(plan, state, attempt_snapshot)
        if not params:
            return False
        from ..release_watch import CHANNEL, WAIT_URL, _ask_server

        query = urlencode({"channel": CHANNEL, "known": plan.version, "hold": "0", "run": "0", **params})
        for number in range(attempts):
            try:
                _ask_server(f"{WAIT_URL}?{query}", 20.0)
            except Exception as error:  # noqa: BLE001 — сеть может быть закрыта: отчёт не повод падать
                _log.info("Отчёт серверу не ушёл (попытка %d из %d): %s", number + 1, attempts, error)
                time.sleep(3.0)
                continue
            state.reported = True
            bs.save(plan.app_dir, state)
            return True
    except Exception:  # noqa: BLE001
        _log.exception("Отчёт серверу не собран")
    return False


# ── восстановление после обрыва ────────────────────────────────────────


def recover_interrupted(app_dir: Path, host: Host | None = None) -> bool:
    """Установщик моста оборвался посередине (выключили питание, убили процесс).

    Автозапуск Python-версии возвращается, созданное задание нового приложения
    убирается, итог записывается как откат с кодом ``bcrash``. True — что-то
    пришлось чинить. Зовётся на старте Python-приложения.
    """
    state = bs.load(app_dir)
    if state is None or state.outcome != "inprogress":
        return False
    host = host or Host()
    try:
        if state.autostart_was_on:
            set_python_task(host, True)
    except Exception:  # noqa: BLE001
        _log.exception("Автозапуск Python-версии не возвращён")
    try:
        if state.next_task_made:
            delete_next_task(host)
    except Exception:  # noqa: BLE001
        _log.exception("Автозапуск нового приложения не убран")
    state.outcome, state.code = bs.ROLLED_BACK, "bcrash"
    state.detail = "переезд оборвался посередине"
    state.next_task_made = False
    state.reported = False
    bs.save(app_dir, state)
    return True


__all__ = [
    "BridgeError",
    "BridgeStage",
    "Descriptor",
    "Host",
    "Migration",
    "Skip",
    "maybe_migrate",
    "read_descriptor",
    "recover_interrupted",
    "send_arrival_report",
]
