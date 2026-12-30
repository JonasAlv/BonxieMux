mod dmabuf_caps;
mod keymap;
mod pacing;
mod protocol;

use pacing::{decide_frame_cb_action, read_interpolation_file, read_uncapped_file, FrameCbDecision};
use std::os::fd::{AsRawFd, OwnedFd, RawFd};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};
use uuid::Uuid;
use wayland_protocols::wp::cursor_shape::v1::server::wp_cursor_shape_manager_v1::WpCursorShapeManagerV1;
use wayland_protocols::wp::linux_dmabuf::zv1::server::zwp_linux_dmabuf_v1::ZwpLinuxDmabufV1;
use wayland_protocols::xdg::shell::server::{
    xdg_surface::XdgSurface,
    xdg_toplevel::XdgToplevel,
    xdg_wm_base::XdgWmBase,
};
use wayland_server::{
    backend::{ClientData, ClientId, DisconnectReason},
    protocol::{
        wl_buffer::WlBuffer,
        wl_callback::WlCallback,
        wl_compositor::WlCompositor,
        wl_data_device::WlDataDevice,
        wl_data_device_manager::WlDataDeviceManager,
        wl_data_offer::WlDataOffer,
        wl_keyboard::{KeyState, WlKeyboard},
        wl_output::{Mode, WlOutput},
        wl_pointer::{Axis, AxisSource, ButtonState, WlPointer},
        wl_seat::WlSeat,
        wl_shm::WlShm,
        wl_surface::WlSurface,
    },
    Display, DisplayHandle, ListeningSocket, Resource,
};

macro_rules! warn { ($($t:tt)*) => { eprintln!($($t)*); }; }

#[derive(Debug, Clone)]
pub struct DmabufPlane {
    pub fd: Arc<OwnedFd>,
    pub offset: u32,
    pub stride: u32,
    pub modifier: u64,
}

static NEXT_BUFFER_ID: AtomicU64 = AtomicU64::new(1);

#[derive(Debug, Clone)]
pub struct DmabufFrame {
    pub id: u64,
    pub width: u32,
    pub height: u32,
    pub fourcc: u32,
    pub planes: Vec<DmabufPlane>,
}

#[derive(Debug, Clone)]
pub struct PublishedDmabuf {
    pub serial: u64,
    pub frame: Arc<DmabufFrame>,
}

#[derive(Debug, Clone)]
pub struct ShmPoolData {
    pub fd: Arc<OwnedFd>,
    pub size: usize,
}

#[derive(Debug, Clone)]
pub struct ShmBufferData {
    pub pool: Arc<Mutex<ShmPoolData>>,
    pub offset: i32,
    pub width: i32,
    pub height: i32,
    pub stride: i32,
    pub is_opaque: bool,
}

#[derive(Debug, Clone)]
pub struct ShmFrame {
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub is_opaque: bool,
    pub pixels: Vec<u8>,
}

#[derive(Debug, Clone)]
pub struct PublishedShmFrame {
    pub serial: u64,
    pub frame: Arc<ShmFrame>,
}

#[derive(Debug, Clone)]
pub enum DmabufInput {
    PointerMotion { x: f64, y: f64 },
    PointerButton { button: u32, pressed: bool },
    PointerScroll { dx: f64, dy: f64 },
    Key { evdev_code: u32, pressed: bool },
    Resize { width: u32, height: u32 },
    SetRefreshMhz { mhz: u32 },
    SetUncapped { uncapped: bool },
    SetInterpolation { enabled: bool },
    SetVisible { visible: bool },
    SetClipboard { text: String },
}

pub type DmabufNotifyFn = extern "C" fn(usize);
pub type ClipboardCopyFn = extern "C" fn(usize, *const u8, usize);
pub type CursorShapeFn = extern "C" fn(usize, u32);

