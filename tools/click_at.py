"""把某进程主窗口提到前台，然后在给定屏幕坐标做一次左键点击。

用法：python tools/click_at.py <pid> <x> <y>
"""
import ctypes
import sys
from ctypes import wintypes

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()
pid, x, y = int(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3])

EnumProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
tops = []


def cb(hwnd, _):
    wpid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(wpid))
    if wpid.value == pid and user32.IsWindowVisible(hwnd) and user32.GetWindowTextLengthW(hwnd):
        tops.append(hwnd)
    return True


user32.EnumWindows(EnumProc(cb), 0)
if not tops:
    print("没有可见窗口")
    raise SystemExit(1)

hwnd = tops[0]
user32.ShowWindow(hwnd, 9)          # SW_RESTORE
user32.SetForegroundWindow(hwnd)
user32.SetCursorPos(x, y)
user32.mouse_event(0x0002, 0, 0, 0, 0)   # LEFTDOWN
user32.mouse_event(0x0004, 0, 0, 0, 0)   # LEFTUP
print(f"clicked ({x},{y}) on hwnd={hwnd}")
