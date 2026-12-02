//! Native application menus, built on muda.
//!
//! Every muda object (menu, submenu, item) is kept in a main-thread registry and handed to C as an
//! opaque, non-zero `u64` handle. muda objects are main-thread only, so the registry is
//! thread-local: a call made on another thread finds no handles and fails (returns 0 / false)
//! instead of touching a GTK/AppKit/Win32 object off its thread.
//!
//! Handles stay valid until `wry_menu_free`. Freeing a handle only drops the registry's reference:
//! a freed item that is still inside a menu (or a menu still attached to a window) keeps working.
//!
//! Clicks reach C through `wry_app_on_menu_event` as the item's string ID; see `install_event_handler`.

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::ffi::{c_char, c_int, c_void, CString};
use std::sync::{Arc, Mutex};

use muda::accelerator::{Accelerator, KeyAccelerator};
use muda::{
    AboutMetadata, CheckMenuItem, ContextMenu, Icon, IconMenuItem, IsMenuItem, Menu, MenuEvent,
    MenuItem, MenuItemKind, NativeIcon, PredefinedMenuItem, Submenu,
};
use tao::event_loop::EventLoopProxy;

use crate::{c_str_to_string, UserEvent, WryWindow};

// ---------------------------------------------------------------------------
// Registry
// ---------------------------------------------------------------------------

#[derive(Clone)]
enum Entry {
    Menu(Menu),
    Item(MenuItemKind),
}

thread_local! {
    static REGISTRY: RefCell<HashMap<u64, Entry>> = RefCell::new(HashMap::new());
    static NEXT_HANDLE: Cell<u64> = const { Cell::new(1) };
    /// Windows: top-level HWND -> the menu attached to it, for accelerator translation.
    #[cfg(target_os = "windows")]
    static HWND_MENUS: RefCell<HashMap<isize, Menu>> = RefCell::new(HashMap::new());
    /// macOS: the menu currently installed as the app menu bar.
    #[cfg(target_os = "macos")]
    static APP_MENU: RefCell<Option<Menu>> = const { RefCell::new(None) };
    /// Windows/Linux: ids of the plain items standing in for the predefined Quit item.
    #[cfg(not(target_os = "macos"))]
    static QUIT_IDS: RefCell<std::collections::HashSet<String>> = RefCell::new(Default::default());
}

fn register(entry: Entry) -> u64 {
    let handle = NEXT_HANDLE.with(|n| {
        let h = n.get();
        n.set(h + 1);
        h
    });
    REGISTRY.with(|r| r.borrow_mut().insert(handle, entry));
    handle
}

fn lookup(handle: u64) -> Option<Entry> {
    if handle == 0 {
        return None;
    }
    REGISTRY.with(|r| r.borrow().get(&handle).cloned())
}

fn lookup_item(handle: u64) -> Option<MenuItemKind> {
    match lookup(handle) {
        Some(Entry::Item(k)) => Some(k),
        _ => None,
    }
}

pub(crate) fn lookup_menu(handle: u64) -> Option<Menu> {
    match lookup(handle) {
        Some(Entry::Menu(m)) => Some(m),
        _ => None,
    }
}

fn as_dyn_item(kind: &MenuItemKind) -> &dyn IsMenuItem {
    match kind {
        MenuItemKind::MenuItem(i) => i,
        MenuItemKind::Submenu(i) => i,
        MenuItemKind::Predefined(i) => i,
        MenuItemKind::Check(i) => i,
        MenuItemKind::Icon(i) => i,
    }
}

/// A container that items can be added to: a root menu or a submenu.
enum Container {
    Menu(Menu),
    Submenu(Submenu),
}

fn lookup_container(handle: u64) -> Option<Container> {
    match lookup(handle)? {
        Entry::Menu(m) => Some(Container::Menu(m)),
        Entry::Item(MenuItemKind::Submenu(s)) => Some(Container::Submenu(s)),
        _ => None,
    }
}

/// Menus and submenus can both be shown as context menus.
fn with_context_menu<R>(handle: u64, f: impl FnOnce(&dyn ContextMenu) -> R) -> Option<R> {
    match lookup(handle)? {
        Entry::Menu(m) => Some(f(&m)),
        Entry::Item(MenuItemKind::Submenu(s)) => Some(f(&s)),
        _ => None,
    }
}

fn opt_string(s: *const c_char) -> Option<String> {
    if s.is_null() {
        return None;
    }
    let s = unsafe { c_str_to_string(s) };
    if s.is_empty() { None } else { Some(s) }
}

fn to_c_string(s: &str) -> *mut c_char {
    CString::new(s).map(|c| c.into_raw()).unwrap_or(std::ptr::null_mut())
}

// ---------------------------------------------------------------------------
// Accelerators and icons
// ---------------------------------------------------------------------------

/// muda has two accelerator types: `Accelerator` names a physical key ("Ctrl+Shift+S", "F5"),
/// `KeyAccelerator` a character ("Ctrl++", "Ctrl+€"). Strings are tried as the first, then the second.
enum ParsedAccel {
    Code(Accelerator),
    Key(KeyAccelerator),
}

fn parse_accel(s: *const c_char) -> Result<Option<ParsedAccel>, String> {
    let Some(text) = opt_string(s) else { return Ok(None) };
    if let Ok(a) = text.parse::<Accelerator>() {
        return Ok(Some(ParsedAccel::Code(a)));
    }
    text.parse::<KeyAccelerator>()
        .map(|k| Some(ParsedAccel::Key(k)))
        .map_err(|e| format!("invalid accelerator \"{text}\": {e}"))
}

/// Apply an accelerator (or clear it with null) on an item that supports one.
fn apply_accel(kind: &MenuItemKind, accel: Option<ParsedAccel>) -> bool {
    macro_rules! apply {
        ($item:expr) => {
            match accel {
                None => $item.set_accelerator(None),
                Some(ParsedAccel::Code(a)) => $item.set_accelerator(Some(a)),
                Some(ParsedAccel::Key(k)) => $item.set_key_accelerator(Some(k)),
            }
        };
    }
    let result = match kind {
        MenuItemKind::MenuItem(i) => apply!(i),
        MenuItemKind::Check(i) => apply!(i),
        MenuItemKind::Icon(i) => apply!(i),
        _ => return false,
    };
    match result {
        Ok(()) => true,
        Err(e) => {
            eprintln!("[wry-native] set accelerator failed: {e}");
            false
        }
    }
}

