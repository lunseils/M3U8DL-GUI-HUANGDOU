"""把某进程主窗口提到前台，然后按一个键（默认 Esc）。

用法：python tools/key_at.py <pid> [键名]

弹层 / 右键菜单这类「按 Esc 收起」的行为没法用鼠标点出来：
点别处会先关菜单，看不出「只关菜单、不关抽屉」。
键名：esc / enter / tab / down / up / left / right / space。
"""
import ctypes
import sys
from ctypes import wintypes

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()

KEYS = {
    "esc": 0x1B, "enter": 0x0D, "tab": 0x09, "space": 0x20,
    "left": 0x25, "up": 0x26, "right": 0x27, "down": 0x28,
    "keydown": 0x28, "keyup": 0x26, "apps": 0x5D, "f5": 0x74,
}

pid = int(sys.argv[1])
name = (sys.argv[2] if len(sys.argv) > 2 else "esc").lower()
if name not in KEYS:
    print("不认识的键：" + name)
    raise SystemExit(1)
vk = KEYS[name]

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
user32.ShowWindow(hwnd, 9)
user32.SetForegroundWindow(hwnd)
user32.keybd_event(vk, 0, 0, 0)          # key down
user32.keybd_event(vk, 0, 0x0002, 0)     # key up
print(f"key {name} -> hwnd={hwnd}")
