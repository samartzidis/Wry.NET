using System.Collections;
using System.Runtime.InteropServices;

namespace Wry.NET;

/// <summary>
/// Base class of every native menu object: a root <see cref="WryMenu"/> or a menu item.
/// </summary>
/// <remarks>
/// Native menu objects live on the main thread. Create them on the main thread before
/// <see cref="WryApp.Run"/>, or from any thread while the app is running (the call then waits for
/// the main thread). Property changes from other threads are applied asynchronously, in order.
/// A menu or item is not thread-safe: change one from one thread at a time.
/// <para>
/// <see cref="Dispose"/> releases this wrapper's native handle. Menus and windows that still
/// contain the object keep it working; it just can no longer be changed from .NET.
/// </para>
/// </remarks>
public abstract class WryMenuElement : IDisposable
{
    internal ulong Handle { get; private set; }

    /// <summary>
    /// The string ID reported in <see cref="WryApp.MenuItemClicked"/>. Generated unless one was
    /// passed to the constructor.
    /// </summary>
    public string Id { get; }

    private protected WryMenuElement(Func<ulong> create, string what)
    {
        ulong handle = 0;
        string? id = null;
        MenuThread.Invoke(() =>
        {
            handle = create();
            if (handle != 0)
                id = NativeMethods.ReadAndFreeNativeString(NativeMethods.wry_menu_get_id(handle));
        });
        if (handle == 0)
            throw new ArgumentException($"Failed to create the native {what}. Check the accelerator syntax.");
        Handle = handle;
        Id = id ?? "";
    }

    private protected ulong LiveHandle
    {
        get
        {
            ObjectDisposedException.ThrowIf(Handle == 0, this);
            return Handle;
        }
    }

    /// <summary>
    /// The platform menu behind this menu, as a borrowed pointer (Windows <c>HMENU</c>, macOS
    /// <c>NSMenu*</c>, Linux <c>GtkMenu*</c>), or 0. Main thread only.
    /// </summary>
    private protected nint GetNativeHandle() => NativeMethods.wry_menu_get_native_handle(LiveHandle);

    /// <summary>Release the native handle. See the class remarks.</summary>
    public void Dispose()
    {
        var handle = Handle;
        if (handle == 0) return;
        Handle = 0;
        OnDisposed();
        // Once the app is gone its menus go with it; nothing to free
        if (WryApp.Current is not null)
            MenuThread.Post(() => NativeMethods.wry_menu_free(handle));
    }

    private protected virtual void OnDisposed() { }
}

/// <summary>
/// A root menu: a window's menu bar (<see cref="WryWindow.Menu"/>), the app menu bar on macOS
/// (<see cref="WryApp.Menu"/>), or a context menu (<see cref="WryWindow.ShowContextMenu(WryMenu)"/>).
/// </summary>
/// <example>
/// <code>
/// var menu = new WryMenu
/// {
///     new WrySubmenu("&amp;File")
///     {
///         new WryMenuItem("&amp;Open…", "CmdOrCtrl+O", onClick: OpenFile),
///         WryPredefinedMenuItem.Separator(),
///         WryPredefinedMenuItem.Quit(),
///     },
/// };
/// app.Menu = menu;
/// </code>
/// </example>
public sealed class WryMenu : WryMenuElement, IEnumerable<WryMenuItemBase>
{
    private readonly MenuItemList _items;

    /// <summary>Create an empty menu.</summary>
    /// <param name="id">Optional ID; generated when null.</param>
    public WryMenu(string? id = null) : base(() => NativeMethods.wry_menu_new(id), "menu")
    {
        _items = new MenuItemList(this);
    }

    /// <summary>The items, in display order.</summary>
    public IReadOnlyList<WryMenuItemBase> Items => _items.Snapshot();

    /// <summary>Number of items.</summary>
    public int Count => _items.Count;

    /// <summary>Append an item. On macOS a menu bar's items should all be <see cref="WrySubmenu"/>s.</summary>
    public void Add(WryMenuItemBase item) => _items.Insert(-1, item);

    /// <summary>Insert an item at <paramref name="index"/>.</summary>
    public void Insert(int index, WryMenuItemBase item) => _items.Insert(index, item);