/// Parse an accelerator for a constructor: physical-key accelerators go straight into the
/// constructor; character accelerators are applied after creation.
fn split_accel(s: *const c_char) -> Result<(Option<Accelerator>, Option<KeyAccelerator>), String> {
    Ok(match parse_accel(s)? {
        None => (None, None),
        Some(ParsedAccel::Code(a)) => (Some(a), None),
        Some(ParsedAccel::Key(k)) => (None, Some(k)),
    })
}

fn decode_icon(data: *const u8, len: c_int) -> Option<Icon> {
    if data.is_null() || len <= 0 {
        return None;
    }
    let bytes = unsafe { std::slice::from_raw_parts(data, len as usize) };
    let img = match image::load_from_memory(bytes) {
        Ok(img) => img.to_rgba8(),
        Err(e) => {
            eprintln!("[wry-native] menu icon: image decode failed: {e}");
            return None;
        }
    };
    let (w, h) = img.dimensions();
    match Icon::from_rgba(img.into_raw(), w, h) {
        Ok(icon) => Some(icon),
        Err(e) => {
            eprintln!("[wry-native] menu icon: Icon::from_rgba failed: {e}");
            None
        }
    }
}

/// Named native icons in the order of the C# `WryNativeIcon` enum.
const NATIVE_ICONS: &[NativeIcon] = &[
    NativeIcon::Add, NativeIcon::Advanced, NativeIcon::Bluetooth, NativeIcon::Bookmarks,
    NativeIcon::Caution, NativeIcon::ColorPanel, NativeIcon::ColumnView, NativeIcon::Computer,
    NativeIcon::EnterFullScreen, NativeIcon::Everyone, NativeIcon::ExitFullScreen, NativeIcon::FlowView,
    NativeIcon::Folder, NativeIcon::FolderBurnable, NativeIcon::FolderSmart,
    NativeIcon::FollowLinkFreestanding, NativeIcon::FontPanel, NativeIcon::GoLeft, NativeIcon::GoRight,
    NativeIcon::Home, NativeIcon::IChatTheater, NativeIcon::IconView, NativeIcon::Info,
    NativeIcon::InvalidDataFreestanding, NativeIcon::LeftFacingTriangle, NativeIcon::ListView,
    NativeIcon::LockLocked, NativeIcon::LockUnlocked, NativeIcon::MenuMixedState, NativeIcon::MenuOnState,
    NativeIcon::MobileMe, NativeIcon::MultipleDocuments, NativeIcon::Network, NativeIcon::Path,
    NativeIcon::PreferencesGeneral, NativeIcon::QuickLook, NativeIcon::RefreshFreestanding,
    NativeIcon::Refresh, NativeIcon::Remove, NativeIcon::RevealFreestanding,
    NativeIcon::RightFacingTriangle, NativeIcon::Share, NativeIcon::Slideshow, NativeIcon::SmartBadge,
    NativeIcon::StatusAvailable, NativeIcon::StatusNone, NativeIcon::StatusPartiallyAvailable,
    NativeIcon::StatusUnavailable, NativeIcon::StopProgressFreestanding, NativeIcon::StopProgress,
    NativeIcon::TrashEmpty, NativeIcon::TrashFull, NativeIcon::User, NativeIcon::UserAccounts,
    NativeIcon::UserGroup, NativeIcon::UserGuest,
];

/// kind < 0: no icon. 0..N: a named icon. N (== NATIVE_ICONS.len()): raw, from `raw_id` on
/// Windows (a SHSTOCKICONID) or `raw_name` elsewhere (an icon name).
#[allow(unused_variables)]
fn native_icon_from_c(kind: c_int, raw_id: c_int, raw_name: *const c_char) -> Option<NativeIcon> {
    if kind < 0 {
        return None;
    }
    let k = kind as usize;
    if k < NATIVE_ICONS.len() {
        #[allow(clippy::clone_on_copy)] // Copy on Windows only
        return Some(NATIVE_ICONS[k].clone());
    }
    #[cfg(target_os = "windows")]
    return Some(NativeIcon::from_id(raw_id));
    #[cfg(not(target_os = "windows"))]
    return opt_string(raw_name).map(NativeIcon::from_name);
}

// ---------------------------------------------------------------------------
// Event loop integration (called from lib.rs)
// ---------------------------------------------------------------------------

/// Route every muda click into the event loop, so the C callback runs inside `wry_app_run` like
/// every other event. muda's handler is process-wide; the newest app wins.
pub(crate) fn install_event_handler(proxy: EventLoopProxy<UserEvent>) {
    let proxy = Mutex::new(proxy);
    MenuEvent::set_event_handler(Some(Arc::new(move |event: MenuEvent| {
        if let Ok(p) = proxy.lock() {
            log_err!(p.send_event(UserEvent::MenuEvent { id: event.id.0 }), "menu event");
        }
    })));
}

pub(crate) fn remove_event_handler() {
    MenuEvent::set_event_handler(None);
}

/// Whether a menu event came from the stand-in for the predefined Quit item (Windows and Linux;
/// always false on macOS, where the real one is used). Main thread only.
pub(crate) fn is_quit_item(id: &str) -> bool {
    #[cfg(not(target_os = "macos"))]
    return QUIT_IDS.with(|q| q.borrow().contains(id));
    #[cfg(target_os = "macos")]
    {
        let _ = id;
        false
    }
}

