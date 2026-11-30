using System.Runtime.InteropServices;

namespace Wry.NET;

// Native menus (src/wry-native/src/menu.rs). Every function must be called on the main thread;
// handles are main-thread registry keys, 0 = invalid.
internal static partial class NativeMethods
{
    [LibraryImport(LibName)]
    internal static partial void wry_app_on_menu_event(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_dispatch(nint app, nint callback, nint ctx);

    /// <summary>Layout must match Rust WryAboutMetadata (repr C). Strings are UTF-8, 0 = not set.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WryAboutMetadataNative
    {
        internal nint Name;
        internal nint Version;
        internal nint ShortVersion;
        internal nint Authors;
        internal nint Comments;
        internal nint Copyright;
        internal nint License;
        internal nint Website;
        internal nint WebsiteLabel;
        internal nint Credits;
        internal nint IconData;
        internal int IconDataLen;
    }

    // Creation and lifetime

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_menu_new(string? id);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_submenu_new(string? id, string text, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_menu_item_new(string? id, string text,
        [MarshalAs(UnmanagedType.U1)] bool enabled, string? accelerator);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_check_menu_item_new(string? id, string text,
        [MarshalAs(UnmanagedType.U1)] bool enabled, [MarshalAs(UnmanagedType.U1)] bool isChecked, string? accelerator);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_icon_menu_item_new(string? id, string text,
        [MarshalAs(UnmanagedType.U1)] bool enabled, nint iconData, int iconDataLen, string? accelerator);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial ulong wry_predefined_menu_item_new(int kind, string? text, nint about);

    [LibraryImport(LibName)]
    internal static partial void wry_menu_free(ulong handle);

    [LibraryImport(LibName)]
    internal static partial nint wry_menu_get_id(ulong handle);

    // Containers

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_insert(ulong container, ulong item, int position);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_append(ulong container, ulong item);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_remove(ulong container, ulong item);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_remove_at(ulong container, int position);

    [LibraryImport(LibName)]
    internal static partial int wry_menu_item_count(ulong container);

    // Item properties

    [LibraryImport(LibName)]
    internal static partial nint wry_menu_item_get_text(ulong handle);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_text(ulong handle, string text);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_is_enabled(ulong handle);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_enabled(ulong handle, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_is_checked(ulong handle);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_checked(ulong handle, [MarshalAs(UnmanagedType.U1)] bool isChecked);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_accelerator(ulong handle, string? accelerator);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_icon(ulong handle, nint iconData, int iconDataLen);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_native_icon(ulong handle, int kind, int rawId, string? rawName);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_menu_item_set_icon_template(ulong handle, nint iconData, int iconDataLen);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_submenu_set_as_windows_menu_for_nsapp(ulong handle);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_submenu_set_as_help_menu_for_nsapp(ulong handle);

    [LibraryImport(LibName)]
    internal static partial nint wry_menu_get_native_handle(ulong handle);

    // Attaching

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_menu(nint win, ulong menu);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_menu_visible(nint win, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_is_menu_visible(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_menu_theme(nint win, int theme);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_show_context_menu(nint win, ulong menu,
        [MarshalAs(UnmanagedType.U1)] bool hasPosition, double x, double y);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_app_set_menu(ulong menu);
}