    /// <summary>Remove an item. Returns false if it is not in this menu.</summary>
    public bool Remove(WryMenuItemBase item) => _items.Remove(item);

    /// <summary>Remove the item at <paramref name="index"/>.</summary>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <summary>Remove all items.</summary>
    public void Clear() => _items.Clear();

    /// <inheritdoc cref="WryMenuElement.GetNativeHandle"/>
    public nint NativeHandle => GetNativeHandle();

    /// <inheritdoc/>
    public IEnumerator<WryMenuItemBase> GetEnumerator() => ((IEnumerable<WryMenuItemBase>)_items.Snapshot()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Base class of all menu items. Click handling: <see cref="Clicked"/> on the item, or
/// <see cref="WryApp.MenuItemClicked"/> for all items. Both are raised on the main thread.
/// </summary>
public abstract class WryMenuItemBase : WryMenuElement
{
    private static readonly Dictionary<string, WryMenuItemBase> s_byId = [];
    private static readonly Lock s_byIdLock = new();

    private string _text = "";
    private bool _enabled;

    /// <summary>Raised on the main thread when the item is clicked or its accelerator pressed.</summary>
    public event EventHandler? Clicked;

    private protected WryMenuItemBase(Func<ulong> create, string what, bool enabled)
        : base(create, what)
    {
        _enabled = enabled;
        // Read the label back: predefined items get theirs from the OS
        MenuThread.Invoke(() => _text = NativeMethods.ReadAndFreeNativeString(NativeMethods.wry_menu_item_get_text(Handle)) ?? "");
        lock (s_byIdLock)
            s_byId[Id] = this;
    }

    /// <summary>
    /// The label. On Windows and Linux, <c>&amp;</c> marks the mnemonic key (e.g. <c>"&amp;File"</c>);
    /// use <c>&amp;&amp;</c> for a literal ampersand.
    /// </summary>
    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var h = LiveHandle;
            _text = value;
            MenuThread.Post(() => NativeMethods.wry_menu_item_set_text(h, value));
        }
    }

    /// <summary>Whether the item can be clicked.</summary>
    public virtual bool IsEnabled
    {
        get => _enabled;
        set
        {
            var h = LiveHandle;
            _enabled = value;
            MenuThread.Post(() => NativeMethods.wry_menu_item_set_enabled(h, value));
        }
    }

    internal virtual void RaiseClicked() => Clicked?.Invoke(this, EventArgs.Empty);

    internal static WryMenuItemBase? FindById(string id)
    {
        lock (s_byIdLock)
            return s_byId.GetValueOrDefault(id);
    }

    private protected override void OnDisposed()
    {
        lock (s_byIdLock)
        {
            if (s_byId.TryGetValue(Id, out var current) && ReferenceEquals(current, this))
                s_byId.Remove(Id);
        }
    }

    // Shared by the item types that take an accelerator
    private protected static void SetAccelerator(ulong handle, string? accelerator)
    {
        MenuThread.PostChecked(
            () => NativeMethods.wry_menu_item_set_accelerator(handle, accelerator),
            () => new ArgumentException($"Invalid accelerator \"{accelerator}\".", nameof(accelerator)));
    }

    private protected void Subscribe(Action? onClick)
    {
        if (onClick is not null)
            Clicked += (_, _) => onClick();
    }
}

/// <summary>A normal menu item.</summary>
public sealed class WryMenuItem : WryMenuItemBase
{
    private string? _accelerator;

    /// <summary>Create a menu item.</summary>
    /// <param name="text">Label; see <see cref="WryMenuItemBase.Text"/>.</param>
    /// <param name="accelerator">Keyboard shortcut, e.g. <c>"CmdOrCtrl+Shift+S"</c>, <c>"F5"</c>,
    /// <c>"Alt+Enter"</c>, <c>"Ctrl++"</c>. <c>CmdOrCtrl</c> is Cmd on macOS and Ctrl elsewhere.</param>
    /// <param name="onClick">Optional click handler (same as subscribing to <see cref="WryMenuItemBase.Clicked"/>).</param>
    /// <param name="enabled">Whether the item starts enabled.</param>
    /// <param name="id">Optional ID; generated when null.</param>
    /// <exception cref="ArgumentException">The accelerator cannot be parsed.</exception>
    public WryMenuItem(string text, string? accelerator = null, Action? onClick = null, bool enabled = true, string? id = null)
        : base(() => NativeMethods.wry_menu_item_new(id, text ?? "", enabled, accelerator), "menu item", enabled)
    {
        _accelerator = accelerator;
        Subscribe(onClick);
    }