/// Windows message hook (tao `with_msg_hook`): turn key presses into menu commands for the
/// menu attached to the message's top-level window. Returns true if the message was consumed.
#[cfg(target_os = "windows")]
pub(crate) fn translate_accelerator(msg: *const c_void) -> bool {
    use windows::Win32::UI::WindowsAndMessaging::{
        GetAncestor, TranslateAcceleratorW, GA_ROOT, HACCEL, MSG, WM_KEYDOWN, WM_SYSKEYDOWN,
    };
    if msg.is_null() {
        return false;
    }
    let msg = unsafe { &*(msg as *const MSG) };
    if msg.message != WM_KEYDOWN && msg.message != WM_SYSKEYDOWN {
        return false;
    }
    let root = unsafe { GetAncestor(msg.hwnd, GA_ROOT) };
    if root.is_invalid() {
        return false;
    }
    // Copy the table out first: translating sends WM_COMMAND synchronously.
    let haccel = HWND_MENUS.with(|m| m.borrow().get(&(root.0 as isize)).map(|menu| menu.haccel()));
    match haccel {
        Some(h) if h != 0 => unsafe { TranslateAcceleratorW(root, HACCEL(h as _), msg) != 0 },
        _ => false,
    }
}

/// Windows: while the webview has focus, key presses go to WebView2's browser process and never
/// reach our message loop (so `translate_accelerator` never sees them). WebView2 reports them to
/// the host through the controller's AcceleratorKeyPressed event instead: translate them there,
/// and mark a key handled when it matched a menu item, so the page does not also get it.
/// Registered for every webview; it does nothing while the window has no menu.
#[cfg(target_os = "windows")]
pub(crate) fn hook_webview_accelerators(webview: &wry::WebView, hwnd: isize) {
    use webview2_com::AcceleratorKeyPressedEventHandler;
    use webview2_com::Microsoft::Web::WebView2::Win32::{
        COREWEBVIEW2_KEY_EVENT_KIND, COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN,
        COREWEBVIEW2_KEY_EVENT_KIND_SYSTEM_KEY_DOWN,
    };
    use windows::Win32::Foundation::{HWND, LPARAM, WPARAM};
    use windows::Win32::UI::WindowsAndMessaging::{MSG, WM_KEYDOWN, WM_SYSKEYDOWN};
    use wry::WebViewExtWindows;

    let handler = AcceleratorKeyPressedEventHandler::create(Box::new(move |_, args| {
        let Some(args) = args else { return Ok(()) };
        let mut kind = COREWEBVIEW2_KEY_EVENT_KIND::default();
        unsafe { args.KeyEventKind(&mut kind)? };
        let message = if kind == COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN {
            WM_KEYDOWN
        } else if kind == COREWEBVIEW2_KEY_EVENT_KIND_SYSTEM_KEY_DOWN {
            WM_SYSKEYDOWN
        } else {
            return Ok(());
        };
        let (mut vk, mut lparam) = (0u32, 0i32);
        unsafe {
            args.VirtualKey(&mut vk)?;
            args.KeyEventLParam(&mut lparam)?;
        }
        let msg = MSG {
            hwnd: HWND(hwnd as _),
            message,
            wParam: WPARAM(vk as usize),
            lParam: LPARAM(lparam as isize),
            ..Default::default()
        };
        if translate_accelerator(&msg as *const MSG as *const c_void) {
            unsafe { args.SetHandled(true)? };
        }
        Ok(())
    }));
    let mut token = 0i64;
    log_err!(
        unsafe { webview.controller().add_AcceleratorKeyPressed(&handler, &mut token) },
        "add_AcceleratorKeyPressed"
    );
}

/// Subclass id of `disabled_accel_filter` (any value distinct from muda's own ids works).
#[cfg(target_os = "windows")]
const ACCEL_FILTER_ID: usize = 0x5752_594D; // "WRYM"

/// Windows: drop accelerator commands for disabled items. `TranslateAcceleratorW` skips a disabled
/// item only when it finds it in the window's attached menu, and muda hides the bar by detaching
/// it (`SetMenu(hwnd, NULL)`), after which the command is sent anyway and muda fires the item
/// without checking its state (toggling a check item too). `hmenu` is the bar's menu handle, which
/// muda keeps up to date while hidden. An accelerator WM_COMMAND has HIWORD(wParam) == 1.
#[cfg(target_os = "windows")]
unsafe extern "system" fn disabled_accel_filter(
    hwnd: windows::Win32::Foundation::HWND,
    msg: u32,
    wparam: windows::Win32::Foundation::WPARAM,
    lparam: windows::Win32::Foundation::LPARAM,
    _id: usize,
    hmenu: usize,
) -> windows::Win32::Foundation::LRESULT {
    use windows::Win32::Foundation::LRESULT;
    use windows::Win32::UI::Shell::DefSubclassProc;
    use windows::Win32::UI::WindowsAndMessaging::{
        GetMenuState, HMENU, MF_BYCOMMAND, MF_DISABLED, MF_GRAYED, WM_COMMAND,
    };
    if msg == WM_COMMAND && (wparam.0 >> 16) & 0xFFFF == 1 && lparam.0 == 0 {
        let cmd = (wparam.0 & 0xFFFF) as u32;
        let state = unsafe { GetMenuState(HMENU(hmenu as _), cmd, MF_BYCOMMAND) };
        if state != u32::MAX && state & (MF_DISABLED.0 | MF_GRAYED.0) != 0 {
            return LRESULT(0);
        }
    }
    unsafe { DefSubclassProc(hwnd, msg, wparam, lparam) }
}

// ---------------------------------------------------------------------------
// Window attachment (shared by the C API and window creation)
// ---------------------------------------------------------------------------

/// What a window needs to detach its menu later, even after the tao window is gone.
/// Never built on macOS, where menus belong to the app.
#[cfg_attr(target_os = "macos", allow(dead_code))]
pub(crate) struct AttachedMenu {
    menu: Menu,
    #[cfg(target_os = "windows")]
    hwnd: isize,
}

