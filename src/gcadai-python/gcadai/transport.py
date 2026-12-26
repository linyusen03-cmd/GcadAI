"""Non-COM, byte-mode Windows named pipes with a single deadline per round trip."""

import _winapi
import ctypes as ct
import math
import os
import re
import struct
import time
from ctypes import wintypes as wt
from dataclasses import dataclass

MAX_FRAME = 16 * 1024 * 1024
_PIPE_ROOT = "\\\\.\\pipe\\"
_KERNEL = ct.WinDLL("kernel32", use_last_error=True)
_SECURITY_IDENTIFICATION = 0x00110000  # SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION
_PID = _KERNEL.GetNamedPipeServerProcessId
_PID.argtypes = [wt.HANDLE, ct.POINTER(wt.ULONG)]
_PID.restype = wt.BOOL
_SESSION = _KERNEL.ProcessIdToSessionId
_SESSION.argtypes = [wt.DWORD, ct.POINTER(wt.DWORD)]
_SESSION.restype = wt.BOOL


class TransportError(Exception):
    """No retry is attempted. The request may have reached the CAD host."""

    def __init__(self, message, request_id=None, session_id=None):
        self.request_id = request_id
        self.session_id = session_id
        super().__init__(message)


def _session(pid):
    session = wt.DWORD()
    if not _SESSION(pid, ct.byref(session)):
        raise ct.WinError(ct.get_last_error())
    return session.value


@dataclass(frozen=True)
class Endpoint:
    pid: int
    session_id: str
    test: bool = False

    @property
    def path(self):
        if not isinstance(self.pid, int) or self.pid <= 0 or not re.fullmatch(r"[0-9a-f]{32}", self.session_id):
            raise ValueError("无效的管道标识。")
        prefix = "GcadAITest" if self.test else "GcadAI"
        return f"{_PIPE_ROOT}{prefix}.v2.{_session(os.getpid())}.{self.pid}.{self.session_id}"


def endpoints(*, test=False):
    """List matching pipe names for this Windows session. No CAD process enumeration."""
    prefix = "GcadAITest" if test else "GcadAI"
    pattern = re.compile(rf"{prefix}\.v2\.{_session(os.getpid())}\.([1-9][0-9]*)\.([0-9a-f]{{32}})")
    return [
        Endpoint(int(m[1]), m[2], test)
        for name in sorted(os.listdir(_PIPE_ROOT))
        if (m := pattern.fullmatch(name))
    ]


def _wait(operation, error, until):
    try:
        if error == _winapi.ERROR_IO_PENDING:
            ms = math.ceil(max(0, until - time.monotonic()) * 1000)
            if not ms or _winapi.WaitForSingleObject(operation.event, ms) != _winapi.WAIT_OBJECT_0:
                raise TimeoutError("等待管道超时。")
    except BaseException:
        operation.cancel()
        operation.GetOverlappedResult(True)
        raise
    transferred, error = operation.GetOverlappedResult(True)
    if error:
        raise ct.WinError(error)
    if not transferred:
        raise EOFError("管道已关闭。")
    return transferred


def _read(handle, size, until):
    result = bytearray()
    while len(result) < size:
        op, error = _winapi.ReadFile(handle, size - len(result), overlapped=True)
        count = _wait(op, error, until)
        result.extend(op.getbuffer()[:count])
    return bytes(result)


class Pipe:
    def __init__(self, endpoint):
        self.endpoint = endpoint
        self._handle = None

    def _open(self, until):
        if self._handle is not None:
            return
        # The server may still be recycling a disconnected instance. No bytes
        # have been sent yet. A failure after CreateFile must never retry a write.
        while True:
            try:
                handle = _winapi.CreateFile(
                    self.endpoint.path, _winapi.GENERIC_READ | _winapi.GENERIC_WRITE, 0, 0,
                    _winapi.OPEN_EXISTING, _winapi.FILE_FLAG_OVERLAPPED | _SECURITY_IDENTIFICATION, 0,
                )
                break
            except OSError as exc:
                remaining = until - time.monotonic()
                if exc.winerror != 231 or remaining <= 0:  # ERROR_PIPE_BUSY
                    raise
                time.sleep(min(0.025, remaining))
        try:
            actual = wt.ULONG()
            if not _PID(handle, ct.byref(actual)):
                raise ct.WinError(ct.get_last_error())
            if actual.value != self.endpoint.pid or _session(actual.value) != _session(os.getpid()):
                raise OSError("管道服务进程或登录会话不符。")
        except BaseException:
            _winapi.CloseHandle(handle)
            raise
        self._handle = handle

    def exchange(self, body, timeout):
        if not 0 < len(body) <= MAX_FRAME:
            raise ValueError("请求大小超出 16 MiB 上限。")
        if not 0 < timeout <= 3600:
            raise ValueError("超时范围为 0 至 3600 秒，不含 0。")
        until = time.monotonic() + timeout
        self._open(until)
        try:
            frame = struct.pack("<I", len(body)) + body
            op, error = _winapi.WriteFile(self._handle, frame, overlapped=True)
            if _wait(op, error, until) != len(frame):
                raise OSError("管道写入不完整。")
            size, = struct.unpack("<I", _read(self._handle, 4, until))
            if not 0 < size <= MAX_FRAME:
                raise OSError("无效的响应长度。")
            return _read(self._handle, size, until)
        except BaseException:
            self.close()
            raise

    def close(self):
        if self._handle is not None:
            handle, self._handle = self._handle, None
            _winapi.CloseHandle(handle)