    /// <summary>The keyboard shortcut, or null. See the constructor for the syntax.</summary>
    public string? Accelerator
    {
        get => _accelerator;
        set
        {
            var h = LiveHandle;
            _accelerator = value;
            SetAccelerator(h, value);
        }
    }
}

/// <summary>A menu item with a check mark. Clicking it toggles <see cref="IsChecked"/> before <see cref="WryMenuItemBase.Clicked"/> is raised.</summary>
public sealed class WryCheckMenuItem : WryMenuItemBase
{
    private string? _accelerator;
    private volatile bool _checked;

    /// <summary>Create a check menu item.</summary>
    /// <param name="text">Label.</param>
    /// <param name="isChecked">Initial checked state.</param>
    /// <param name="accelerator">Keyboard shortcut; see <see cref="WryMenuItem(string, string?, Action?, bool, string?)"/>.</param>
    /// <param name="onClick">Optional click handler.</param>
    /// <param name="enabled">Whether the item starts enabled.</param>
    /// <param name="id">Optional ID; generated when null.</param>
    public WryCheckMenuItem(string text, bool isChecked = false, string? accelerator = null, Action? onClick = null,
        bool enabled = true, string? id = null)
        : base(() => NativeMethods.wry_check_menu_item_new(id, text ?? "", enabled, isChecked, accelerator), "check menu item", enabled)
    {
        _accelerator = accelerator;
        _checked = isChecked;
        Subscribe(onClick);
    }

    /// <summary>Whether the check mark is shown.</summary>
    public bool IsChecked
    {
        get => _checked;
        set
        {
            var h = LiveHandle;
            _checked = value;
            MenuThread.Post(() => NativeMethods.wry_menu_item_set_checked(h, value));
        }
    }

    /// <summary>The keyboard shortcut, or null.</summary>
    public string? Accelerator
    {
        get => _accelerator;
        set
        {
            var h = LiveHandle;
            _accelerator = value;
            SetAccelerator(h, value);
        }
    }

    internal override void RaiseClicked()
    {
        // The platform toggled the check mark itself; pick up the new state
        if (Handle != 0)
            _checked = NativeMethods.wry_menu_item_is_checked(Handle);
        base.RaiseClicked();
    }
}

/// <summary>A menu item with an icon.</summary>
public sealed class WryIconMenuItem : WryMenuItemBase
{
    private string? _accelerator;

    /// <summary>Create an icon menu item.</summary>
    /// <param name="text">Label.</param>
    /// <param name="icon">Image bytes (PNG, ICO, JPEG, BMP or GIF), or null for none.</param>
    /// <param name="accelerator">Keyboard shortcut; see <see cref="WryMenuItem(string, string?, Action?, bool, string?)"/>.</param>
    /// <param name="onClick">Optional click handler.</param>
    /// <param name="enabled">Whether the item starts enabled.</param>
    /// <param name="id">Optional ID; generated when null.</param>
    public unsafe WryIconMenuItem(string text, byte[]? icon = null, string? accelerator = null, Action? onClick = null,
        bool enabled = true, string? id = null)
        : base(() =>
        {
            fixed (byte* p = icon)
                return NativeMethods.wry_icon_menu_item_new(id, text ?? "", enabled, (nint)p, icon?.Length ?? 0, accelerator);
        }, "icon menu item", enabled)
    {
        _accelerator = accelerator;
        Subscribe(onClick);
    }

    /// <summary>The keyboard shortcut, or null.</summary>
    public string? Accelerator
    {
        get => _accelerator;
        set
        {
            var h = LiveHandle;
            _accelerator = value;
            SetAccelerator(h, value);
        }
    }

    /// <summary>Set the icon from image bytes (PNG, ICO, JPEG, BMP or GIF), or remove it with null.</summary>
    public void SetIcon(byte[]? icon) => MenuIcons.SetIcon(LiveHandle, icon, template: false);