/// Attach `menu` as the menu bar of a tao window. Windows and Linux only; on macOS the menu bar
/// belongs to the app (`wry_app_set_menu`). On Linux the bar goes at the top of the window's
/// default GTK box, above the webview.
pub(crate) fn attach(window: &tao::window::Window, menu: &Menu) -> Result<AttachedMenu, String> {
    #[cfg(target_os = "windows")]
    {
        use tao::platform::windows::WindowExtWindows;
        use windows::Win32::Foundation::HWND;
        use windows::Win32::UI::Shell::SetWindowSubclass;
        use windows::Win32::UI::WindowsAndMessaging::GetMenu;
        let hwnd = window.hwnd();
        unsafe { menu.init_for_hwnd(hwnd) }.map_err(|e| e.to_string())?;
        HWND_MENUS.with(|m| m.borrow_mut().insert(hwnd, menu.clone()));
        // init_for_hwnd just made muda's bar the window menu; hand it to the filter. Installed
        // after muda's subclass, so it sees WM_COMMAND first.
        let hmenu = unsafe { GetMenu(HWND(hwnd as _)) };
        if !hmenu.is_invalid() {
            let ok = unsafe {
                SetWindowSubclass(HWND(hwnd as _), Some(disabled_accel_filter), ACCEL_FILTER_ID, hmenu.0 as usize)
            };
            if !ok.as_bool() {
                eprintln!("[wry-native] SetWindowSubclass (menu accelerator filter) failed");
            }
        }
        Ok(AttachedMenu { menu: menu.clone(), hwnd })
    }
    #[cfg(target_os = "linux")]
    {
        use gtk::prelude::{WidgetExt, WidgetExtManual};
        use tao::platform::unix::WindowExtUnix;
        menu.init_for_gtk_window(window.gtk_window(), window.default_vbox())
            .map_err(|e| e.to_string())?;
        // Keep accelerators working while the bar is hidden, as they do on Windows. GTK lets an
        // item's accelerator fire only if every ancestor up to the menu bar "can activate accels",
        // and the bar's default answer is "only while drawable", so hiding it disables them all.
        // This signal is GTK's documented override point; the bar is created once per window and
        // survives hide/show, so connecting once here is enough.
        if let Some(bar) = menu.clone().gtk_menubar_for_gtk_window(window.gtk_window()) {
            bar.connect_can_activate_accel(|bar, _| bar.is_sensitive());
        }
        Ok(AttachedMenu { menu: menu.clone() })
    }
    #[cfg(not(any(target_os = "windows", target_os = "linux")))]
    {
        let _ = (window, menu);
        Err("window menus are not supported on this platform; use the app menu".to_string())
    }
}

/// Attach `menu` to a live window, replacing any previous one.
pub(crate) fn attach_to_window(win: &mut WryWindow, menu: &Menu) -> bool {
    detach_from_window(win);
    let Some(ref window) = win.window else { return false };
    match attach(window, menu) {
        Ok(a) => {
            win.menu = Some(a);
            true
        }
        Err(e) => {
            eprintln!("[wry-native] attach menu failed: {e}");
            false
        }
    }
}

/// Detach the window's menu bar, if any. Safe to call after the tao window was destroyed.
pub(crate) fn detach_from_window(win: &mut WryWindow) {
    let Some(attached) = win.menu.take() else { return };
    #[cfg(target_os = "windows")]
    {
        use windows::Win32::Foundation::HWND;
        use windows::Win32::UI::WindowsAndMessaging::IsWindow;
        HWND_MENUS.with(|m| m.borrow_mut().remove(&attached.hwnd));
        // A window the OS already destroyed has nothing left to detach
        if unsafe { IsWindow(Some(HWND(attached.hwnd as _))) }.as_bool() {
            use windows::Win32::UI::Shell::RemoveWindowSubclass;
            let _ = unsafe {
                RemoveWindowSubclass(HWND(attached.hwnd as _), Some(disabled_accel_filter), ACCEL_FILTER_ID)
            };
            log_err!(unsafe { attached.menu.remove_for_hwnd(attached.hwnd) }, "remove menu");
        }
    }
    #[cfg(target_os = "linux")]
    if let Some(ref window) = win.window {
        use tao::platform::unix::WindowExtUnix;
        log_err!(attached.menu.remove_for_gtk_window(window.gtk_window()), "remove menu");
    }
    #[cfg(not(any(target_os = "windows", target_os = "linux")))]
    let _ = attached;
}

// ===========================================================================
// EXPORTED C API
// ===========================================================================

// ---------------------------------------------------------------------------
// Creation and lifetime
// ---------------------------------------------------------------------------

/// Create a root menu (a menu bar, or a context menu). `id`: optional string ID (null = generated).
/// Returns a handle, 0 on failure. Main thread only, like every function here.
#[no_mangle]
pub extern "C" fn wry_menu_new(id: *const c_char) -> u64 {
    let menu = match opt_string(id) {
        Some(id) => Menu::with_id(id),
        None => Menu::new(),
    };
    register(Entry::Menu(menu))
}

/// Create a submenu.
#[no_mangle]
pub extern "C" fn wry_submenu_new(id: *const c_char, text: *const c_char, enabled: bool) -> u64 {
    let text = unsafe { c_str_to_string(text) };
    let sub = match opt_string(id) {
        Some(id) => Submenu::with_id(id, text, enabled),
        None => Submenu::new(text, enabled),
    };
    register(Entry::Item(MenuItemKind::Submenu(sub)))
}

/// Create a normal menu item. `accelerator`: e.g. "CmdOrCtrl+Shift+S", "F5", "Ctrl++"; null = none.
/// Returns 0 if the accelerator cannot be parsed.
#[no_mangle]
pub extern "C" fn wry_menu_item_new(
    id: *const c_char,
    text: *const c_char,
    enabled: bool,
    accelerator: *const c_char,
) -> u64 {
    let text = unsafe { c_str_to_string(text) };
    let (accel, key_accel) = match split_accel(accelerator) {
        Ok(a) => a,
        Err(e) => {
            eprintln!("[wry-native] wry_menu_item_new: {e}");
            return 0;
        }
    };
    let item = match opt_string(id) {
        Some(id) => MenuItem::with_id(id, text, enabled, accel),
        None => MenuItem::new(text, enabled, accel),
    };
    if key_accel.is_some() {
        log_err!(item.set_key_accelerator(key_accel), "set_key_accelerator");
    }
    register(Entry::Item(MenuItemKind::MenuItem(item)))
}

