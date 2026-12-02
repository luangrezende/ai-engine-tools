---
name: desktop-apps
description: "Desktop apps: Avalonia, WPF, WinUI, MVVM, Windows tray, IPC, background processes, virtualization, accessibility and packaging. Use when building a .NET desktop app."
---

# desktop-apps

Essentials:
- MVVM with CommunityToolkit.Mvvm; the ViewModel holds no control references.
- UI thread only for UI; I/O and CPU in a Task with the result dispatched (Dispatcher.UIThread).
- Virtualize large lists; update in batches, never item by item in a loop.
- Background process separate from the window when the task must outlive closing it; IPC over a named pipe restricted to the user.
- Tray: closing minimizes to the tray when configured; Exit really quits.

References (open only what you need):
- [avalonia wpf](references/avalonia-wpf.md)
- [windows integration](references/windows-integration.md)
