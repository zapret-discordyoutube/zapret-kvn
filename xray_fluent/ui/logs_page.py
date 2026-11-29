from __future__ import annotations

from PyQt6.QtCore import QTimer, pyqtSignal
from PyQt6.QtGui import QFont
from PyQt6.QtWidgets import QHBoxLayout, QVBoxLayout, QWidget
from qfluentwidgets import BodyLabel, CheckBox, PlainTextEdit, PrimaryPushButton, PushButton, SearchLineEdit, SubtitleLabel
from qfluentwidgets import FluentIcon as FIF
from .adaptive_buttons import AdaptiveButtonRow


class LogsPage(QWidget):
    clear_requested = pyqtSignal()
    export_diag_requested = pyqtSignal()
    # «Проверить соединение»: показывать ли имена серверов в журнале и проверять ли все сохранённые серверы (отметки на этот запуск).
    path_test_requested = pyqtSignal(bool, bool)
    path_test_cancel_requested = pyqtSignal()

    def __init__(self, parent: QWidget | None = None):
        super().__init__(parent)
        self.setObjectName("logs")
        self._lines: list[str] = []
        self._pending_lines: list[str] = []
        self._error_lines: list[str] = []
        self._error_records: tuple = ()
        self._error_lines_stale = False
        self._full_refresh_needed = False

        root = QVBoxLayout(self)
        root.setContentsMargins(24, 20, 24, 20)
        root.setSpacing(12)

        root.addWidget(SubtitleLabel("Логи и диагностика", self))

        toolbar = QHBoxLayout()
        self.search = SearchLineEdit(self)
        self.search.setPlaceholderText("Фильтр логов")
        self.clear_btn = PushButton(FIF.BROOM, "Очистить", self)
        self.export_btn = PrimaryPushButton(FIF.SHARE, "Экспорт диагностики", self)

        toolbar.addWidget(self.search, 1)
        self.errors_btn = PushButton(FIF.INFO, "Ошибки ядер", self)
        self.errors_btn.setCheckable(True)
        toolbar.addWidget(self.errors_btn)
        toolbar.addWidget(self.clear_btn)
        toolbar.addWidget(self.export_btn)
        root.addLayout(toolbar)

        # Проверка пути до серверов теми же клиентами, что и подключение; один полный журнал для передачи целиком.
        path_row = QHBoxLayout()
        self.path_test_btn = PushButton(FIF.SYNC, "Проверить соединение", self)
        self.path_test_btn.setToolTip(
            "DNS, TCP и рукопожатие до сохранённых серверов теми же клиентами, что и подключение, 12 попыток на сервер. "
            "Пароли и ключи в журнал не попадают. Для чистого замера выключите VPN.")
        self.path_test_names = CheckBox("Показать имена серверов в журнале", self)
        self.path_test_all = CheckBox("Все сохранённые серверы (по очереди, с паузами 10–20 с)", self)
        self.path_test_all.setToolTip(
            "По умолчанию проверяется один выбранный сервер: пачка одновременных проверок разных серверов выдала бы список подписки.")
        self._path_test_running = False
        path_row.addWidget(self.path_test_btn)
        path_row.addWidget(self.path_test_names)
        path_row.addWidget(self.path_test_all)
        path_row.addStretch(1)
        root.addLayout(path_row)
        # Не хватает места — подписи уходят в подсказки, остаются значки.
        self._toolbar_fit = AdaptiveButtonRow(toolbar, [self.export_btn, self.errors_btn, self.clear_btn])

        root.addWidget(BodyLabel("Логи работы", self))
        self.log_edit = PlainTextEdit(self)
        self.log_edit.setReadOnly(True)
        # Моноширинный шрифт: столбцы времени и уровня в логах ядер выравниваются.
        mono = QFont("Consolas", 10)
        mono.setStyleHint(QFont.StyleHint.Monospace)
        self.log_edit.setFont(mono)
        self.log_edit.document().setMaximumBlockCount(2000)
        root.addWidget(self.log_edit, 1)

        self._refresh_timer = QTimer(self)
        self._refresh_timer.setSingleShot(True)
        self._refresh_timer.setInterval(200)
        self._refresh_timer.timeout.connect(self._flush_updates)

        self.search.textChanged.connect(self._schedule_full_refresh)
        self.errors_btn.toggled.connect(self._schedule_full_refresh)
        self.clear_btn.clicked.connect(self.clear_requested)
        self.export_btn.clicked.connect(self.export_diag_requested)
        self.path_test_btn.clicked.connect(self._on_path_test_clicked)

    def set_path_test_state(self, running: bool, text: str = "") -> None:
        """Пока проверка идёт: кнопка занята и показывает ход («Проверяем: 2 из 6»)."""
        self._path_test_running = running
        self.path_test_names.setEnabled(not running)
        self.path_test_all.setEnabled(not running)
        # Пока идёт проверка, та же кнопка её останавливает: проход по серверам с паузами бывает долгим.
        self.path_test_btn.setText(f"Остановить · {text}" if running and text else "Остановить проверку" if running else "Проверить соединение")

    def _on_path_test_clicked(self) -> None:
        if self._path_test_running:
            self.path_test_cancel_requested.emit()
        else:
            self.path_test_requested.emit(self.path_test_names.isChecked(), self.path_test_all.isChecked())

    def append_line(self, line: str) -> None:
        self._lines.append(line)
        if len(self._lines) > 5000:
            self._lines = self._lines[-5000:]
        self._pending_lines.append(line)
        if self.search.text().strip():
            self._full_refresh_needed = True
        self._schedule_flush()

    def set_lines(self, lines: list[str]) -> None:
        self._lines = list(lines)
        self._pending_lines.clear()
        self._schedule_full_refresh()

    def set_error_records(self, records) -> None:
        # Форматируем лениво — только когда открыта вкладка «Ошибки ядер».
        self._error_records = tuple(records)
        self._error_lines_stale = True
        if self.errors_btn.isChecked():
            self._schedule_full_refresh()

    def _formatted_error_lines(self) -> list[str]:
        if getattr(self, "_error_lines_stale", False):
            self._error_lines = [
                f"[{r.failure.component}][{r.failure.stage}] {r.failure.message}\n"
                f"{r.failure.code}; событий: {r.occurrences}"
                for r in self._error_records
            ]
            self._error_lines_stale = False
        return self._error_lines

    def clear_view(self) -> None:
        self._lines = []
        self._pending_lines.clear()
        self._full_refresh_needed = False
        self._refresh_timer.stop()
        self.log_edit.clear()

    def _schedule_flush(self) -> None:
        if not self._refresh_timer.isActive():
            self._refresh_timer.start()

    def _schedule_full_refresh(self) -> None:
        self._full_refresh_needed = True
        self._schedule_flush()

    def _flush_updates(self) -> None:
        query = self.search.text().strip().lower()
        if self.errors_btn.isChecked():
            self.log_edit.document().setMaximumBlockCount(0)
            self.log_edit.setPlainText("\n\n".join(
                line for line in self._formatted_error_lines() if not query or query in line.lower()
            ))
            self._pending_lines.clear()
            self._full_refresh_needed = False
            return
        self.log_edit.document().setMaximumBlockCount(2000)
        if self._full_refresh_needed or query:
            if not query:
                data = self._lines
            else:
                data = [line for line in self._lines if query in line.lower()]
            self.log_edit.setPlainText("\n".join(data[-2000:]))
        else:
            if self._pending_lines:
                self.log_edit.appendPlainText("\n".join(self._pending_lines))
        self._pending_lines.clear()
        self._full_refresh_needed = False
        vbar = self.log_edit.verticalScrollBar()
        vbar.setValue(vbar.maximum())