/// Create a check menu item. Clicking it toggles its checked state before the click is reported.
#[no_mangle]
pub extern "C" fn wry_check_menu_item_new(
    id: *const c_char,
    text: *const c_char,
    enabled: bool,
    checked: bool,
    accelerator: *const c_char,
) -> u64 {
    let text = unsafe { c_str_to_string(text) };
    let (accel, key_accel) = match split_accel(accelerator) {
        Ok(a) => a,
        Err(e) => {
            eprintln!("[wry-native] wry_check_menu_item_new: {e}");
            return 0;
        }
    };
    let item = match opt_string(id) {
        Some(id) => CheckMenuItem::with_id(id, text, enabled, checked, accel),
        None => CheckMenuItem::new(text, enabled, checked, accel),
    };
    if key_accel.is_some() {
        log_err!(item.set_key_accelerator(key_accel), "set_key_accelerator");
    }
    register(Entry::Item(MenuItemKind::Check(item)))
}

/// Create a menu item with an icon. `icon_data`: PNG/ICO/JPEG/BMP/GIF bytes, null = no icon
/// (set one later with wry_menu_item_set_icon or wry_menu_item_set_native_icon).
#[no_mangle]
pub extern "C" fn wry_icon_menu_item_new(
    id: *const c_char,
    text: *const c_char,
    enabled: bool,
    icon_data: *const u8,
    icon_data_len: c_int,
    accelerator: *const c_char,
) -> u64 {
    let text = unsafe { c_str_to_string(text) };
    let (accel, key_accel) = match split_accel(accelerator) {
        Ok(a) => a,
        Err(e) => {
            eprintln!("[wry-native] wry_icon_menu_item_new: {e}");
            return 0;
        }
    };
    let icon = decode_icon(icon_data, icon_data_len);
    let item = match opt_string(id) {
        Some(id) => IconMenuItem::with_id(id, text, enabled, icon, accel),
        None => IconMenuItem::new(text, enabled, icon, accel),
    };
    if key_accel.is_some() {
        log_err!(item.set_key_accelerator(key_accel), "set_key_accelerator");
    }
    register(Entry::Item(MenuItemKind::Icon(item)))
}

/// Metadata for the predefined "About" item. All strings are optional (null = not set);
/// `authors` is newline-separated. Which fields show depends on the platform.
#[repr(C)]
pub struct WryAboutMetadata {
    pub name: *const c_char,
    pub version: *const c_char,
    pub short_version: *const c_char,
    pub authors: *const c_char,
    pub comments: *const c_char,
    pub copyright: *const c_char,
    pub license: *const c_char,
    pub website: *const c_char,
    pub website_label: *const c_char,
    pub credits: *const c_char,
    pub icon_data: *const u8,
    pub icon_data_len: c_int,
}

fn about_from_c(m: *const WryAboutMetadata) -> Option<AboutMetadata> {
    if m.is_null() {
        return None;
    }
    let m = unsafe { &*m };
    Some(AboutMetadata {
        name: opt_string(m.name),
        version: opt_string(m.version),
        short_version: opt_string(m.short_version),
        authors: opt_string(m.authors).map(|a| a.lines().map(str::to_string).collect()),
        comments: opt_string(m.comments),
        copyright: opt_string(m.copyright),
        license: opt_string(m.license),
        website: opt_string(m.website),
        website_label: opt_string(m.website_label),
        credits: opt_string(m.credits),
        icon: decode_icon(m.icon_data, m.icon_data_len),
    })
}

/// Create a predefined (OS-provided) item. `text`: optional label override (null = OS default;
/// required for a section header). `about`: only used by kind 22 (About), may be null.
///
/// kind: 0 Separator, 1 SectionHeader, 2 Copy, 3 Cut, 4 Paste, 5 PasteAndMatchStyle, 6 Delete,
/// 7 SelectAll, 8 Undo, 9 Redo, 10 Minimize, 11 Maximize, 12 Zoom, 13 ActualSize, 14 ZoomIn,
/// 15 ZoomOut, 16 Fullscreen, 17 Hide, 18 HideOthers, 19 ShowAll, 20 CloseWindow, 21 Quit,
/// 22 About, 23 Services, 24 BringAllToFront, 25 StartSpeaking, 26 StopSpeaking,
/// 27 StartDictation, 28 EmojiAndSymbols. Returns 0 for an unknown kind.
#[no_mangle]
pub extern "C" fn wry_predefined_menu_item_new(
    kind: c_int,
    text: *const c_char,
    about: *const WryAboutMetadata,
) -> u64 {
    let text = opt_string(text);
    let t = text.as_deref();
    // Quit on Windows and Linux: muda's version calls PostQuitMessage (Windows), which ends the
    // loop with no ExitRequested and no chance to cancel, and does nothing at all on GTK. Use a
    // plain item instead, which the run loop turns into an exit request (see is_quit_item).
    // Default labels match muda's. macOS keeps the real one (NSApp terminate:, Cmd+Q).
    #[cfg(not(target_os = "macos"))]
    if kind == 21 {
        let default_text = if cfg!(target_os = "windows") { "&Exit" } else { "&Quit" };
        let item = MenuItem::new(t.unwrap_or(default_text), true, None);
        QUIT_IDS.with(|q| q.borrow_mut().insert(item.id().0.clone()));
        return register(Entry::Item(MenuItemKind::MenuItem(item)));
    }
    let item = match kind {
        0 => PredefinedMenuItem::separator(),
        1 => PredefinedMenuItem::section_header(t.unwrap_or("")),
        2 => PredefinedMenuItem::copy(t),
        3 => PredefinedMenuItem::cut(t),
        4 => PredefinedMenuItem::paste(t),
        5 => PredefinedMenuItem::paste_and_match_style(t),
        6 => PredefinedMenuItem::delete(t),
        7 => PredefinedMenuItem::select_all(t),
        8 => PredefinedMenuItem::undo(t),
        9 => PredefinedMenuItem::redo(t),
        10 => PredefinedMenuItem::minimize(t),
        11 => PredefinedMenuItem::maximize(t),
        12 => PredefinedMenuItem::zoom(t),
        13 => PredefinedMenuItem::actual_size(t),
        14 => PredefinedMenuItem::zoom_in(t),
        15 => PredefinedMenuItem::zoom_out(t),
        16 => PredefinedMenuItem::fullscreen(t),
        17 => PredefinedMenuItem::hide(t),
        18 => PredefinedMenuItem::hide_others(t),
        19 => PredefinedMenuItem::show_all(t),
        20 => PredefinedMenuItem::close_window(t),
        21 => PredefinedMenuItem::quit(t),
        22 => PredefinedMenuItem::about(t, about_from_c(about)),
        23 => PredefinedMenuItem::services(t),
        24 => PredefinedMenuItem::bring_all_to_front(t),
        25 => PredefinedMenuItem::start_speaking(t),
        26 => PredefinedMenuItem::stop_speaking(t),
        27 => PredefinedMenuItem::start_dictation(t),
        28 => PredefinedMenuItem::emoji_and_symbols(t),
        _ => {
            eprintln!("[wry-native] wry_predefined_menu_item_new: unknown kind {kind}");
            return 0;
        }
    };
    register(Entry::Item(MenuItemKind::Predefined(item)))
}

