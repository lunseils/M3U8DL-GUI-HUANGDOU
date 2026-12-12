"""列出某进程主窗口的所有子窗口（WinForms 控件也是子窗口）：类名 / 文字 / 屏幕矩形。

用法：python tools/probe_controls.py <pid> [关键字]
不给关键字就全部打印；给了就只打印文字里含关键字的。
"""
import ctypes
import sys
from ctypes import wintypes

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()

pid = int(sys.argv[1])
needle = sys.argv[2] if len(sys.argv) > 2 else ""

EnumProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
tops = []


def top_cb(hwnd, _):
    wpid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(wpid))
    if wpid.value == pid and user32.IsWindowVisible(hwnd) and user32.GetWindowTextLengthW(hwnd):
        tops.append(hwnd)
    return True


user32.EnumWindows(EnumProc(top_cb), 0)
if not tops:
    print("没有可见顶层窗口")
    raise SystemExit(1)

rows = []


def child_cb(hwnd, _):
    cls = ctypes.create_unicode_buffer(128)
    user32.GetClassNameW(hwnd, cls, 128)
    n = user32.GetWindowTextLengthW(hwnd)
    text = ""
    if n:
        b = ctypes.create_unicode_buffer(n + 1)
        user32.GetWindowTextW(hwnd, b, n + 1)
        text = b.value
    r = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    vis = bool(user32.IsWindowVisible(hwnd))
    rows.append((r.left, r.top, r.right, r.bottom, cls.value, text.replace("\n", " ")[:40], vis))
    return True


user32.EnumChildWindows(tops[0], EnumProc(child_cb), 0)
rows.sort(key=lambda t: (t[1], t[0]))
for left, top, right, bottom, cls, text, vis in rows:
    if needle and needle not in text and needle not in cls:
        continue
    print(f"({left},{top})-({right},{bottom}) {right-left}x{bottom-top} vis={int(vis)} {cls:<28} {text}")