pub struct DmabufHost {
    pub socket_name: String,
    pub socket_path: PathBuf,
    pub frame: Arc<Mutex<Option<PublishedDmabuf>>>,
    pub shm_frame: Arc<Mutex<Option<PublishedShmFrame>>>,
    pub frame_seq: Arc<AtomicU64>,
    on_frame: Arc<Mutex<Option<(DmabufNotifyFn, usize)>>>,
    on_clipboard: Arc<Mutex<Option<(ClipboardCopyFn, usize)>>>,
    on_cursor_shape: Arc<Mutex<Option<(CursorShapeFn, usize)>>>,
    input_tx: Sender<DmabufInput>,
    acquired_serial: Arc<AtomicU64>,
    presented_serial: Arc<AtomicU64>,
    wake_fd: RawFd,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl DmabufHost {
    pub fn start(
        session_id: Uuid,
        width: u32,
        height: u32,
        enable_dmabuf: bool,
    ) -> anyhow::Result<Self> {
        let socket_name = format!("beyond-wl-{}", session_id.simple());
        let runtime_dir = std::env::var_os("XDG_RUNTIME_DIR")
            .map(PathBuf::from)
            .unwrap_or_else(std::env::temp_dir);
        let socket_path = runtime_dir.join(&socket_name);
        if socket_path.exists() {
            let _ = std::fs::remove_file(&socket_path);
        }

        let listener = ListeningSocket::bind(&socket_name)?;
        let frame = Arc::new(Mutex::new(None));
        let frame_clone = Arc::clone(&frame);
        let shm_frame = Arc::new(Mutex::new(None));
        let shm_frame_clone = Arc::clone(&shm_frame);
        let frame_seq = Arc::new(AtomicU64::new(0));
        let frame_seq_clone = Arc::clone(&frame_seq);
        let on_frame = Arc::new(Mutex::new(None));
        let on_frame_clone = Arc::clone(&on_frame);
        let on_clipboard = Arc::new(Mutex::new(None));
        let on_clipboard_clone = Arc::clone(&on_clipboard);
        let on_cursor_shape = Arc::new(Mutex::new(None));
        let on_cursor_shape_clone = Arc::clone(&on_cursor_shape);
        let (input_tx, input_rx) = mpsc::channel();
        let acquired_serial = Arc::new(AtomicU64::new(0));
        let acquired_clone = Arc::clone(&acquired_serial);
        let presented_serial = Arc::new(AtomicU64::new(0));
        let presented_clone = Arc::clone(&presented_serial);
        // SAFETY: eventfd syscall with valid flags requires no pointer arguments.
        let wake_fd = unsafe { libc::eventfd(0, libc::EFD_NONBLOCK | libc::EFD_CLOEXEC) };
        let stop = Arc::new(AtomicBool::new(false));
        let stop_clone = Arc::clone(&stop);

        let thread = std::thread::Builder::new()
            .name(format!("beyond-dma-{}", &session_id.simple().to_string()[..8]))
            .spawn(move || {
                run_dmabuf_loop(
                    listener,
                    frame_clone,
                    shm_frame_clone,
                    frame_seq_clone,
                    on_frame_clone,
                    on_clipboard_clone,
                    on_cursor_shape_clone,
                    input_rx,
                    acquired_clone,
                    presented_clone,
                    wake_fd,
                    stop_clone,
                    width,
                    height,
                    enable_dmabuf,
                );
            })?;

        Ok(Self {
            socket_name,
            socket_path,
            frame,
            shm_frame,
            frame_seq,
            on_frame,
            on_clipboard,
            on_cursor_shape,
            input_tx,
            acquired_serial,
            presented_serial,
            wake_fd,
            stop,
            thread: Some(thread),
        })
    }

    pub fn set_frame_callback(&self, cb: Option<(DmabufNotifyFn, usize)>) {
        if let Ok(mut guard) = self.on_frame.lock() {
            *guard = cb;
        }
    }

    pub fn set_clipboard_callback(&self, cb: Option<(ClipboardCopyFn, usize)>) {
        if let Ok(mut guard) = self.on_clipboard.lock() {
            *guard = cb;
        }
    }

    pub fn set_cursor_shape_callback(&self, cb: Option<(CursorShapeFn, usize)>) {
        if let Ok(mut guard) = self.on_cursor_shape.lock() {
            *guard = cb;
        }
    }

    pub fn send_input(&self, ev: DmabufInput) {
        let _ = self.input_tx.send(ev);
        self.wake_loop();
    }

    pub fn notify_frame_acquired(&self, serial: u64) {
        if serial > 0 {
            let prev = self.acquired_serial.fetch_max(serial, Ordering::AcqRel);
            if serial > prev {
                self.wake_loop();
            }
        }
    }

    pub fn notify_presented_seq(&self, serial: u64) {
        if serial > 0 {
            let prev = self.presented_serial.fetch_max(serial, Ordering::AcqRel);
            if serial > prev {
                self.wake_loop();
            }
        }
    }

    pub fn notify_presented(&self) {
        let seq = self.frame_seq.load(Ordering::Acquire);
        if seq > 0 {
            self.presented_serial.fetch_max(seq, Ordering::AcqRel);
        }
        self.wake_loop();
    }

    fn wake_loop(&self) {
        if self.wake_fd >= 0 {
            let val: u64 = 1;
            // SAFETY: wake_fd is a valid eventfd and val is an initialized 8-byte u64.
            unsafe {
                libc::write(self.wake_fd, &val as *const u64 as *const libc::c_void, 8);
            }
        }
    }

    pub fn latest_frame(&self) -> Option<PublishedDmabuf> {
        self.frame.lock().ok().and_then(|g| g.clone())
    }

    pub fn latest_shm_frame(&self) -> Option<PublishedShmFrame> {
        self.shm_frame.lock().ok().and_then(|g| g.clone())
    }
}

impl Drop for DmabufHost {
    fn drop(&mut self) {
        if let Ok(mut g) = self.on_frame.lock() {
            *g = None;
        }
        if let Ok(mut g) = self.on_clipboard.lock() {
            *g = None;
        }
        if let Ok(mut g) = self.on_cursor_shape.lock() {
            *g = None;
        }
        self.stop.store(true, Ordering::Relaxed);
        self.wake_loop();
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
        if self.wake_fd >= 0 {
            // SAFETY: worker thread has joined; closing the owned wake_fd once on drop.
            unsafe {
                libc::close(self.wake_fd);
            }
            self.wake_fd = -1;
        }
        let _ = std::fs::remove_file(&self.socket_path);
    }
}

struct ClientState;
impl ClientData for ClientState {
    fn initialized(&self, _client_id: ClientId) {}
    fn disconnected(&self, _client_id: ClientId, _reason: DisconnectReason) {}
}

enum DmabufBufferKind {
    CursorOnly,
    Dmabuf(Arc<DmabufFrame>),
    Shm(Arc<ShmBufferData>),
}

#[derive(Default)]
struct DmabufParamsData {
    planes: Vec<(u32, DmabufPlane)>,
}

struct SurfaceData {
    pending_buffer: Option<WlBuffer>,
    pending_callbacks: Vec<WlCallback>,
}

#[derive(Default)]
struct DataSourceData {
    mime_types: Mutex<Vec<String>>,
}

struct DmabufState {
    frame: Arc<Mutex<Option<PublishedDmabuf>>>,
    shm_frame: Arc<Mutex<Option<PublishedShmFrame>>>,
    frame_seq: Arc<AtomicU64>,
    frame_serial: u64,
    on_frame: Arc<Mutex<Option<(DmabufNotifyFn, usize)>>>,
    on_clipboard: Arc<Mutex<Option<(ClipboardCopyFn, usize)>>>,
    on_cursor_shape: Arc<Mutex<Option<(CursorShapeFn, usize)>>>,
    last_cursor_shape: u32,
    start_time: Instant,
    desired_width: i32,
    desired_height: i32,
    configured_width: i32,
    configured_height: i32,
    main_surface: Option<WlSurface>,
    toplevel: Option<XdgToplevel>,
    xdg_surface: Option<XdgSurface>,
    pointers: Vec<WlPointer>,
    keyboards: Vec<WlKeyboard>,
    data_devices: Vec<WlDataDevice>,
    clipboard_text: Option<String>,
    outputs: Vec<WlOutput>,
    serial_counter: u32,
    pointer_entered: bool,
    keyboard_entered: bool,
    keyboard_mods: u32,
    displayed_buffer: Option<WlBuffer>,
    staged_buffer: Option<(u64, WlBuffer)>,
    refresh_mhz: u32,
    uncapped: bool,
    interpolation: bool,
    visible: bool,
    hidden_since: Option<Instant>,
    hidden_shrunk: bool,
    uncapped_path: Option<PathBuf>,
    interpolation_path: Option<PathBuf>,
    last_uncapped_check: Instant,
    pending_frame_callbacks: Vec<WlCallback>,
    pending_cb_since: Option<Instant>,
    last_cb_flush: Instant,
}

const MIN_SURFACE_W: i32 = 160;
const MIN_SURFACE_H: i32 = 92;
const HIDDEN_SHRINK_DELAY: Duration = Duration::from_secs(3);

pub(super) fn same_client<A: Resource, B: Resource>(dh: &DisplayHandle, a: &A, b: &B) -> bool {
    let Ok(ca) = dh.get_client(a.id()) else {
        return false;
    };
    let Ok(cb) = dh.get_client(b.id()) else {
        return false;
    };
    ca.id() == cb.id()
}

impl DmabufState {
    pub(super) fn prune_stale_resources(&mut self) {
        self.pointers.retain(|p| p.is_alive());
        self.keyboards.retain(|k| k.is_alive());
        self.data_devices.retain(|d| d.is_alive());
        self.outputs.retain(|o| o.is_alive());
        self.pending_frame_callbacks.retain(|cb| cb.is_alive());

        if self.main_surface.as_ref().is_some_and(|s| !s.is_alive()) {
            self.main_surface = None;
            self.pointer_entered = false;
            self.keyboard_entered = false;
        }
        if self.toplevel.as_ref().is_some_and(|t| !t.is_alive()) {
            self.toplevel = None;
        }
        if self.xdg_surface.as_ref().is_some_and(|x| !x.is_alive()) {
            self.xdg_surface = None;
        }
        if self.displayed_buffer.as_ref().is_some_and(|b| !b.is_alive()) {
            self.displayed_buffer = None;
        }
        if self.staged_buffer.as_ref().is_some_and(|(_, b)| !b.is_alive()) {
            self.staged_buffer = None;
        }
    }