/// Release a handle. The object lives on while a menu or window still uses it.
#[no_mangle]
pub extern "C" fn wry_menu_free(handle: u64) {
    REGISTRY.with(|r| r.borrow_mut().remove(&handle));
}

/// Return the object's string ID (the value menu events report). Free with wry_string_free.
#[no_mangle]
pub extern "C" fn wry_menu_get_id(handle: u64) -> *mut c_char {
    match lookup(handle) {
        Some(Entry::Menu(m)) => to_c_string(&m.id().0),
        Some(Entry::Item(k)) => to_c_string(&k.id().0),
        None => std::ptr::null_mut(),
    }
}

// ---------------------------------------------------------------------------
// Containers (root menus and submenus)
// ---------------------------------------------------------------------------

/// Insert `item` at `position` in a menu or submenu; a position past the end appends.
#[no_mangle]
pub extern "C" fn wry_menu_insert(container: u64, item: u64, position: c_int) -> bool {
    let (Some(c), Some(i)) = (lookup_container(container), lookup_item(item)) else { return false };
    let child = as_dyn_item(&i);
    let result = match &c {
        Container::Menu(m) => {
            let len = m.items().len();
            if position < 0 || position as usize >= len { m.append(child) } else { m.insert(child, position as usize) }
        }
        Container::Submenu(s) => {
            let len = s.items().len();
            if position < 0 || position as usize >= len { s.append(child) } else { s.insert(child, position as usize) }
        }
    };
    match result {
        Ok(()) => true,
        Err(e) => {
            eprintln!("[wry-native] wry_menu_insert failed: {e}");
            false
        }
    }
}

/// Append `item` to a menu or submenu.
#[no_mangle]
pub extern "C" fn wry_menu_append(container: u64, item: u64) -> bool {
    wry_menu_insert(container, item, -1)
}

/// Remove `item` from a menu or submenu.
#[no_mangle]
pub extern "C" fn wry_menu_remove(container: u64, item: u64) -> bool {
    let (Some(c), Some(i)) = (lookup_container(container), lookup_item(item)) else { return false };
    let child = as_dyn_item(&i);
    let result = match &c {
        Container::Menu(m) => m.remove(child),
        Container::Submenu(s) => s.remove(child),
    };
    match result {
        Ok(()) => true,
        Err(e) => {
            eprintln!("[wry-native] wry_menu_remove failed: {e}");
            false
        }
    }
}

/// Remove the item at `position` from a menu or submenu.
#[no_mangle]
pub extern "C" fn wry_menu_remove_at(container: u64, position: c_int) -> bool {
    if position < 0 {
        return false;
    }
    match lookup_container(container) {
        Some(Container::Menu(m)) => m.remove_at(position as usize).is_some(),
        Some(Container::Submenu(s)) => s.remove_at(position as usize).is_some(),
        None => false,
    }
}

/// Number of items in a menu or submenu, -1 for an invalid handle.
#[no_mangle]
pub extern "C" fn wry_menu_item_count(container: u64) -> c_int {
    match lookup_container(container) {
        Some(Container::Menu(m)) => m.items().len() as c_int,
        Some(Container::Submenu(s)) => s.items().len() as c_int,
        None => -1,
    }
}

// ---------------------------------------------------------------------------
// Item properties
// ---------------------------------------------------------------------------

/// Item label. Free with wry_string_free. Null for a root menu or invalid handle.
#[no_mangle]
pub extern "C" fn wry_menu_item_get_text(handle: u64) -> *mut c_char {
    let Some(k) = lookup_item(handle) else { return std::ptr::null_mut() };
    let text = match &k {
        MenuItemKind::MenuItem(i) => i.text(),
        MenuItemKind::Submenu(i) => i.text(),
        MenuItemKind::Predefined(i) => i.text(),
        MenuItemKind::Check(i) => i.text(),
        MenuItemKind::Icon(i) => i.text(),
    };
    to_c_string(&text)
}

/// Set the item label. On Windows and Linux, `&` marks the mnemonic (e.g. "&File").
#[no_mangle]
pub extern "C" fn wry_menu_item_set_text(handle: u64, text: *const c_char) -> bool {
    let Some(k) = lookup_item(handle) else { return false };
    let text = unsafe { c_str_to_string(text) };
    match &k {
        MenuItemKind::MenuItem(i) => i.set_text(text),
        MenuItemKind::Submenu(i) => i.set_text(text),
        MenuItemKind::Predefined(i) => i.set_text(text),
        MenuItemKind::Check(i) => i.set_text(text),
        MenuItemKind::Icon(i) => i.set_text(text),
    }
    true
}

/// Whether the item is enabled. Predefined items report true.
#[no_mangle]
pub extern "C" fn wry_menu_item_is_enabled(handle: u64) -> bool {
    match lookup_item(handle) {
        Some(MenuItemKind::MenuItem(i)) => i.is_enabled(),
        Some(MenuItemKind::Submenu(i)) => i.is_enabled(),
        Some(MenuItemKind::Check(i)) => i.is_enabled(),
        Some(MenuItemKind::Icon(i)) => i.is_enabled(),
        Some(MenuItemKind::Predefined(_)) => true,
        None => false,
    }
}

