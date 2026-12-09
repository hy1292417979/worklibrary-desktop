using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WorkLibrary.Core;

/// <summary>Everything IPC filename search, with a cached local-index fallback.</summary>
public sealed class SearchService
{
    private readonly WorkspaceStore _store;
    public SearchService(WorkspaceStore store) => _store = store;
    public static void ConfigureEverythingDll(string path) => EverythingSdk.Configure(path);
    public Task WarmAsync(LibraryInfo library, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        _store.GetSearchSnapshot(library.Id, cancellationToken);
        _store.GetMetadataSearchSnapshot(library.Id, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }, cancellationToken);

    public async Task<SearchResult> SearchAsync(LibraryInfo library, string query, string engine, int offset, int limit, CancellationToken cancellationToken, string scope = "")
    {
        var clock = Stopwatch.StartNew();
        cancellationToken.ThrowIfCancellationRequested();
        query ??= "";
        scope = PathRules.NormalizeRelative(scope);
        _ = PathRules.Resolve(library.RootPath, scope);
        offset = Math.Max(0, offset); limit = Math.Clamp(limit, 1, 10000);
        var localOnly = string.Equals(engine, "Local", StringComparison.OrdinalIgnoreCase);
        var metadataPaths = await Task.Run(() => _store.GetMetadataMatches(library.Id, query, cancellationToken), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (metadataPaths.Count > 0)
        {
            var mixed = await LocalAsync(library.Id, query, offset, limit, cancellationToken, metadataPaths, scope).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new SearchResult(mixed, "Local", clock.ElapsedMilliseconds, false);
        }
        if (!localOnly && OperatingSystem.IsWindows())
        {
            var found = await EverythingSdk.QueryAsync(library, query, offset, limit, cancellationToken, scope).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (found != null)
            {
                // An unindexed volume may give a successful but empty IPC reply.
                if (found.Count != 0) return new SearchResult(found, "Everything", clock.ElapsedMilliseconds, false);
                var local = await LocalAsync(library.Id, query, offset, limit, cancellationToken, scope: scope).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (local.Count != 0) return new SearchResult(local, "Local", clock.ElapsedMilliseconds, true);
                return new SearchResult(found, "Everything", clock.ElapsedMilliseconds, false);
            }
        }
        var items = await LocalAsync(library.Id, query, offset, limit, cancellationToken, scope: scope).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new SearchResult(items, "Local", clock.ElapsedMilliseconds, !localOnly);
    }
    private Task<List<FileEntry>> LocalAsync(string libraryId, string query, int offset, int limit, CancellationToken token, ISet<string>? metadataPaths = null, string scope = "") => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        return WorkspaceStore.SearchSnapshot(_store.GetSearchSnapshot(libraryId, token), query, offset, limit, token, metadataPaths, scope);
    }, token);
}

