using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace WorkLibrary.App;

/// <summary>
/// Hosts the actual Windows Shell IContextMenu, including installed in-process handlers.
/// The Windows 11 classic menu is used; this class does not build a substitute WPF menu.
/// Screen coordinates are physical pixels (Window.PointToScreen also returns these).
/// </summary>
public static class ShellContextMenu
{
    public static void Show(Window owner, IReadOnlyList<string> fullPaths, Point? screenPoint = null)
        => ShowCore(owner, fullPaths, screenPoint, null);

    /// <summary>A native Rename verb needs the containing application to provide its editor.</summary>
    public static void Show(Window owner, IReadOnlyList<string> fullPaths, Point? screenPoint, Action renameRequested)
        => ShowCore(owner, fullPaths, screenPoint, renameRequested ?? throw new ArgumentNullException(nameof(renameRequested)));

    private static void ShowCore(Window owner, IReadOnlyList<string> fullPaths, Point? screenPoint, Action? renameRequested)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(fullPaths);
        if (!owner.Dispatcher.CheckAccess())
        {
            var captured = fullPaths.ToArray();
            owner.Dispatcher.Invoke(() => ShowCore(owner, captured, screenPoint, renameRequested));
            return;
        }
        RequireSta();
        using var session = new MenuSession(owner, fullPaths);
        var flags = Native.CMF_ITEMMENU | (renameRequested is null ? 0 : Native.CMF_CANRENAME);
        if (Native.KeyDown(Native.VK_SHIFT)) flags |= Native.CMF_EXTENDEDVERBS;
        session.Populate(flags);
        var point = screenPoint.HasValue
            ? new NativePoint(checked((int)Math.Round(screenPoint.Value.X)), checked((int)Math.Round(screenPoint.Value.Y)))
            : Native.CursorPosition();
        Native.SetForegroundWindow(session.OwnerHandle);
        uint command;
        try
        {
            command = Native.TrackPopupMenuEx(session.MenuHandle, Native.TPM_RETURNCOMMAND | Native.TPM_RIGHTBUTTON,
                point.X, point.Y, session.OwnerHandle, IntPtr.Zero);
        }
        finally
        {
            // Required by TrackPopupMenu for dismissal behavior when the owner is brought
            // to the foreground, including right-clicking another window afterwards.
            Native.PostMessage(session.OwnerHandle, 0, IntPtr.Zero, IntPtr.Zero);
        }
        if (command == 0) return;
        if (command < Native.FirstCommand || command > Native.LastCommand) throw new InvalidOperationException("Windows 返回了无效的菜单命令。");
        if (renameRequested is not null && session.CanonicalVerb(command).Equals("rename", StringComparison.OrdinalIgnoreCase))
        {
            renameRequested();
            return;
        }
        session.Invoke(command, point);
    }

    /// <summary>Enumerates the native menu without displaying it or invoking any command.</summary>
    public static IReadOnlyList<string> Inspect(Window owner, IReadOnlyList<string> fullPaths)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(fullPaths);
        if (!owner.Dispatcher.CheckAccess())
        {
            var captured = fullPaths.ToArray();
            return owner.Dispatcher.Invoke(() => Inspect(owner, captured));
        }
        RequireSta();
        using var session = new MenuSession(owner, fullPaths);
        session.Populate(Native.CMF_ITEMMENU | Native.CMF_CANRENAME | Native.CMF_SYNCCASCADEMENU);
        var labels = new List<string>();
        session.ReadLabels(session.MenuHandle, "", 0, labels, new HashSet<IntPtr>());
        return labels;
    }

    private static void RequireSta()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Windows 文件菜单必须在窗口的 STA 线程中打开。");
    }

    private sealed class MenuSession : IDisposable
    {
        private readonly List<IntPtr> _pidls = [];
        private IShellFolder? _parent;
        private IContextMenu? _context;
        private IContextMenu2? _context2;
        private IContextMenu3? _context3;
        private readonly HwndSource _source;
        private bool _hookAdded;
        private string? _workingDirectory;
        public IntPtr OwnerHandle { get; }
        public IntPtr MenuHandle { get; private set; }

        public MenuSession(Window owner, IReadOnlyList<string> paths)
        {
            OwnerHandle = new WindowInteropHelper(owner).EnsureHandle();
            _source = HwndSource.FromHwnd(OwnerHandle) ?? throw new InvalidOperationException("无法获取窗口句柄。");
            try
            {
                if (paths.Count == 0) throw new ArgumentException("请选择文件或文件夹。", nameof(paths));
                var fullPaths = paths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var full in fullPaths)
                {
                    if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("文件或文件夹已不存在，无法打开 Windows 菜单。", full);
                    var parsed = Native.SHParseDisplayName(full, IntPtr.Zero, out var pidl, 0, out _);
                    if (pidl != IntPtr.Zero) _pidls.Add(pidl);
                    CheckHr(parsed, "Windows 无法识别选中的文件或文件夹。");
                    if (pidl == IntPtr.Zero) throw new InvalidOperationException("Windows 未返回文件标识。");
                }
                var firstParent = Path.GetDirectoryName(fullPaths[0]);
                var sameParent = fullPaths.All(path => string.Equals(Path.GetDirectoryName(path), firstParent, StringComparison.OrdinalIgnoreCase));
                var iidFolder = typeof(IShellFolder).GUID;
                var iidMenu = typeof(IContextMenu).GUID;
                if (sameParent)
                {
                    _workingDirectory = firstParent;
                    CheckHr(Native.SHBindToParent(_pidls[0], ref iidFolder, out _parent, out _), "无法连接文件所属的 Windows 文件夹。");
                    var children = _pidls.Select(Native.ILFindLastID).ToArray();
                    var obtained = _parent.GetUIObjectOf(OwnerHandle, checked((uint)children.Length), children, ref iidMenu, IntPtr.Zero, out var contextPointer);
                    try { CheckHr(obtained, "无法加载 Windows 文件菜单。"); _context = (IContextMenu)Marshal.GetObjectForIUnknown(contextPointer); }
                    finally { if (contextPointer != IntPtr.Zero) Marshal.Release(contextPointer); }
                }
                else
                {
                    // Absolute PIDLs are relative to Desktop, the common Shell namespace
                    // root. SHCreateDefaultContextMenu supports their multi-level children.
                    // This is the native merged selection used for cross-folder results.
                    CheckHr(Native.SHGetDesktopFolder(out _parent), "无法连接 Windows 桌面命名空间。");
                    var parentPointer = Marshal.GetComInterfaceForObject(_parent, typeof(IShellFolder));
                    var array = IntPtr.Zero;
                    var association = IntPtr.Zero;
                    try
                    {
                        array = Marshal.AllocCoTaskMem(checked(IntPtr.Size * _pidls.Count));
                        // Desktop's default associations are not a file-type association.
                        // For a homogeneous cross-folder selection reuse the actual item's
                        // shell association, so .txt/WPS/other installed handlers are loaded.
                        var allDirectories = fullPaths.All(Directory.Exists);
                        var allFiles = fullPaths.All(File.Exists);
                        static bool IsDriveRoot(string path) => string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase);
                        if (allDirectories && fullPaths.All(path => IsDriveRoot(path) == IsDriveRoot(fullPaths[0])) || allFiles && fullPaths.All(path => Path.GetExtension(path).Equals(Path.GetExtension(fullPaths[0]), StringComparison.OrdinalIgnoreCase)))
                        {
                            IShellFolder? firstFolder = null;
                            try
                            {
                                CheckHr(Native.SHBindToParent(_pidls[0], ref iidFolder, out firstFolder, out var firstChild), "无法连接文件类型关联。");
                                var iidAssociations = new Guid("C46CA590-3C3F-11D2-BEE6-0000F805CA57");
                                var associated = firstFolder.GetUIObjectOf(OwnerHandle, 1, [firstChild], ref iidAssociations, IntPtr.Zero, out association);
                                if (associated < 0 && association != IntPtr.Zero) { Marshal.Release(association); association = IntPtr.Zero; }
                            }
                            finally { if (firstFolder is not null) Marshal.FinalReleaseComObject(firstFolder); }
                        }
                        if (association == IntPtr.Zero)
                        {
                            // Heterogeneous results share the native global filesystem
                            // associations, rather than Desktop/Drive-specific commands.
                            // Windows still builds the menu and loads matching extensions.
                            var common = new List<AssociationElement>();
                            if (allFiles) common.Add(new() { Class = 9 }); // ASSOCCLASS_STAR
                            common.Add(new() { Class = 2, Name = "AllFilesystemObjects" }); // ASSOCCLASS_PROGID_STR
                            var iidAssociations = new Guid("C46CA590-3C3F-11D2-BEE6-0000F805CA57");
                            CheckHr(Native.AssocCreateForClasses(common.ToArray(), checked((uint)common.Count), ref iidAssociations, out association), "无法加载所选资料共同适用的 Windows 菜单扩展。");
                        }
                        for (var i = 0; i < _pidls.Count; i++) Marshal.WriteIntPtr(array, i * IntPtr.Size, _pidls[i]);
                        var definition = new DefaultContextMenu
                        {
                            Window = OwnerHandle,
                            ShellFolder = parentPointer,
                            Count = checked((uint)_pidls.Count),
                            Children = array,
                            Association = association
                        };
                        CheckHr(Native.SHCreateDefaultContextMenu(ref definition, ref iidMenu, out _context), "无法加载跨文件夹的 Windows 文件菜单。");
                    }
                    finally { if (association != IntPtr.Zero) Marshal.Release(association); Marshal.FreeCoTaskMem(array); Marshal.Release(parentPointer); }
                }
                _context3 = _context as IContextMenu3;
                _context2 = _context as IContextMenu2;
                MenuHandle = Native.CreatePopupMenu();
                if (MenuHandle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建 Windows 菜单。");
                _source.AddHook(WindowHook);
                _hookAdded = true;
            }
            catch { Dispose(); throw; }
        }

        public void Populate(uint flags)
        {
            CheckHr(_context!.QueryContextMenu(MenuHandle, 0, Native.FirstCommand, Native.LastCommand, flags), "Windows 菜单扩展加载失败。");
            if (Native.GetMenuItemCount(MenuHandle) <= 0) throw new InvalidOperationException("Windows 未提供此选择的文件菜单。");
        }

        private IntPtr WindowHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Owner-drawn third-party menus, lazy cascades and keyboard accelerators all
            // depend on forwarding the real window messages to the shell interfaces.
            if (message is not (Native.WM_INITMENUPOPUP or Native.WM_UNINITMENUPOPUP or Native.WM_DRAWITEM or Native.WM_MEASUREITEM or Native.WM_MENUCHAR)) return IntPtr.Zero;
            if ((message is Native.WM_DRAWITEM or Native.WM_MEASUREITEM) && wParam != IntPtr.Zero) return IntPtr.Zero;
            if (_context3 is not null)
            {
                var hr = _context3.HandleMenuMsg2((uint)message, wParam, lParam, out var result);
                if (hr == 0) { handled = true; return result; }
            }
            if (_context2 is not null && message != Native.WM_MENUCHAR)
            {
                if (_context2.HandleMenuMsg((uint)message, wParam, lParam) == 0) { handled = true; return IntPtr.Zero; }
            }
            return IntPtr.Zero;
        }

        public string CanonicalVerb(uint command)
        {
            var buffer = Marshal.AllocCoTaskMem(512);
            try
            {
                for (var i = 0; i < 256; i++) Marshal.WriteInt16(buffer, i * 2, 0);
                var hr = _context!.GetCommandString(new UIntPtr(command - Native.FirstCommand), 4, IntPtr.Zero, buffer, 256);
                return hr >= 0 ? (Marshal.PtrToStringUni(buffer, 256) ?? "").Split('\0')[0] : "";
            }
            finally { Marshal.FreeCoTaskMem(buffer); }
        }

        public void Invoke(uint command, NativePoint point)
        {
            var directoryUnicode = _workingDirectory is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(_workingDirectory);
            var directoryAnsi = _workingDirectory is null ? IntPtr.Zero : Marshal.StringToCoTaskMemAnsi(_workingDirectory);
            try
            {
                var offset = new IntPtr(checked((int)(command - Native.FirstCommand)));
                var info = new InvokeCommandInfo
                {
                    Size = checked((uint)Marshal.SizeOf<InvokeCommandInfo>()),
                    Mask = Native.CMIC_MASK_UNICODE | Native.CMIC_MASK_PTINVOKE,
                    Owner = OwnerHandle,
                    Verb = offset,
                    VerbUnicode = offset,
                    Directory = directoryAnsi,
                    DirectoryUnicode = directoryUnicode,
                    Show = 1,
                    Point = point
                };
                if (Native.KeyDown(Native.VK_SHIFT)) info.Mask |= Native.CMIC_MASK_SHIFT_DOWN;
                if (Native.KeyDown(Native.VK_CONTROL)) info.Mask |= Native.CMIC_MASK_CONTROL_DOWN;
                CheckHr(_context!.InvokeCommand(ref info), "Windows 文件菜单命令未完成。");
            }
            finally { Marshal.FreeCoTaskMem(directoryUnicode); Marshal.FreeCoTaskMem(directoryAnsi); }
        }

        public void ReadLabels(IntPtr menu, string prefix, int depth, List<string> labels, HashSet<IntPtr> visited)
        {
            if (depth > 5 || labels.Count >= 512 || !visited.Add(menu)) return;
            var count = Native.GetMenuItemCount(menu);
            for (var i = 0; i < count && labels.Count < 512; i++)
            {
                var buffer = new StringBuilder(1024);
                Native.GetMenuString(menu, checked((uint)i), buffer, buffer.Capacity, 0x400);
                var label = buffer.ToString().Replace("&&", "\0").Replace("&", "").Replace("\0", "&");
                var combined = label.Length == 0 ? prefix : prefix + label;
                if (label.Length > 0) labels.Add(combined);
                var submenu = Native.GetSubMenu(menu, i);
                if (submenu == IntPtr.Zero) continue;
                if (_context3 is not null) _context3.HandleMenuMsg2(Native.WM_INITMENUPOPUP, submenu, new IntPtr(i), out _);
                else _context2?.HandleMenuMsg(Native.WM_INITMENUPOPUP, submenu, new IntPtr(i));
                ReadLabels(submenu, combined + " > ", depth + 1, labels, visited);
                if (_context3 is not null) _context3.HandleMenuMsg2(Native.WM_UNINITMENUPOPUP, submenu, IntPtr.Zero, out _);
                else _context2?.HandleMenuMsg(Native.WM_UNINITMENUPOPUP, submenu, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            try
            {
                if (_hookAdded) { if (!_source.IsDisposed) _source.RemoveHook(WindowHook); _hookAdded = false; }
            }
            finally
            {
                if (MenuHandle != IntPtr.Zero) { Native.DestroyMenu(MenuHandle); MenuHandle = IntPtr.Zero; }
                // Interface casts share the context RCW. Release it once, after removing
                // hooks and destroying the menu; keep parent/PIDL lifetime until that point.
                _context2 = null; _context3 = null;
                try { if (_context is not null) { Marshal.FinalReleaseComObject(_context); _context = null; } }
                finally
                {
                    try { if (_parent is not null) { Marshal.FinalReleaseComObject(_parent); _parent = null; } }
                    finally
                    {
                        foreach (var pidl in _pidls) Marshal.FreeCoTaskMem(pidl);
                        _pidls.Clear();
                    }
                }
            }
        }
    }

    private static void CheckHr(int hr, string message)
    {
        if (hr < 0) throw new COMException(message + $" (0x{hr:X8})", hr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DefaultContextMenu
    {
        public IntPtr Window, Callback, FolderPidl, ShellFolder;
        public uint Count;
        public IntPtr Children, Association;
        public uint KeyCount;
        public IntPtr Keys;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AssociationElement
    {
        public uint Class;
        public IntPtr Key;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeCommandInfo
    {
        public uint Size, Mask;
        public IntPtr Owner, Verb, Parameters, Directory;
        public int Show;
        public uint HotKey;
        public IntPtr Icon, Title, VerbUnicode, ParametersUnicode, DirectoryUnicode, TitleUnicode;
        public NativePoint Point;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr owner, IntPtr bindContext, [MarshalAs(UnmanagedType.LPWStr)] string name, ref uint eaten, out IntPtr pidl, ref uint attributes);
        [PreserveSig] int EnumObjects(IntPtr owner, uint flags, out IntPtr enumerator);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr bindContext, ref Guid iid, out IntPtr result);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr bindContext, ref Guid iid, out IntPtr result);
        [PreserveSig] int CompareIDs(IntPtr flags, IntPtr left, IntPtr right);
        [PreserveSig] int CreateViewObject(IntPtr owner, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(IntPtr owner, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] pidls, ref Guid iid, IntPtr reserved, out IntPtr menu);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr owner, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr result);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeCommandInfo command);
        [PreserveSig] int GetCommandString(UIntPtr command, uint flags, IntPtr reserved, IntPtr buffer, uint maxCharacters);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeCommandInfo command);
        [PreserveSig] int GetCommandString(UIntPtr command, uint flags, IntPtr reserved, IntPtr buffer, uint maxCharacters);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeCommandInfo command);
        [PreserveSig] int GetCommandString(UIntPtr command, uint flags, IntPtr reserved, IntPtr buffer, uint maxCharacters);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    private static class Native
    {
        internal const uint FirstCommand = 1, LastCommand = 0x7FFF;
        internal const uint CMF_CANRENAME = 0x10, CMF_ITEMMENU = 0x80, CMF_EXTENDEDVERBS = 0x100, CMF_SYNCCASCADEMENU = 0x1000;
        internal const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCOMMAND = 0x100;
        internal const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_SHIFT_DOWN = 0x10000000, CMIC_MASK_CONTROL_DOWN = 0x40000000;
        internal const int VK_SHIFT = 0x10, VK_CONTROL = 0x11;
        internal const int WM_DRAWITEM = 0x2B, WM_MEASUREITEM = 0x2C, WM_INITMENUPOPUP = 0x117, WM_MENUCHAR = 0x120, WM_UNINITMENUPOPUP = 0x125;
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint attributes, out uint returnedAttributes);
        [DllImport("shell32.dll")]
        internal static extern int SHBindToParent(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder parent, out IntPtr child);
        [DllImport("shell32.dll")]
        internal static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("shell32.dll")]
        internal static extern int SHGetDesktopFolder([MarshalAs(UnmanagedType.Interface)] out IShellFolder desktop);
        [DllImport("shell32.dll")]
        internal static extern int SHCreateDefaultContextMenu(ref DefaultContextMenu definition, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
        [DllImport("shell32.dll")]
        internal static extern int AssocCreateForClasses([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] AssociationElement[] classes, uint count, ref Guid iid, out IntPtr associations);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PostMessage(IntPtr owner, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        internal static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
        internal static extern int GetMenuString(IntPtr menu, uint item, StringBuilder text, int max, uint flags);
        [DllImport("user32.dll")]
        internal static extern IntPtr GetSubMenu(IntPtr menu, int position);
        [DllImport("user32.dll")]
        internal static extern short GetKeyState(int key);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out NativePoint point);
        internal static bool KeyDown(int key) => GetKeyState(key) < 0;
        internal static NativePoint CursorPosition()
        {
            if (!GetCursorPos(out var point)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法取得鼠标位置。");
            return point;
        }
    }
}