    /// <summary>
    /// macOS: set the icon as a template image, which follows the menu's light/dark appearance.
    /// Elsewhere the same as <see cref="SetIcon"/>.
    /// </summary>
    public void SetIconTemplate(byte[]? icon) => MenuIcons.SetIcon(LiveHandle, icon, template: true);

    /// <summary>Use an OS-provided icon, or remove it with null. Some have no Windows equivalent; see <see cref="WryNativeIcon"/>.</summary>
    public void SetNativeIcon(WryNativeIcon? icon) => MenuIcons.SetNative(LiveHandle, icon);

    /// <summary>Windows: use a shell stock icon by its <c>SHSTOCKICONID</c> value.</summary>
    public void SetNativeIconById(int shStockIconId) => MenuIcons.SetNativeRaw(LiveHandle, shStockIconId, null);

    /// <summary>macOS/Linux: use a platform icon by name (an AppKit image name or a freedesktop icon name).</summary>
    public void SetNativeIconByName(string name) => MenuIcons.SetNativeRaw(LiveHandle, 0, name);
}

/// <summary>A submenu: an item that opens a nested list of items.</summary>
public sealed class WrySubmenu : WryMenuItemBase, IEnumerable<WryMenuItemBase>
{
    private readonly MenuItemList _items;

    /// <summary>Create an empty submenu.</summary>
    /// <param name="text">Label, e.g. <c>"&amp;File"</c>.</param>
    /// <param name="enabled">Whether it starts enabled.</param>
    /// <param name="id">Optional ID; generated when null.</param>
    public WrySubmenu(string text, bool enabled = true, string? id = null)
        : base(() => NativeMethods.wry_submenu_new(id, text ?? "", enabled), "submenu", enabled)
    {
        _items = new MenuItemList(this);
    }

    /// <summary>The items, in display order.</summary>
    public IReadOnlyList<WryMenuItemBase> Items => _items.Snapshot();

    /// <summary>Number of items.</summary>
    public int Count => _items.Count;

    /// <summary>Append an item.</summary>
    public void Add(WryMenuItemBase item) => _items.Insert(-1, item);

    /// <summary>Insert an item at <paramref name="index"/>.</summary>
    public void Insert(int index, WryMenuItemBase item) => _items.Insert(index, item);

    /// <summary>Remove an item. Returns false if it is not in this submenu.</summary>
    public bool Remove(WryMenuItemBase item) => _items.Remove(item);

    /// <summary>Remove the item at <paramref name="index"/>.</summary>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <summary>Remove all items.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Set the submenu's icon from image bytes, or remove it with null.</summary>
    public void SetIcon(byte[]? icon) => MenuIcons.SetIcon(LiveHandle, icon, template: false);

    /// <inheritdoc cref="WryIconMenuItem.SetIconTemplate"/>
    public void SetIconTemplate(byte[]? icon) => MenuIcons.SetIcon(LiveHandle, icon, template: true);

    /// <inheritdoc cref="WryIconMenuItem.SetNativeIcon"/>
    public void SetNativeIcon(WryNativeIcon? icon) => MenuIcons.SetNative(LiveHandle, icon);

    /// <summary>macOS: make this the app's Window menu, where AppKit lists open windows. No effect elsewhere.</summary>
    public void SetAsWindowsMenuForNSApp()
    {
        var h = LiveHandle;
        MenuThread.Post(() => NativeMethods.wry_submenu_set_as_windows_menu_for_nsapp(h));
    }

    /// <summary>macOS: make this the app's Help menu, which gets a search field. No effect elsewhere.</summary>
    public void SetAsHelpMenuForNSApp()
    {
        var h = LiveHandle;
        MenuThread.Post(() => NativeMethods.wry_submenu_set_as_help_menu_for_nsapp(h));
    }

    /// <inheritdoc cref="WryMenuElement.GetNativeHandle"/>
    public nint NativeHandle => GetNativeHandle();

