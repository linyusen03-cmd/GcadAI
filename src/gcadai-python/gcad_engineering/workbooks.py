"""Shared read-only XLSX checks. No macros, external link updates or formula execution."""

from __future__ import annotations

import hashlib
import zipfile
from contextlib import contextmanager
from pathlib import Path

from openpyxl import load_workbook

LIMIT = 512 * 1024 * 1024


def digest(path: Path) -> str:
    path = Path(path)
    if path.stat().st_size > LIMIT:
        raise ValueError("工作簿大于 512 MiB，请按工作表拆分")
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


@contextmanager
def readonly_xlsx(path: Path):
    path = Path(path)
    if path.suffix.lower() != ".xlsx" or path.stat().st_size > LIMIT or not zipfile.is_zipfile(path):
        raise ValueError("只接受不超过 512 MiB 的 xlsx 工作簿")
    with zipfile.ZipFile(path) as z:
        if len(z.infolist()) > 5000 or sum(info.file_size for info in z.infolist()) > LIMIT:
            raise ValueError("工作簿展开后过大，请按工作表分批")
    book = load_workbook(path, read_only=True, data_only=False, keep_links=False)
    try:
        yield book
    finally:
        book.close()