    fn next_serial(&mut self) -> u32 {
        self.serial_counter = self.serial_counter.wrapping_add(1);
        self.serial_counter
    }

    fn time_ms(&self) -> u32 {
        self.start_time.elapsed().as_millis() as u32
    }

    fn notify_cursor_shape(&mut self, shape: u32) {
        if self.last_cursor_shape == shape {
            return;
        }
        self.last_cursor_shape = shape;
        if let Ok(cb_opt) = self.on_cursor_shape.lock() {
            if let Some((cb, user_data)) = *cb_opt {
                cb(user_data, shape);
            }
        }
    }

    fn send_clipboard_offer_to(&self, dd: &WlDataDevice, dh: &DisplayHandle, text: &str) {
        let Ok(client) = dh.get_client(dd.id()) else {
            return;
        };
        if let Ok(offer) = client.create_resource::<WlDataOffer, String, DmabufState>(
            dh,
            dd.version(),
            text.to_string(),
        ) {
            dd.data_offer(&offer);
            offer.offer("text/plain;charset=utf-8".to_string());
            offer.offer("text/plain".to_string());
            offer.offer("UTF8_STRING".to_string());
            dd.selection(Some(&offer));
        }
    }

    fn send_configure_size(&mut self, w: i32, h: i32) {
        if w != self.configured_width || h != self.configured_height {
            self.configured_width = w;
            self.configured_height = h;
            self.outputs.retain(|o| o.is_alive());
            for out in &self.outputs {
                out.mode(Mode::Current | Mode::Preferred, w, h, self.refresh_mhz as i32);
                out.done();
            }
            if let (Some(tl), Some(xs)) = (self.toplevel.clone(), self.xdg_surface.clone()) {
                if tl.is_alive() && xs.is_alive() {
                    let serial = self.next_serial();
                    tl.configure(w, h, vec![4, 0, 0, 0]);
                    xs.configure(serial);
                }
            }
        }
    }