    /// <inheritdoc/>
    public IEnumerator<WryMenuItemBase> GetEnumerator() => ((IEnumerable<WryMenuItemBase>)_items.Snapshot()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// An item the OS implements: separators, clipboard commands, window commands, About, Quit.
/// </summary>
/// <remarks>
/// What works differs by platform. macOS supports every kind. Windows supports Separator,
/// SectionHeader, the edit items (Cut, Copy, Paste, SelectAll, Undo, Redo), Minimize,
/// Maximize/Zoom, Hide, CloseWindow, Quit and About. Linux supports Separator, SectionHeader, the
/// edit items, Quit and About; other kinds still appear there but do nothing. For window commands
/// on Linux, use a <see cref="WryMenuItem"/> that calls <see cref="WryWindow"/>.
/// </remarks>
public sealed class WryPredefinedMenuItem : WryMenuItemBase
{
    private WryPredefinedMenuItem(int kind, string? text, WryAboutMetadata? about = null)
        : base(() => Create(kind, text, about), "predefined menu item", enabled: true)
    {
    }

    private static ulong Create(int kind, string? text, WryAboutMetadata? about)
    {
        if (about is null)
            return NativeMethods.wry_predefined_menu_item_new(kind, text, 0);
        return about.WithNative(p => NativeMethods.wry_predefined_menu_item_new(kind, text, p));
    }

    /// <summary>Predefined items cannot be disabled; always true.</summary>
    /// <exception cref="NotSupportedException">On set.</exception>
    public override bool IsEnabled
    {
        get => true;
        set => throw new NotSupportedException("Predefined menu items cannot be enabled or disabled.");
    }

    /// <summary>A separator line.</summary>
    public static WryPredefinedMenuItem Separator() => new(0, null);
    /// <summary>macOS 14+: a non-clickable section heading. Elsewhere a disabled item.</summary>
    public static WryPredefinedMenuItem SectionHeader(string text) => new(1, text ?? throw new ArgumentNullException(nameof(text)));
    /// <summary>Copy the selection.</summary>
    public static WryPredefinedMenuItem Copy(string? text = null) => new(2, text);
    /// <summary>Cut the selection.</summary>
    public static WryPredefinedMenuItem Cut(string? text = null) => new(3, text);
    /// <summary>Paste.</summary>
    public static WryPredefinedMenuItem Paste(string? text = null) => new(4, text);
    /// <summary>macOS: paste and match style.</summary>
    public static WryPredefinedMenuItem PasteAndMatchStyle(string? text = null) => new(5, text);
    /// <summary>macOS: delete the selection.</summary>
    public static WryPredefinedMenuItem Delete(string? text = null) => new(6, text);
    /// <summary>Select all.</summary>
    public static WryPredefinedMenuItem SelectAll(string? text = null) => new(7, text);
    /// <summary>Undo. On Linux it acts only on the webview.</summary>
    public static WryPredefinedMenuItem Undo(string? text = null) => new(8, text);
    /// <summary>Redo. On Linux it acts only on the webview.</summary>
    public static WryPredefinedMenuItem Redo(string? text = null) => new(9, text);
    /// <summary>
    /// Minimize the window (Windows, macOS). Does nothing on Linux; there, use a
    /// <see cref="WryMenuItem"/> that sets <see cref="WryWindow.Minimized"/>.
    /// </summary>
    public static WryPredefinedMenuItem Minimize(string? text = null) => new(10, text);
    /// <summary>
    /// Maximize the window (Windows, macOS). Does nothing on Linux; there, use a
    /// <see cref="WryMenuItem"/> that sets <see cref="WryWindow.Maximized"/>.
    /// </summary>
    public static WryPredefinedMenuItem Maximize(string? text = null) => new(11, text);
    /// <summary>The same as <see cref="Maximize"/>, under the name macOS uses. Does nothing on Linux.</summary>
    public static WryPredefinedMenuItem Zoom(string? text = null) => new(12, text);
    /// <summary>macOS: reset zoom to actual size.</summary>
    public static WryPredefinedMenuItem ActualSize(string? text = null) => new(13, text);
    /// <summary>macOS: zoom in.</summary>
    public static WryPredefinedMenuItem ZoomIn(string? text = null) => new(14, text);
    /// <summary>macOS: zoom out.</summary>
    public static WryPredefinedMenuItem ZoomOut(string? text = null) => new(15, text);
    /// <summary>
    /// Toggle full screen (macOS only). Does nothing on Windows and Linux; there, use a
    /// <see cref="WryMenuItem"/> that toggles <see cref="WryWindow.Fullscreen"/>.
    /// </summary>
    public static WryPredefinedMenuItem Fullscreen(string? text = null) => new(16, text);
    /// <summary>
    /// Hide the app (macOS) or the window (Windows). Does nothing on Linux; there, use a
    /// <see cref="WryMenuItem"/> that sets <see cref="WryWindow.Visible"/>.
    /// </summary>
    public static WryPredefinedMenuItem Hide(string? text = null) => new(17, text);
    /// <summary>macOS: hide other apps.</summary>
    public static WryPredefinedMenuItem HideOthers(string? text = null) => new(18, text);
    /// <summary>macOS: show all apps.</summary>
    public static WryPredefinedMenuItem ShowAll(string? text = null) => new(19, text);
    /// <summary>
    /// Close the window (Windows, macOS). On Windows <see cref="WryWindow.CloseRequested"/> is raised
    /// as usual. Does nothing on Linux; there, use a <see cref="WryMenuItem"/> that calls
    /// <see cref="WryWindow.Close"/>.
    /// </summary>
    public static WryPredefinedMenuItem CloseWindow(string? text = null) => new(20, text);
    /// <summary>
    /// Quit the app. On Windows and Linux it behaves like <see cref="WryApp.Exit"/>: it raises
    /// <see cref="WryApp.ExitRequested"/> (ExitCode 0), which can cancel it. On macOS it is the
    /// system Quit (Cmd+Q): it cannot be cancelled and ends the process after
    /// <see cref="WryApp.Exiting"/>, so <see cref="WryApp.Run"/> does not return. No platform raises
    /// <see cref="WryWindow.CloseRequested"/> for it.
    /// </summary>
    public static WryPredefinedMenuItem Quit(string? text = null) => new(21, text);
    /// <summary>Show an About dialog with <paramref name="metadata"/>.</summary>
    public static WryPredefinedMenuItem About(string? text = null, WryAboutMetadata? metadata = null) => new(22, text, metadata);
    /// <summary>macOS: the Services submenu.</summary>
    public static WryPredefinedMenuItem Services(string? text = null) => new(23, text);
    /// <summary>macOS: bring all windows to front.</summary>
    public static WryPredefinedMenuItem BringAllToFront(string? text = null) => new(24, text);
    /// <summary>macOS: start speaking the selection.</summary>
    public static WryPredefinedMenuItem StartSpeaking(string? text = null) => new(25, text);
    /// <summary>macOS: stop speaking.</summary>
    public static WryPredefinedMenuItem StopSpeaking(string? text = null) => new(26, text);
    /// <summary>macOS: start dictation.</summary>
    public static WryPredefinedMenuItem StartDictation(string? text = null) => new(27, text);
    /// <summary>macOS: the Emoji &amp; Symbols picker.</summary>
    public static WryPredefinedMenuItem EmojiAndSymbols(string? text = null) => new(28, text);
}

/// <summary>Contents of the About dialog shown by <see cref="WryPredefinedMenuItem.About"/>. Which fields appear depends on the platform.</summary>
public sealed class WryAboutMetadata
{
    /// <summary>Application name.</summary>
    public string? Name { get; set; }
    /// <summary>Version.</summary>
    public string? Version { get; set; }
    /// <summary>macOS: short version, shown next to <see cref="Version"/>.</summary>
    public string? ShortVersion { get; set; }
    /// <summary>Authors (Linux).</summary>
    public IReadOnlyList<string>? Authors { get; set; }
    /// <summary>Comments (Windows, Linux).</summary>
    public string? Comments { get; set; }
    /// <summary>Copyright notice.</summary>
    public string? Copyright { get; set; }
    /// <summary>License (Linux).</summary>
    public string? License { get; set; }
    /// <summary>Website (Linux).</summary>
    public string? Website { get; set; }
    /// <summary>Website link text (Linux).</summary>
    public string? WebsiteLabel { get; set; }
    /// <summary>macOS: credits.</summary>
    public string? Credits { get; set; }
    /// <summary>Icon image bytes (PNG, ICO, JPEG, BMP or GIF); macOS and Linux.</summary>
    public byte[]? Icon { get; set; }

    internal unsafe ulong WithNative(Func<nint, ulong> call)
    {
        var strings = new List<nint>();
        nint Str(string? s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            var p = Marshal.StringToCoTaskMemUTF8(s);
            strings.Add(p);
            return p;
        }
        try
        {
            fixed (byte* icon = Icon)
            {
                var native = new NativeMethods.WryAboutMetadataNative
                {
                    Name = Str(Name),
                    Version = Str(Version),
                    ShortVersion = Str(ShortVersion),
                    Authors = Str(Authors is { Count: > 0 } a ? string.Join('\n', a) : null),
                    Comments = Str(Comments),
                    Copyright = Str(Copyright),
                    License = Str(License),
                    Website = Str(Website),
                    WebsiteLabel = Str(WebsiteLabel),
                    Credits = Str(Credits),
                    IconData = (nint)icon,
                    IconDataLen = Icon?.Length ?? 0,
                };
                return call((nint)(&native));
            }
        }
        finally
        {
            foreach (var p in strings)
                Marshal.FreeCoTaskMem(p);
        }
    }
}

/// <summary>Event args for <see cref="WryApp.MenuItemClicked"/>.</summary>
public sealed class MenuItemClickedEventArgs : EventArgs
{
    /// <summary>The clicked item's <see cref="WryMenuElement.Id"/>.</summary>
    public string Id { get; }

    /// <summary>The clicked item, or null if its wrapper was disposed.</summary>
    public WryMenuItemBase? Item { get; }

    internal MenuItemClickedEventArgs(string id, WryMenuItemBase? item)
    {
        Id = id;
        Item = item;
    }
}

/// <summary>Menu bar theme on Windows (<see cref="WryWindow.SetMenuTheme"/>).</summary>
public enum WryMenuTheme
{
    /// <summary>Dark menu bar.</summary>
    Dark = 0,
    /// <summary>Light menu bar.</summary>
    Light = 1,
    /// <summary>Follow the system setting.</summary>
    Auto = 2,
}

/// <summary>
/// OS-provided menu icons (muda's <c>NativeIcon</c>). macOS uses the AppKit image of the same name
/// and Linux a freedesktop icon-theme icon. Windows maps about half of them to shell stock icons
/// (for example Info, Folder, Caution, Computer, Network, Remove, Share, User, PreferencesGeneral)
/// and shows no icon for the rest.
/// </summary>
public enum WryNativeIcon
{
#pragma warning disable CS1591 // names match AppKit's image names
    Add, Advanced, Bluetooth, Bookmarks, Caution, ColorPanel, ColumnView, Computer,
    EnterFullScreen, Everyone, ExitFullScreen, FlowView, Folder, FolderBurnable, FolderSmart,
    FollowLinkFreestanding, FontPanel, GoLeft, GoRight, Home, IChatTheater, IconView, Info,
    InvalidDataFreestanding, LeftFacingTriangle, ListView, LockLocked, LockUnlocked, MenuMixedState, MenuOnState,
    MobileMe, MultipleDocuments, Network, Path, PreferencesGeneral, QuickLook, RefreshFreestanding,
    Refresh, Remove, RevealFreestanding, RightFacingTriangle, Share, Slideshow, SmartBadge,
    StatusAvailable, StatusNone, StatusPartiallyAvailable, StatusUnavailable, StopProgressFreestanding, StopProgress,
    TrashEmpty, TrashFull, User, UserAccounts, UserGroup, UserGuest,
#pragma warning restore CS1591
}

// ---------------------------------------------------------------------------
// Internals
// ---------------------------------------------------------------------------

/// <summary>The managed list of a menu's or submenu's items, mirrored to the native menu.</summary>
internal sealed class MenuItemList(WryMenuElement owner)
{
    private readonly List<WryMenuItemBase> _items = [];

    internal int Count
    {
        get { lock (_items) return _items.Count; }
    }

    internal WryMenuItemBase[] Snapshot()
    {
        lock (_items) return [.. _items];
    }

    /// <summary>index -1 appends.</summary>
    internal void Insert(int index, WryMenuItemBase item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var container = owner.Handle;
        ObjectDisposedException.ThrowIf(container == 0, owner);
        var child = item.Handle;
        ObjectDisposedException.ThrowIf(child == 0, item);
        lock (_items)
        {
            if (_items.Contains(item))
                throw new InvalidOperationException("The item is already in this menu.");
            if (index == -1) index = _items.Count;
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
            _items.Insert(index, item);
        }
        MenuThread.PostChecked(
            () => NativeMethods.wry_menu_insert(container, child, index),
            () =>
            {
                lock (_items) _items.Remove(item);
                return new InvalidOperationException("Failed to add the menu item (see stderr).");
            });
    }

    internal bool Remove(WryMenuItemBase item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_items)
        {
            if (!_items.Remove(item)) return false;
        }
        RemoveNative(item);
        return true;
    }

    internal void RemoveAt(int index)
    {
        WryMenuItemBase item;
        lock (_items)
        {
            item = _items[index];
            _items.RemoveAt(index);
        }
        RemoveNative(item);
    }

    internal void Clear()
    {
        WryMenuItemBase[] items;
        lock (_items)
        {
            items = [.. _items];
            _items.Clear();
        }
        foreach (var item in items)
            RemoveNative(item);
    }

    private void RemoveNative(WryMenuItemBase item)
    {
        var container = owner.Handle;
        var child = item.Handle;
        if (container == 0 || child == 0) return;
        MenuThread.Post(() => NativeMethods.wry_menu_remove(container, child));
    }
}

internal static class MenuIcons
{
    internal static unsafe void SetIcon(ulong handle, byte[]? icon, bool template)
    {
        MenuThread.PostChecked(
            () =>
            {
                fixed (byte* p = icon)
                {
                    return template
                        ? NativeMethods.wry_menu_item_set_icon_template(handle, (nint)p, icon?.Length ?? 0)
                        : NativeMethods.wry_menu_item_set_icon(handle, (nint)p, icon?.Length ?? 0);
                }
            },
            () => new ArgumentException("The icon could not be decoded (PNG, ICO, JPEG, BMP or GIF expected).", nameof(icon)));
    }

