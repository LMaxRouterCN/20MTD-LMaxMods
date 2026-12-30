import ctypes, ctypes.wintypes as wt, sys, time, os
# 在独立的 Windows 桌面（不可见、不抢当前桌面焦点）上启动进程。
# 用法: python hidden_desktop_launch.py <exe> <workdir> <desktop_name> [extra args...]
exe, workdir, desktop = sys.argv[1], sys.argv[2], sys.argv[3]
extra = sys.argv[4:]
user32 = ctypes.windll.user32
kernel32 = ctypes.windll.kernel32

GENERIC_ALL = 0x10000000
DESKTOP_READOBJECTS = 0x0001
DESKTOP_CREATEWINDOW = 0x0002
DESKTOP_CREATEMENU = 0x0004
DESKTOP_HOOKCONTROL = 0x0008
DESKTOP_JOURNALRECORD = 0x0010
DESKTOP_JOURNALPLAYBACK = 0x0020
DESKTOP_ENUMERATE = 0x0040
DESKTOP_WRITEOBJECTS = 0x0080
DESKTOP_SWITCHDESKTOP = 0x0100
# Win32 桌面对象还需要窗口站访问权限；直接给完全访问掩码通常也可用
access = 0x000F01FF | 0x01FF

user32.CreateDesktopW.restype = wt.HANDLE
user32.CreateDesktopW.argtypes = [wt.LPCWSTR, wt.LPCWSTR, ctypes.c_void_p, wt.DWORD, wt.DWORD, ctypes.c_void_p]
hd = user32.CreateDesktopW(desktop, None, None, 0, access, None)
if not hd:
    print('CreateDesktopW failed', kernel32.GetLastError())
    sys.exit(2)

class STARTUPINFOW(ctypes.Structure):
    _fields_ = [('cb', wt.DWORD), ('lpReserved', wt.LPWSTR), ('lpDesktop', wt.LPWSTR), ('lpTitle', wt.LPWSTR),
                ('dwX', wt.DWORD), ('dwY', wt.DWORD), ('dwXSize', wt.DWORD), ('dwYSize', wt.DWORD),
                ('dwXCountChars', wt.DWORD), ('dwYCountChars', wt.DWORD), ('dwFillAttribute', wt.DWORD),
                ('dwFlags', wt.DWORD), ('wShowWindow', wt.WORD), ('cbReserved2', wt.WORD),
                ('lpReserved2', ctypes.c_void_p), ('hStdInput', wt.HANDLE), ('hStdOutput', wt.HANDLE), ('hStdError', wt.HANDLE)]

class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [('hProcess', wt.HANDLE), ('hThread', wt.HANDLE), ('dwProcessId', wt.DWORD), ('dwThreadId', wt.DWORD)]

si = STARTUPINFOW()
si.cb = ctypes.sizeof(si)
si.lpDesktop = desktop
pi = PROCESS_INFORMATION()
cmd = '"' + exe + '"' + ((' ' + ' '.join(extra)) if extra else '')
create_flags = 0x00000010  # CREATE_NEW_CONSOLE
kernel32.CreateProcessW.argtypes = [wt.LPCWSTR, wt.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, wt.BOOL, wt.DWORD, ctypes.c_void_p, wt.LPCWSTR, ctypes.POINTER(STARTUPINFOW), ctypes.POINTER(PROCESS_INFORMATION)]
buf = ctypes.create_unicode_buffer(cmd)
ok = kernel32.CreateProcessW(exe, buf, None, None, False, create_flags, None, workdir, ctypes.byref(si), ctypes.byref(pi))
if not ok:
    print('CreateProcessW failed', kernel32.GetLastError())
    sys.exit(3)
print('started pid', pi.dwProcessId, 'desktop', desktop)