    // Mugetsu's uncapped and FPS-limit settings only apply when Frame Interpolation is enabled.
    // With interpolation off, the game runs at native 24 FPS and wl_surface.frame MUST stay
    // presentation-synced even if mugetsu-uncapped.txt is "on".
    fn effective_uncapped(&self) -> bool {
        self.uncapped && self.interpolation
    }

    fn flush_frame_callbacks(&mut self) {
        if self.pending_frame_callbacks.is_empty() {
            self.pending_cb_since = None;
            return;
        }
        let t = self.time_ms();
        for cb in self.pending_frame_callbacks.drain(..) {
            cb.done(t);
        }
        self.pending_cb_since = None;
        self.last_cb_flush = Instant::now();
    }

    fn promote_acquired_buffer(&mut self, acq: u64) {
        if acq > 0
            && self
                .staged_buffer
                .as_ref()
                .is_some_and(|(seq, _)| *seq <= acq)
        {
            if let Some((_, new_disp)) = self.staged_buffer.take() {
                if let Some(old_disp) = self.displayed_buffer.replace(new_disp) {
                    old_disp.release();
                }
            }
        }
    }
}


#[allow(clippy::too_many_arguments)]
fn run_dmabuf_loop(
    listener: ListeningSocket,
    frame: Arc<Mutex<Option<PublishedDmabuf>>>,
    shm_frame: Arc<Mutex<Option<PublishedShmFrame>>>,
    frame_seq: Arc<AtomicU64>,
    on_frame: Arc<Mutex<Option<(DmabufNotifyFn, usize)>>>,
    on_clipboard: Arc<Mutex<Option<(ClipboardCopyFn, usize)>>>,
    on_cursor_shape: Arc<Mutex<Option<(CursorShapeFn, usize)>>>,
    input_rx: Receiver<DmabufInput>,
    acquired_serial: Arc<AtomicU64>,
    presented_serial: Arc<AtomicU64>,
    wake_fd: RawFd,
    stop: Arc<AtomicBool>,
    width: u32,
    height: u32,
    enable_dmabuf: bool,
) {
    let Ok(mut display) = Display::<DmabufState>::new() else {
        warn!("Failed to create Wayland DMA-BUF Display");
        return;
    };
    let dh = display.handle();
    dh.create_global::<DmabufState, WlCompositor, _>(4, ());
    dh.create_global::<DmabufState, WlShm, _>(1, ());
    if enable_dmabuf {
        dh.create_global::<DmabufState, ZwpLinuxDmabufV1, _>(4, ());
    }
    dh.create_global::<DmabufState, XdgWmBase, _>(2, ());
    dh.create_global::<DmabufState, WlSeat, _>(5, ());
    dh.create_global::<DmabufState, WlOutput, _>(3, ());
    dh.create_global::<DmabufState, WlDataDeviceManager, _>(3, ());
    dh.create_global::<DmabufState, WpCursorShapeManagerV1, _>(1, ());

    let ruffle_config_dir = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|v| !v.is_empty())
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".config")))
        .map(|d| d.join("ruffle"));
    let uncapped_path = ruffle_config_dir
        .as_ref()
        .map(|d| d.join("mugetsu-uncapped.txt"));
    let interpolation_path = ruffle_config_dir
        .as_ref()
        .map(|d| d.join("mugetsu-interpolation.txt"));
    let initial_uncapped = read_uncapped_file(&uncapped_path);
    let initial_interpolation = read_interpolation_file(&interpolation_path);

    let mut state = DmabufState {
        frame,
        shm_frame,
        frame_seq,
        frame_serial: 0,
        on_frame,
        on_clipboard,
        on_cursor_shape,
        last_cursor_shape: 1,
        start_time: Instant::now(),
        desired_width: width as i32,
        desired_height: height as i32,
        configured_width: width as i32,
        configured_height: height as i32,
        main_surface: None,
        toplevel: None,
        xdg_surface: None,
        pointers: Vec::new(),
        keyboards: Vec::new(),
        data_devices: Vec::new(),
        clipboard_text: None,
        outputs: Vec::new(),
        serial_counter: 1,
        pointer_entered: false,
        keyboard_entered: false,
        keyboard_mods: 0,
        displayed_buffer: None,
        staged_buffer: None,
        refresh_mhz: 60_000,
        uncapped: initial_uncapped,
        interpolation: initial_interpolation,
        visible: true,
        hidden_since: None,
        hidden_shrunk: false,
        uncapped_path,
        interpolation_path,
        last_uncapped_check: Instant::now(),
        pending_frame_callbacks: Vec::new(),
        pending_cb_since: None,
        last_cb_flush: Instant::now(),
    };

    while !stop.load(Ordering::Relaxed) {
        while let Ok(Some(stream)) = listener.accept() {
            let _ = display
                .handle()
                .insert_client(stream, Arc::new(ClientState));
        }

        let mut pending_motion: Option<(f64, f64)> = None;
        while let Ok(ev) = input_rx.try_recv() {
            match ev {
                DmabufInput::PointerMotion { x, y } => {
                    pending_motion = Some((x, y));
                }
                other => {
                    if let Some((mx, my)) = pending_motion.take() {
                        handle_input(&mut state, &dh, DmabufInput::PointerMotion { x: mx, y: my });
                    }
                    handle_input(&mut state, &dh, other);
                }
            }
        }
        if let Some((mx, my)) = pending_motion {
            handle_input(&mut state, &dh, DmabufInput::PointerMotion { x: mx, y: my });
        }

        let _ = display.dispatch_clients(&mut state);
        state.prune_stale_resources();
        state.promote_acquired_buffer(acquired_serial.swap(0, Ordering::AcqRel));
        if state.last_uncapped_check.elapsed() >= Duration::from_secs(2) {
            state.last_uncapped_check = Instant::now();
            let was_effective_uncapped = state.effective_uncapped();
            state.uncapped = read_uncapped_file(&state.uncapped_path);
            state.interpolation = read_interpolation_file(&state.interpolation_path);
            if !was_effective_uncapped && state.effective_uncapped() && state.visible {
                state.flush_frame_callbacks();
            }
        }

        if !state.visible
            && !state.hidden_shrunk
            && state
                .hidden_since
                .is_some_and(|t| t.elapsed() >= HIDDEN_SHRINK_DELAY)
        {
            state.hidden_shrunk = true;
            state.send_configure_size(MIN_SURFACE_W, MIN_SURFACE_H);
            state.flush_frame_callbacks();
        }

        let elapsed_since_flush = state.last_cb_flush.elapsed();
        let elapsed_since_pending = state
            .pending_cb_since
            .map_or(Duration::ZERO, |s| s.elapsed());
        let mut poll_timeout_ms = match decide_frame_cb_action(
            !state.pending_frame_callbacks.is_empty(),
            state.visible,
            state.effective_uncapped(),
            state.refresh_mhz,
            state.frame_serial,
            presented_serial.load(Ordering::Acquire),
            elapsed_since_flush,
            elapsed_since_pending,
        ) {
            FrameCbDecision::FlushNow => {
                state.flush_frame_callbacks();
                2000
            }
            FrameCbDecision::WaitMs(ms) => ms,
        };
        if !state.visible && !state.hidden_shrunk {
            if let Some(since) = state.hidden_since {
                let rem = HIDDEN_SHRINK_DELAY.saturating_sub(since.elapsed());
                let rem_ms = (rem.as_millis() as i32).clamp(1, 1000);
                poll_timeout_ms = poll_timeout_ms.min(rem_ms);
            }
        }

        let _ = display.flush_clients();
        let mut pfds = [
            libc::pollfd {
                fd: display.backend().poll_fd().as_raw_fd(),
                events: libc::POLLIN,
                revents: 0,
            },
            libc::pollfd {
                fd: wake_fd,
                events: libc::POLLIN,
                revents: 0,
            },
        ];
        let nfds = if wake_fd >= 0 { 2 } else { 1 };
        // SAFETY: pfds has at least nfds valid pollfd entries and val is a valid 8-byte buffer.
        unsafe {
            libc::poll(pfds.as_mut_ptr(), nfds, poll_timeout_ms);
            if wake_fd >= 0 && pfds[1].revents != 0 {
                let mut val = 0u64;
                libc::read(
                    wake_fd,
                    &mut val as *mut u64 as *mut libc::c_void,
                    8,
                );
            }
        }
    }
}