    internal static void SetNative(ulong handle, WryNativeIcon? icon)
    {
        var kind = icon.HasValue ? (int)icon.Value : -1;
        MenuThread.Post(() => NativeMethods.wry_menu_item_set_native_icon(handle, kind, 0, null));
    }

    internal static void SetNativeRaw(ulong handle, int id, string? name)
    {
        var rawKind = Enum.GetValues<WryNativeIcon>().Length;
        MenuThread.Post(() => NativeMethods.wry_menu_item_set_native_icon(handle, rawKind, id, name));
    }
}

/// <summary>Runs menu work on the main thread of the current <see cref="WryApp"/>.</summary>
internal static class MenuThread
{
    private static WryApp App => WryApp.Current
        ?? throw new InvalidOperationException("Create a WryApp before using menus.");

    /// <summary>Run now and wait: inline on the main thread, else through the running event loop.</summary>
    internal static void Invoke(Action action)
    {
        var app = App;
        if (app.IsOnMainThread)
        {
            action();
            return;
        }
        if (!app.IsRunning)
            throw new InvalidOperationException(
                "Menus must be created on the main thread before WryApp.Run(); other threads can create them only while the app is running.");

        Exception? error = null;
        using var done = new ManualResetEventSlim();
        app.PostToMainThread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
            finally { done.Set(); }
        });
        done.Wait();
        if (error is not null)
            throw new InvalidOperationException("Menu operation failed on the main thread.", error);
    }

    /// <summary>Run inline on the main thread, else queue it for the main thread (in order).</summary>
    internal static void Post(Action action)
    {
        var app = App;
        if (app.IsOnMainThread)
            action();
        else
            app.PostToMainThread(action);
    }

    /// <summary>
    /// Like <see cref="Post"/> for a native call that reports failure: on the main thread a failure
    /// throws; from other threads it is only logged by the native layer, since nobody is waiting.
    /// </summary>
    internal static void PostChecked(Func<bool> call, Func<Exception> error)
    {
        var app = App;
        if (app.IsOnMainThread)
        {
            if (!call()) throw error();
        }
        else
        {
            app.PostToMainThread(() => call());
        }
    }
}
