"""Установка Zapret KVN — общим ядром обновления ``zapret_update.apply``.

Порядок шагов, замена файлов с журналом и откат — те же, что у Zapret 2 GUI
(ядро одно на обе программы). Здесь только то, что своё у Zapret KVN: план
прежнего вида (его пишет ещё прежняя версия), журнал ``data/logs/update.log``,
хвост ``startup.log`` упавшего запуска и сообщение об ошибке.
"""

from __future__ import annotations

import faulthandler
import logging
import os
from logging.handlers import RotatingFileHandler
from pathlib import Path

from zapret_update import apply, processes
from zapret_update.apply import Stage, failure_code

from . import bridge
from .plan import InstallPlan

_log = logging.getLogger("xray_fluent.update_installer")

# Файл с короткой причиной неудачи для сервера обновлений (``why``). Его
# читает версия, которая работает после отката (``auto_update.resolve_startup``).
FAILURE_CODE_NAME = "app_update_failure.txt"
BLOCKER_CODE_NAME = "app_update_blocker.txt"
# Подготовленные и вынесенные файлы замены лежат рядом с программой.
STAGE_ROOT_NAME = "app_update"
# Установка дольше этого — стеки всех потоков пишутся в update_stall.log (и потом
# каждые столько же секунд): по ним видно, на чём повисла замена файлов.
STALL_DUMP_AFTER_S = 120
STALL_LOG_NAME = "update_stall.log"
# Столько последних строк startup.log упавшего запуска попадает в update.log.
STARTUP_LOG_TAIL_LINES = 40

Report = apply.Report


def stage_root_for(app_dir: Path) -> Path:
    return app_dir / "data" / "runtime" / STAGE_ROOT_NAME