fn handle_input(state: &mut DmabufState, dh: &DisplayHandle, ev: DmabufInput) {
    state.prune_stale_resources();
    let time = state.time_ms();
    match ev {
        DmabufInput::PointerMotion { x, y } => {
            if let Some(surface) = state.main_surface.clone() {
                if !state.pointer_entered {
                    let serial = state.next_serial();
                    for ptr in &state.pointers {
                        if same_client(dh, ptr, &surface) {
                            ptr.enter(serial, &surface, x, y);
                            ptr.frame();
                        }
                    }
                    state.pointer_entered = true;
                }
                for ptr in &state.pointers {
                    ptr.motion(time, x, y);
                    ptr.frame();
                }
            }
        }
        DmabufInput::PointerButton { button, pressed } => {
            let serial = state.next_serial();
            if pressed {
                if let Some(surface) = state.main_surface.clone() {
                    for kb in &state.keyboards {
                        if same_client(dh, kb, &surface) {
                            kb.enter(serial, &surface, vec![]);
                        }
                    }
                }
            }
            let bstate = if pressed {
                ButtonState::Pressed
            } else {
                ButtonState::Released
            };
            for ptr in &state.pointers {
                ptr.button(serial, time, button, bstate);
                ptr.frame();
            }
        }
        DmabufInput::PointerScroll { dx, dy } => {
            if !state.pointer_entered {
                if let Some(surface) = state.main_surface.clone() {
                    let serial = state.next_serial();
                    for ptr in &state.pointers {
                        if same_client(dh, ptr, &surface) {
                            ptr.enter(serial, &surface, 0.0, 0.0);
                            ptr.frame();
                        }
                    }
                    state.pointer_entered = true;
                }
            }
            let discrete_y = if dy.abs() > f64::EPSILON {
                let steps = (-dy / 15.0).round() as i32;
                if steps != 0 { steps } else if dy > 0.0 { -1 } else { 1 }
            } else {
                0
            };
            let discrete_x = if dx.abs() > f64::EPSILON {
                let steps = (dx / 15.0).round() as i32;
                if steps != 0 { steps } else if dx > 0.0 { 1 } else { -1 }
            } else {
                0
            };
            for ptr in &state.pointers {
                let has_v5 = ptr.version() >= 5;
                if has_v5 {
                    ptr.axis_source(AxisSource::Wheel);
                }
                if dy.abs() > f64::EPSILON {
                    if has_v5 {
                        ptr.axis_discrete(Axis::VerticalScroll, discrete_y);
                    }
                    ptr.axis(time, Axis::VerticalScroll, -dy);
                }
                if dx.abs() > f64::EPSILON {
                    if has_v5 {
                        ptr.axis_discrete(Axis::HorizontalScroll, discrete_x);
                    }
                    ptr.axis(time, Axis::HorizontalScroll, dx);
                }
                ptr.frame();
            }
        }
        DmabufInput::Key {
            evdev_code,
            pressed,
        } => {
            if !state.keyboard_entered {
                if let Some(surface) = state.main_surface.clone() {
                    let enter_serial = state.next_serial();
                    for kb in &state.keyboards {
                        if same_client(dh, kb, &surface) {
                            kb.enter(enter_serial, &surface, vec![]);
                        }
                    }
                    state.keyboard_entered = true;
                }
            }
            let serial = state.next_serial();
            let kstate = if pressed {
                KeyState::Pressed
            } else {
                KeyState::Released
            };
            for kb in &state.keyboards {
                kb.key(serial, time, evdev_code, kstate);
            }
            let mod_bit = match evdev_code {
                42 | 54 => 1,
                29 | 97 => 4,
                56 | 100 => 8,
                125 | 126 => 64,
                _ => 0,
            };
            if mod_bit != 0 {
                if pressed {
                    state.keyboard_mods |= mod_bit;
                } else {
                    state.keyboard_mods &= !mod_bit;
                }
                let mod_serial = state.next_serial();
                for kb in &state.keyboards {
                    kb.modifiers(mod_serial, state.keyboard_mods, 0, 0, 0);
                }
            }
        }
        DmabufInput::Resize { width, height } => {
            let w = (width as i32).max(MIN_SURFACE_W);
            let h = (height as i32).max(MIN_SURFACE_H);
            state.desired_width = w;
            state.desired_height = h;
            if !state.hidden_shrunk {
                state.send_configure_size(w, h);
            }
        }
        DmabufInput::SetRefreshMhz { mhz } => {
            let clamped = mhz.clamp(24_000, 360_000);
            if state.refresh_mhz != clamped {
                state.refresh_mhz = clamped;
                for out in &state.outputs {
                    out.mode(
                        Mode::Current | Mode::Preferred,
                        state.desired_width,
                        state.desired_height,
                        clamped as i32,
                    );
                    out.done();
                }
            }
        }
        DmabufInput::SetUncapped { uncapped } => {
            state.uncapped = uncapped;
            if state.effective_uncapped() && state.visible {
                state.flush_frame_callbacks();
            }
        }
        DmabufInput::SetInterpolation { enabled } => {
            state.interpolation = enabled;
            if state.effective_uncapped() && state.visible {
                state.flush_frame_callbacks();
            }
        }
        DmabufInput::SetVisible { visible } => {
            let became_visible = visible && !state.visible;
            let became_hidden = !visible && state.visible;
            state.visible = visible;
            if became_hidden {
                state.hidden_since = Some(Instant::now());
                if let Ok(mut g) = state.frame.lock() {
                    *g = None;
                }
                if let Some(old_disp) = state.displayed_buffer.take() {
                    old_disp.release();
                }
                if let Some((_, old_staged)) = state.staged_buffer.take() {
                    old_staged.release();
                }
                state.flush_frame_callbacks();
            } else if became_visible {
                state.hidden_since = None;
                if state.hidden_shrunk {
                    state.hidden_shrunk = false;
                    let w = state.desired_width;
                    let h = state.desired_height;
                    state.send_configure_size(w, h);
                }
                state.flush_frame_callbacks();
            }
        }
        DmabufInput::SetClipboard { text } => {
            state.clipboard_text = Some(text.clone());
            state.data_devices.retain(|dd| dd.is_alive());
            let devices = state.data_devices.clone();
            for dd in &devices {
                state.send_clipboard_offer_to(dd, dh, &text);
            }
        }
    }
}