/// Enable or disable the item. Returns false for predefined items (not supported by muda).
#[no_mangle]
pub extern "C" fn wry_menu_item_set_enabled(handle: u64, enabled: bool) -> bool {
    match lookup_item(handle) {
        Some(MenuItemKind::MenuItem(i)) => i.set_enabled(enabled),
        Some(MenuItemKind::Submenu(i)) => i.set_enabled(enabled),
        Some(MenuItemKind::Check(i)) => i.set_enabled(enabled),
        Some(MenuItemKind::Icon(i)) => i.set_enabled(enabled),
        _ => return false,
    }
    true
}

/// Checked state of a check item (false for other kinds).
#[no_mangle]
pub extern "C" fn wry_menu_item_is_checked(handle: u64) -> bool {
    match lookup_item(handle) {
        Some(MenuItemKind::Check(i)) => i.is_checked(),
        _ => false,
    }
}

/// Set the checked state of a check item.
#[no_mangle]
pub extern "C" fn wry_menu_item_set_checked(handle: u64, checked: bool) -> bool {
    match lookup_item(handle) {
        Some(MenuItemKind::Check(i)) => {
            i.set_checked(checked);
            true
        }
        _ => false,
    }
}

/// Set (or with null, clear) the accelerator of a normal, check or icon item.
#[no_mangle]
pub extern "C" fn wry_menu_item_set_accelerator(handle: u64, accelerator: *const c_char) -> bool {
    let Some(k) = lookup_item(handle) else { return false };
    match parse_accel(accelerator) {
        Ok(a) => apply_accel(&k, a),
        Err(e) => {
            eprintln!("[wry-native] wry_menu_item_set_accelerator: {e}");
            false
        }
    }
}

/// Set (or with null data, clear) the icon of an icon item or a submenu.
/// Bytes are PNG/ICO/JPEG/BMP/GIF. Returns false if the data cannot be decoded.
#[no_mangle]
pub extern "C" fn wry_menu_item_set_icon(handle: u64, icon_data: *const u8, icon_data_len: c_int) -> bool {
    let clearing = icon_data.is_null() || icon_data_len <= 0;
    let icon = decode_icon(icon_data, icon_data_len);
    if !clearing && icon.is_none() {
        return false;
    }
    match lookup_item(handle) {
        Some(MenuItemKind::Icon(i)) => i.set_icon(icon),
        Some(MenuItemKind::Submenu(i)) => i.set_icon(icon),
        _ => return false,
    }
    true
}

/// Set (or with kind < 0, clear) an OS-provided icon on an icon item or a submenu.
/// See `native_icon_from_c` for how kind / raw_id / raw_name are read.
#[no_mangle]
pub extern "C" fn wry_menu_item_set_native_icon(
    handle: u64,
    kind: c_int,
    raw_id: c_int,
    raw_name: *const c_char,
) -> bool {
    let icon = native_icon_from_c(kind, raw_id, raw_name);
    match lookup_item(handle) {
        Some(MenuItemKind::Icon(i)) => i.set_native_icon(icon),
        Some(MenuItemKind::Submenu(i)) => i.set_native_icon(icon),
        _ => return false,
    }
    true
}

/// macOS: set (or with null data, clear) an icon on an icon item or submenu as a template image,
/// which adapts to light/dark menus. Elsewhere this sets a normal icon.
#[no_mangle]
pub extern "C" fn wry_menu_item_set_icon_template(
    handle: u64,
    icon_data: *const u8,
    icon_data_len: c_int,
) -> bool {
    #[cfg(target_os = "macos")]
    {
        let icon = decode_icon(icon_data, icon_data_len);
        match lookup_item(handle) {
            Some(MenuItemKind::Icon(i)) => i.set_icon_templated(icon),
            Some(MenuItemKind::Submenu(i)) => i.set_icon_templated(icon),
            _ => return false,
        }
        true
    }
    #[cfg(not(target_os = "macos"))]
    wry_menu_item_set_icon(handle, icon_data, icon_data_len)
}

/// macOS: make this submenu the app's "Window" menu (AppKit then lists open windows in it).
/// No-op returning false elsewhere.
#[no_mangle]
pub extern "C" fn wry_submenu_set_as_windows_menu_for_nsapp(handle: u64) -> bool {
    #[cfg(target_os = "macos")]
    if let Some(MenuItemKind::Submenu(s)) = lookup_item(handle) {
        s.set_as_windows_menu_for_nsapp();
        return true;
    }
    let _ = handle;
    false
}

/// macOS: make this submenu the app's "Help" menu (AppKit adds a search field to it).
/// No-op returning false elsewhere.
#[no_mangle]
pub extern "C" fn wry_submenu_set_as_help_menu_for_nsapp(handle: u64) -> bool {
    #[cfg(target_os = "macos")]
    if let Some(MenuItemKind::Submenu(s)) = lookup_item(handle) {
        s.set_as_help_menu_for_nsapp();
        return true;
    }
    let _ = handle;
    false
}

/// The platform menu behind a root menu or submenu, as a borrowed pointer valid while the menu
/// exists: Windows `HMENU` (popup), macOS `NSMenu*`, Linux `GtkMenu*` (context menu). Null otherwise.
#[no_mangle]
pub extern "C" fn wry_menu_get_native_handle(handle: u64) -> *mut c_void {
    with_context_menu(handle, |cm| {
        #[cfg(target_os = "windows")]
        return cm.hpopupmenu() as *mut c_void;
        #[cfg(target_os = "macos")]
        return cm.ns_menu();
        #[cfg(target_os = "linux")]
        {
            use gtk::glib::object::ObjectType;
            return cm.gtk_context_menu().as_ptr() as *mut c_void;
        }
        #[cfg(not(any(target_os = "windows", target_os = "macos", target_os = "linux")))]
        {
            let _ = cm;
            std::ptr::null_mut()
        }
    })
    .unwrap_or(std::ptr::null_mut())
}