def setup_logging(app_dir: Path) -> None:
    log_dir = app_dir / "data" / "logs"
    log_dir.mkdir(parents=True, exist_ok=True)
    handler = RotatingFileHandler(log_dir / "update.log", maxBytes=512 * 1024, backupCount=1, encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s  %(levelname)s  %(message)s", datefmt="%Y-%m-%d %H:%M:%S"))
    for logger in (_log, logging.getLogger("zapret_update")):
        if logger.handlers:
            continue
        logger.addHandler(handler)
        logger.setLevel(logging.INFO)
        logger.propagate = False


def rescue_dir() -> str:
    """Каталог страховки замены (``zapret_update.rescue``): в ProgramData, закрыт от записи."""
    if os.name != "nt":
        return ""
    base = os.environ.get("ProgramData") or r"C:\ProgramData"
    return str(Path(base) / "ZapretKVN" / "update-rescue")


def core_plan(plan: InstallPlan) -> apply.ApplyPlan:
    """План ядра из плана Zapret KVN."""
    app_dir = Path(plan.app_dir)
    return apply.ApplyPlan(
        product="Zapret KVN",
        version=plan.version,
        from_version="",
        app_dir=str(app_dir),
        tree_dir=str(plan.source_dir),
        work_dir=str(stage_root_for(app_dir) / plan.work_dir.name),
        app_pid=plan.app_pid,
        app_exe=plan.exe_name,
        restart_args=list(plan.restart_args),
        # data/ — настройки и подписки человека; всё остальное в папке —
        # поставка, и лишнее в ней убирается (как и прежде).
        preserve=["data"],
        remove=None,
        # Свои пресеты человек сохраняет рядом со встроенными: встроенные
        # обновляются, свои не убираются как «лишние».
        keep_files=["zapret/presets"],
        rescue_dir=rescue_dir(),
        failure_file=str(app_dir / "data" / "runtime" / FAILURE_CODE_NAME),
        blocker_file=str(app_dir / "data" / "runtime" / BLOCKER_CODE_NAME),
        error_log=str(app_dir / "data" / "logs" / "update_error.log"),
        hold_file=str(plan.hold_marker),
    )


class KvnHooks(apply.Hooks):
    def before_start(self, plan: apply.ApplyPlan):
        return _startup_log_size(plan)

    def failed_start(self, plan: apply.ApplyPlan, mark, exit_code) -> None:
        _log_startup_tail(plan, int(mark or 0))

    def show_fatal(self, plan: apply.ApplyPlan, details: list[str]) -> None:
        if not processes.IS_WINDOWS:
            return
        try:
            import ctypes

            ctypes.windll.user32.MessageBoxW(
                None,
                "Не удалось завершить обновление и запустить прежнюю версию.\n\n"
                f"Подробности: {Path(plan.app_dir) / 'data' / 'logs' / 'update.log'}",
                "Zapret KVN",
                0x10,
            )
        except Exception:
            _log.exception("Не удалось показать сообщение об ошибке")


class StallDump:
    """Файл дампа стеков; убирается, если установка уложилась и дампа не потребовалось."""

    def __init__(self, handle, path: Path, header_size: int) -> None:
        self.handle = handle
        self.path = path
        self.header_size = header_size


def arm_stall_dump(app_dir: Path) -> StallDump | None:
    """Включить дамп стеков на зависание; вернуть то, что принимает ``disarm_stall_dump``."""

    handle = None
    try:
        log_dir = app_dir / "data" / "logs"
        log_dir.mkdir(parents=True, exist_ok=True)
        path = log_dir / STALL_LOG_NAME
        # Отдельный файл: общий update.log ротируется, а открытый вторым
        # дескриптором он на Windows не переименовался бы.
        handle = open(path, "a", encoding="utf-8")
        handle.write(f"--- установка {os.getpid()}: стеки потоков, если она не закончится за {STALL_DUMP_AFTER_S} с ---\n")
        handle.flush()
        header_size = path.stat().st_size
        faulthandler.dump_traceback_later(STALL_DUMP_AFTER_S, repeat=True, file=handle)
        return StallDump(handle, path, header_size)
    except Exception:  # диагностика не должна мешать установке
        _log.exception("Дамп стеков на зависание не включён")
        if handle is not None:
            # Открытый дескриптор на Windows не даёт ни удалить, ни убрать каталог установки.
            try:
                handle.close()
                path.unlink(missing_ok=True)
            except OSError:
                pass
        return None


def disarm_stall_dump(dump: StallDump | None) -> None:
    try:
        faulthandler.cancel_dump_traceback_later()
    finally:
        if dump is not None:
            try:
                dump.handle.close()
                # Ничего сверх заголовка не записано — установка шла нормально, файл не нужен.
                if dump.path.stat().st_size <= dump.header_size:
                    dump.path.unlink()
            except OSError:
                pass


def run_install(plan: InstallPlan, report: Report | None = None) -> bool:
    """Установить обновление; при любой ошибке вернуть прежнюю версию.

    Сборка-мост после обычной замены файлов ещё переносит человека в новое приложение
    (``bridge.maybe_migrate``): отдельной сделкой, со своим откатом. Окно обновления
    остаётся на экране до её конца, поэтому «готово» от общего ядра придерживается.
    """
    dump = arm_stall_dump(Path(plan.app_dir))
    held: list[float] = []

    def forward(stage, fraction: float) -> None:
        if stage is Stage.DONE:
            held.append(fraction)
        elif report is not None:
            report(stage, fraction)

    snapshot = _attempt_snapshot(Path(plan.app_dir))
    try:
        ok = apply.run_apply(core_plan(plan), KvnHooks(), forward)
        if ok:
            _migrate(plan, report, snapshot)
        if held and report is not None:
            report(Stage.DONE, held[-1])
        return ok
    finally:
        disarm_stall_dump(dump)


def _attempt_snapshot(app_dir: Path) -> bytes | None:
    try:
        return (app_dir / "data" / "runtime" / bridge.ATTEMPT_FILE_NAME).read_bytes()
    except OSError:
        return None


def _migrate(plan: InstallPlan, report: Report | None, snapshot: bytes | None) -> None:
    try:
        state = bridge.maybe_migrate(plan, report, attempt_snapshot=snapshot)
        if state is not None and state.migrated:
            # Python-приложение больше не запустится само, а серверу, раздающему версию по ступеням, нужно
            # узнать, что она дошла: говорим за него.
            bridge.send_arrival_report(plan, state, snapshot)
    except Exception:  # noqa: BLE001 — обычное обновление к этому моменту уже установлено
        _log.exception("Переезд на новое приложение не выполнен")


def _startup_log(plan: apply.ApplyPlan) -> Path:
    return Path(plan.app_dir) / "data" / "logs" / "startup.log"


def _startup_log_size(plan: apply.ApplyPlan) -> int:
    try:
        return _startup_log(plan).stat().st_size
    except OSError:
        return 0


def _log_startup_tail(plan: apply.ApplyPlan, offset: int) -> None:
    """Переписать в update.log то, что упавший запуск успел сказать о себе."""
    try:
        with _startup_log(plan).open("rb") as stream:
            size = stream.seek(0, os.SEEK_END)
            # Журнал короче отметки — значит, его сменила ротация: он весь новый.
            start = offset if offset <= size else 0
            stream.seek(max(start, size - 64 * 1024))
            text = stream.read().decode("utf-8", "replace")
    except OSError:
        text = ""
    lines = [line for line in text.splitlines() if line.strip()][-STARTUP_LOG_TAIL_LINES:]
    if not lines:
        _log.error("В startup.log этот запуск не оставил ни строки: процесс не дошёл до журнала")
        return
    _log.error("Последние строки startup.log этого запуска:\n%s", "\n".join(lines))


__all__ = ["FAILURE_CODE_NAME", "Stage", "core_plan", "failure_code", "run_install", "setup_logging", "stage_root_for"]