internal static class EverythingSdk
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static volatile string? _dllPath;
    private static readonly WindowProcedure Procedure = WindowProc;
    private static readonly string WindowClass = "WorkLibrary.EverythingReply." + Environment.ProcessId;
    private static ushort _classAtom;
    private static uint _replyId;
    static EverythingSdk()
    {
        NativeLibrary.SetDllImportResolver(typeof(EverythingSdk).Assembly, (name, assembly, path) =>
            name == "Everything64.dll" ? NativeLibrary.Load(_dllPath ?? Path.Combine(AppContext.BaseDirectory, "Native", "Everything64.dll")) : IntPtr.Zero);
    }
    public static void Configure(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Everything 搜索接口文件不存在。", path);
        _dllPath = path;
    }
    public static async Task<List<FileEntry>?> QueryAsync(LibraryInfo library, string query, int offset, int limit, CancellationToken token, string scope = "")
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Query(library, query, offset, limit, token, scope), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TimeoutException or InvalidOperationException)
        {
            return null;
        }
        finally { Gate.Release(); }
    }
    private sealed class ReplyState { public uint Id; public bool Complete; public Exception? Error; }

    private static List<FileEntry>? Query(LibraryInfo library, string query, int offset, int limit, CancellationToken token, string scope)
    {
        token.ThrowIfCancellationRequested();
        if (!Environment.Is64BitProcess || FindWindowW("EVERYTHING_TASKBAR_NOTIFICATION", null) == IntPtr.Zero) return null;
        var instance = GetModuleHandleW(null);
        if (_classAtom == 0)
        {
            var windowClass = new NativeWindowClass { Instance = instance, ClassName = WindowClass, Procedure = Marshal.GetFunctionPointerForDelegate(Procedure) };
            _classAtom = RegisterClassW(ref windowClass);
            if (_classAtom == 0) throw new InvalidOperationException("无法创建 Everything 搜索接收窗口。");
        }
        var state = new ReplyState { Id = unchecked(++_replyId) };
        if (state.Id == 0) state.Id = unchecked(++_replyId);
        var handle = GCHandle.Alloc(state);
        var window = CreateWindowExW(0, WindowClass, "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, GCHandle.ToIntPtr(handle));
        try
        {
            if (window == IntPtr.Zero) throw new InvalidOperationException("无法创建 Everything 搜索接收窗口。");
            ChangeWindowMessageFilterEx(window, 0x004A, 1, IntPtr.Zero);
            Everything_Reset();
            Everything_SetReplyWindow(window);
            Everything_SetReplyID(state.Id);
            Everything_SetMatchPath(false);
            Everything_SetMatchCase(false);
            Everything_SetRegex(false);
            Everything_SetSort(1); // SDK name ascending is the supported fast sort.
            Everything_SetMax((uint)limit);
            Everything_SetOffset((uint)offset);
            Everything_SetRequestFlags(0x00000001 | 0x00000002 | 0x00000010 | 0x00000040);
            var root = PathRules.Resolve(library.RootPath, scope).TrimEnd('\\') + "\\";
            // Treat all user input as literal text. Neither paths nor search text can escape this root scope.
            var text = query.Replace("\"", "quot:");
            Everything_SetSearchW("path:\"" + root + "\" path:\"" + text + "\"");
            if (!Everything_QueryW(false)) return null;
            var wait = Stopwatch.StartNew();
            while (!state.Complete)
            {
                token.ThrowIfCancellationRequested();
                if (wait.ElapsedMilliseconds >= 1500) throw new TimeoutException("Everything 搜索暂时没有回应。");
                while (PeekMessageW(out var message, IntPtr.Zero, 0, 0, 1))
                {
                    TranslateMessage(ref message);
                    DispatchMessageW(ref message);
                }
                if (!state.Complete) MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 15, 0x04FF, 4);
            }
            if (state.Error != null) throw new InvalidOperationException("Everything 搜索回应无法读取。", state.Error);
            token.ThrowIfCancellationRequested();
            var result = new List<FileEntry>();
            var count = Everything_GetNumResults();
            var fullPath = new StringBuilder(32768);
            for (uint i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                fullPath.Clear();
                Everything_GetResultFullPathNameW(i, fullPath, (uint)fullPath.Capacity);
                var full = fullPath.ToString();
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                var relative = PathRules.Relative(library.RootPath, full);
                if (relative == "." || relative.Length == 0) continue;
                _ = PathRules.Resolve(library.RootPath, relative);
                var name = Path.GetFileName(relative);
                if (!name.Contains(query, StringComparison.OrdinalIgnoreCase) && !relative.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                var directory = Everything_IsFolderResult(i);
                Everything_GetResultSize(i, out var size);
                DateTime modified = DateTime.MinValue;
                if (Everything_GetResultDateModified(i, out var fileTime) && fileTime > 0)
                    try { modified = DateTime.FromFileTimeUtc(fileTime); } catch (ArgumentOutOfRangeException) { }
                result.Add(new FileEntry(library.Id, relative, name, directory, directory ? 0 : Math.Max(0, size), modified));
            }
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            if (window != IntPtr.Zero) DestroyWindow(window);
            handle.Free();
            Everything_Reset();
        }
    }

    private delegate IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    private static IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == 0x0081) SetWindowLongPtrW(hwnd, -21, Marshal.ReadIntPtr(lParam));
        var pointer = GetWindowLongPtrW(hwnd, -21);
        if (message == 0x004A && pointer != IntPtr.Zero)
        {
            var state = (ReplyState)GCHandle.FromIntPtr(pointer).Target!;
            try
            {
                if (Everything_IsQueryReply(message, wParam, lParam, state.Id)) { state.Complete = true; return new IntPtr(1); }
            }
            catch (Exception error) { state.Error = error; state.Complete = true; }
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeWindowClass
    {
        public uint Style; public IntPtr Procedure; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage { public IntPtr Window; public uint Id; public IntPtr WParam, LParam; public uint Time; public int X, Y; public uint Private; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? module);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string className, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref NativeWindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr window, uint message, uint action, IntPtr details);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref NativeMessage message);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("Everything64.dll")] private static extern void Everything_Reset();
    [DllImport("Everything64.dll")] private static extern void Everything_SetReplyWindow(IntPtr hwnd);
    [DllImport("Everything64.dll")] private static extern void Everything_SetReplyID(uint id);
    [DllImport("Everything64.dll")] private static extern void Everything_SetMatchPath([MarshalAs(UnmanagedType.Bool)] bool enable);
    [DllImport("Everything64.dll")] private static extern void Everything_SetMatchCase([MarshalAs(UnmanagedType.Bool)] bool enable);
    [DllImport("Everything64.dll")] private static extern void Everything_SetRegex([MarshalAs(UnmanagedType.Bool)] bool enable);
    [DllImport("Everything64.dll")] private static extern void Everything_SetSort(uint sort);
    [DllImport("Everything64.dll")] private static extern void Everything_SetMax(uint max);
    [DllImport("Everything64.dll")] private static extern void Everything_SetOffset(uint offset);
    [DllImport("Everything64.dll")] private static extern void Everything_SetRequestFlags(uint flags);
    [DllImport("Everything64.dll", CharSet = CharSet.Unicode)] private static extern void Everything_SetSearchW(string search);
    [DllImport("Everything64.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Everything_QueryW([MarshalAs(UnmanagedType.Bool)] bool wait);
    [DllImport("Everything64.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Everything_IsQueryReply(uint message, IntPtr wParam, IntPtr lParam, uint id);
    [DllImport("Everything64.dll")] private static extern uint Everything_GetNumResults();
    [DllImport("Everything64.dll", CharSet = CharSet.Unicode)] private static extern uint Everything_GetResultFullPathNameW(uint index, StringBuilder text, uint capacity);
    [DllImport("Everything64.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Everything_IsFolderResult(uint index);
    [DllImport("Everything64.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Everything_GetResultSize(uint index, out long size);
    [DllImport("Everything64.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Everything_GetResultDateModified(uint index, out long time);
}