// ---------------------------------------------------------------------------
// Attaching menus to windows and the app
// ---------------------------------------------------------------------------

/// Set (menu != 0) or remove (menu == 0) the window's menu bar. Windows and Linux only;
/// returns false on macOS, where the menu bar belongs to the app (wry_app_set_menu).
/// One menu may be attached to several windows.
#[no_mangle]
pub extern "C" fn wry_window_set_menu(win: *mut WryWindow, menu: u64) -> bool {
    if win.is_null() {
        return false;
    }
    let win = unsafe { &mut *win };
    if menu == 0 {
        detach_from_window(win);
        return true;
    }
    match lookup_menu(menu) {
        Some(m) => attach_to_window(win, &m),
        None => false,
    }
}

/// Show or hide the window's menu bar without detaching it. Windows and Linux only.
#[no_mangle]
#[allow(clippy::needless_return)] // one return per platform branch
pub extern "C" fn wry_window_set_menu_visible(win: *mut WryWindow, visible: bool) -> bool {
    if win.is_null() {
        return false;
    }
    let win = unsafe { &*win };
    let (Some(attached), Some(window)) = (win.menu.as_ref(), win.window.as_ref()) else { return false };
    #[cfg(target_os = "windows")]
    {
        let _ = window;
        let r = unsafe {
            if visible { attached.menu.show_for_hwnd(attached.hwnd) } else { attached.menu.hide_for_hwnd(attached.hwnd) }
        };
        return r.is_ok();
    }
    #[cfg(target_os = "linux")]
    {
        use tao::platform::unix::WindowExtUnix;
        let w = window.gtk_window();
        let r = if visible { attached.menu.show_for_gtk_window(w) } else { attached.menu.hide_for_gtk_window(w) };
        return r.is_ok();
    }
    #[cfg(not(any(target_os = "windows", target_os = "linux")))]
    {
        let _ = (attached, window, visible);
        false
    }
}

/// Whether the window has a visible menu bar.
#[no_mangle]
#[allow(clippy::needless_return)] // one return per platform branch
pub extern "C" fn wry_window_is_menu_visible(win: *mut WryWindow) -> bool {
    if win.is_null() {
        return false;
    }
    let win = unsafe { &*win };
    let (Some(attached), Some(window)) = (win.menu.as_ref(), win.window.as_ref()) else { return false };
    #[cfg(target_os = "windows")]
    {
        let _ = window;
        return unsafe { attached.menu.is_visible_on_hwnd(attached.hwnd) };
    }
    #[cfg(target_os = "linux")]
    {
        use tao::platform::unix::WindowExtUnix;
        return attached.menu.is_visible_on_gtk_window(window.gtk_window());
    }
    #[cfg(not(any(target_os = "windows", target_os = "linux")))]
    {
        let _ = (attached, window);
        false
    }
}

/// Windows: menu bar theme for this window. theme: 0 = Dark, 1 = Light, 2 = Auto (follow the system).
/// Returns false on other platforms or when the window has no menu.
#[no_mangle]
pub extern "C" fn wry_window_set_menu_theme(win: *mut WryWindow, theme: c_int) -> bool {
    if win.is_null() {
        return false;
    }
    let win = unsafe { &*win };
    #[cfg(target_os = "windows")]
    if let Some(ref attached) = win.menu {
        use muda::MenuTheme;
        let t = match theme {
            0 => MenuTheme::Dark,
            1 => MenuTheme::Light,
            _ => MenuTheme::Auto,
        };
        return unsafe { attached.menu.set_theme_for_hwnd(attached.hwnd, t) }.is_ok();
    }
    let _ = (win, theme);
    false
}

/// Show a root menu or submenu as a context menu and wait until it closes.
/// `has_position` false = at the cursor; otherwise (x, y) in logical pixels from the window's
/// top-left content corner. Returns true if an item was chosen (its click arrives as a menu event).
#[no_mangle]
#[allow(clippy::needless_return)] // one return per platform branch
pub extern "C" fn wry_window_show_context_menu(
    win: *mut WryWindow,
    menu: u64,
    has_position: bool,
    x: f64,
    y: f64,
) -> bool {
    if win.is_null() {
        return false;
    }
    let win = unsafe { &*win };
    let Some(ref window) = win.window else { return false };
    let position = has_position.then(|| muda::dpi::Position::Logical(muda::dpi::LogicalPosition::new(x, y)));
    with_context_menu(menu, |cm| {
        #[cfg(target_os = "windows")]
        {
            use tao::platform::windows::WindowExtWindows;
            return unsafe { cm.show_context_menu_for_hwnd(window.hwnd(), position) };
        }
        #[cfg(target_os = "macos")]
        {
            use tao::platform::macos::WindowExtMacOS;
            return unsafe { cm.show_context_menu_for_nsview(window.ns_view() as _, position) };
        }
        #[cfg(target_os = "linux")]
        {
            use gtk::prelude::Cast;
            use tao::platform::unix::WindowExtUnix;
            let w: &gtk::Window = window.gtk_window().upcast_ref();
            return cm.show_context_menu_for_gtk_window(w, position);
        }
        #[cfg(not(any(target_os = "windows", target_os = "macos", target_os = "linux")))]
        {
            let _ = (cm, window, position);
            false
        }
    })
    .unwrap_or(false)
}

/// macOS: install (menu != 0) or remove (menu == 0) the app's menu bar, shared by all windows.
/// The first submenu becomes the application menu. Returns false on other platforms, where
/// menu bars belong to windows (wry_window_set_menu).
#[no_mangle]
pub extern "C" fn wry_app_set_menu(menu: u64) -> bool {
    #[cfg(target_os = "macos")]
    {
        APP_MENU.with(|current| {
            if let Some(old) = current.borrow_mut().take() {
                old.remove_for_nsapp();
            }
        });
        if menu == 0 {
            return true;
        }
        let Some(m) = lookup_menu(menu) else { return false };
        m.init_for_nsapp();
        APP_MENU.with(|current| *current.borrow_mut() = Some(m));
        return true;
    }
    #[cfg(not(target_os = "macos"))]
    {
        let _ = menu;
        false
    }
}
