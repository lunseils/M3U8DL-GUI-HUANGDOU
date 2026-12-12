"""按进程 PID 截它主窗口的图（ctypes + Pillow，不依赖 pywin32）。

用法：python tools/shot_window.py <pid> <out.png> [--client]
"""
import ctypes
import sys
from ctypes import wintypes

from PIL import ImageGrab

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()

pid = int(sys.argv[1])
out = sys.argv[2]
client_only = "--client" in sys.argv

EnumProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
found = []


def cb(hwnd, _):
    wpid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(wpid))
    if wpid.value == pid and user32.IsWindowVisible(hwnd):
        length = user32.GetWindowTextLengthW(hwnd)
        if length:
            buf = ctypes.create_unicode_buffer(length + 1)
            user32.GetWindowTextW(hwnd, buf, length + 1)
            found.append((hwnd, buf.value))
    return True


user32.EnumWindows(EnumProc(cb), 0)
if not found:
    print("没有可见窗口")
    raise SystemExit(1)

for hwnd, title in found:
    print(f"hwnd={hwnd} title={title}")

hwnd, title = found[0]
rect = wintypes.RECT()
if client_only:
    user32.GetClientRect(hwnd, ctypes.byref(rect))
    pt = wintypes.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(pt))
    box = (pt.x, pt.y, pt.x + rect.right, pt.y + rect.bottom)
else:
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    box = (rect.left, rect.top, rect.right, rect.bottom)

print(f"box={box}")
img = ImageGrab.grab(bbox=box, all_screens=True)
img.save(out)
print(f"saved {out} {img.size}")
