use std::io::{Read, Write};
use std::os::fd::{AsFd, FromRawFd, OwnedFd};
use std::sync::atomic::Ordering;
use std::sync::{Arc, Mutex};
use std::time::Instant;
use wayland_protocols::wp::cursor_shape::v1::server::{
    wp_cursor_shape_device_v1::{self, Shape as CursorShape, WpCursorShapeDeviceV1},
    wp_cursor_shape_manager_v1::{self, WpCursorShapeManagerV1},
};
use wayland_protocols::wp::linux_dmabuf::zv1::server::{
    zwp_linux_buffer_params_v1::{self, ZwpLinuxBufferParamsV1},
    zwp_linux_dmabuf_feedback_v1::{self, ZwpLinuxDmabufFeedbackV1},
    zwp_linux_dmabuf_v1::{self, ZwpLinuxDmabufV1},
};
use wayland_protocols::xdg::shell::server::{
    xdg_surface::{self, XdgSurface},
    xdg_toplevel::{self, XdgToplevel},
    xdg_wm_base::{self, XdgWmBase},
};
use wayland_server::{
    protocol::{
        wl_buffer::{self, WlBuffer},
        wl_callback::{self, WlCallback},
        wl_compositor::{self, WlCompositor},
        wl_data_device::{self, WlDataDevice},
        wl_data_device_manager::{self, WlDataDeviceManager},
        wl_data_offer::{self, WlDataOffer},
        wl_data_source::{self, WlDataSource},
        wl_keyboard::{self, WlKeyboard},
        wl_output::{self, Mode, Subpixel, WlOutput},
        wl_pointer::{self, WlPointer},
        wl_region::{self, WlRegion},
        wl_seat::{self, Capability, WlSeat},
        wl_shm::{self, Format, WlShm},
        wl_shm_pool::{self, WlShmPool},
        wl_surface::{self, WlSurface},
    },
    Client, DataInit, Dispatch, DisplayHandle, GlobalDispatch, New, Resource, WEnum,
};

use super::dmabuf_caps::{cached_dmabuf_caps, send_dmabuf_feedback};
use super::keymap::send_keymap;
use super::{
    DataSourceData, DmabufBufferKind, DmabufFrame, DmabufParamsData, DmabufPlane, DmabufState,
    PublishedDmabuf, SurfaceData, NEXT_BUFFER_ID,
};

impl GlobalDispatch<WlCompositor, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<WlCompositor>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        data_init.init(resource, ());
    }
}

impl Dispatch<WlCompositor, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlCompositor,
        request: wl_compositor::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            wl_compositor::Request::CreateSurface { id } => {
                data_init.init(
                    id,
                    Mutex::new(SurfaceData {
                        pending_buffer: None,
                        pending_callbacks: Vec::new(),
                    }),
                );
            }
            wl_compositor::Request::CreateRegion { id } => {
                data_init.init(id, ());
            }
            _ => {}
        }
    }
}

impl Dispatch<WlRegion, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlRegion,
        _request: wl_region::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}

impl Dispatch<WlSurface, Mutex<SurfaceData>> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        resource: &WlSurface,
        request: wl_surface::Request,
        data: &Mutex<SurfaceData>,
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            wl_surface::Request::Attach { buffer, .. } => {
                if let Ok(mut sd) = data.lock() {
                    sd.pending_buffer = buffer;
                }
            }
            wl_surface::Request::Frame { callback } => {
                let cb = data_init.init(callback, ());
                if let Ok(mut sd) = data.lock() {
                    sd.pending_callbacks.push(cb);
                }
            }
            wl_surface::Request::Commit => {
                let (buf_opt, cbs) = match data.lock() {
                    Ok(mut sd) => (
                        sd.pending_buffer.take(),
                        std::mem::take(&mut sd.pending_callbacks),
                    ),
                    Err(_) => (None, Vec::new()),
                };

                let is_main = state.main_surface.as_ref() == Some(resource);
                let has_buf = buf_opt.is_some();
                if let Some(buf) = buf_opt {
                    if is_main && state.visible {
                        if let Some(DmabufBufferKind::Dmabuf(dframe)) = buf.data::<DmabufBufferKind>() {
                            publish_dmabuf_frame(state, dframe);
                        }
                        if let Some((_, old_staged)) =
                            state.staged_buffer.replace((state.frame_serial, buf))
                        {
                            old_staged.release();
                        }
                    } else {
                        if is_main {
                            if let Some(old_disp) = state.displayed_buffer.take() {
                                old_disp.release();
                            }
                            if let Some((_, old_staged)) = state.staged_buffer.take() {
                                old_staged.release();
                            }
                        }
                        buf.release();
                    }
                }

                if !cbs.is_empty() {
                    if is_main && has_buf && (!state.visible || !state.effective_uncapped()) {
                        state.pending_frame_callbacks.extend(cbs);
                        state.pending_cb_since.get_or_insert_with(Instant::now);
                    } else {
                        let t = state.time_ms();
                        for cb in cbs {
                            cb.done(t);
                        }
                    }
                }
            }
            _ => {}
        }
    }
}

fn publish_dmabuf_frame(state: &mut DmabufState, dframe: &Arc<DmabufFrame>) {
    state.frame_serial += 1;
    if let Ok(mut guard) = state.frame.lock() {
        *guard = Some(PublishedDmabuf {
            serial: state.frame_serial,
            frame: Arc::clone(dframe),
        });
    }
    state.frame_seq.store(state.frame_serial, Ordering::Release);
    if let Ok(guard) = state.on_frame.lock() {
        if let Some((f, user_data)) = *guard {
            f(user_data);
        }
    }
}

impl GlobalDispatch<WlShm, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<WlShm>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        let shm = data_init.init(resource, ());
        shm.format(Format::Argb8888);
        shm.format(Format::Xrgb8888);
    }
}

impl Dispatch<WlShm, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlShm,
        request: wl_shm::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_shm::Request::CreatePool { id, .. } = request {
            data_init.init(id, ());
        }
    }
}

impl Dispatch<WlShmPool, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlShmPool,
        request: wl_shm_pool::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_shm_pool::Request::CreateBuffer { id, .. } = request {
            data_init.init(id, DmabufBufferKind::CursorOnly);
        }
    }
}

impl Dispatch<WlBuffer, DmabufBufferKind> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlBuffer,
        _request: wl_buffer::Request,
        _data: &DmabufBufferKind,
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}

impl GlobalDispatch<ZwpLinuxDmabufV1, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<ZwpLinuxDmabufV1>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        let dmabuf = data_init.init(resource, ());
        let caps = cached_dmabuf_caps();
        const DRM_FORMAT_XRGB8888: u32 = 0x34325258;
        const DRM_FORMAT_ARGB8888: u32 = 0x34325241;
        for fmt in [DRM_FORMAT_XRGB8888, DRM_FORMAT_ARGB8888] {
            dmabuf.format(fmt);
        }
        if dmabuf.version() >= 3 {
            for &(fmt, modifier) in &caps.entries {
                dmabuf.modifier(fmt, (modifier >> 32) as u32, modifier as u32);
            }
        }
    }
}

impl Dispatch<ZwpLinuxDmabufV1, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &ZwpLinuxDmabufV1,
        request: zwp_linux_dmabuf_v1::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            zwp_linux_dmabuf_v1::Request::CreateParams { params_id } => {
                data_init.init(params_id, Mutex::new(DmabufParamsData::default()));
            }
            zwp_linux_dmabuf_v1::Request::GetDefaultFeedback { id }
            | zwp_linux_dmabuf_v1::Request::GetSurfaceFeedback { id, .. } => {
                let fb = data_init.init(id, ());
                send_dmabuf_feedback(&fb);
            }
            _ => {}
        }
    }
}

impl Dispatch<ZwpLinuxDmabufFeedbackV1, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &ZwpLinuxDmabufFeedbackV1,
        _request: zwp_linux_dmabuf_feedback_v1::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}


impl Dispatch<ZwpLinuxBufferParamsV1, Mutex<DmabufParamsData>> for DmabufState {
    fn request(
        _state: &mut Self,
        client: &Client,
        resource: &ZwpLinuxBufferParamsV1,
        request: zwp_linux_buffer_params_v1::Request,
        data: &Mutex<DmabufParamsData>,
        dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            zwp_linux_buffer_params_v1::Request::Add {
                fd,
                plane_idx,
                offset,
                stride,
                modifier_hi,
                modifier_lo,
            } => {
                let modifier = (u64::from(modifier_hi) << 32) | u64::from(modifier_lo);
                if let Ok(mut guard) = data.lock() {
                    guard.planes.push((
                        plane_idx,
                        DmabufPlane {
                            fd: Arc::new(fd),
                            offset,
                            stride,
                            modifier,
                        },
                    ));
                }
            }
            zwp_linux_buffer_params_v1::Request::CreateImmed {
                buffer_id,
                width,
                height,
                format,
                ..
            } => {
                let planes = data
                    .lock()
                    .map(|mut g| {
                        g.planes.sort_by_key(|(idx, _)| *idx);
                        g.planes.drain(..).map(|(_, p)| p).collect::<Vec<_>>()
                    })
                    .unwrap_or_default();
                data_init.init(
                    buffer_id,
                    DmabufBufferKind::Dmabuf(Arc::new(DmabufFrame {
                        id: NEXT_BUFFER_ID.fetch_add(1, Ordering::Relaxed),
                        width: width.max(1) as u32,
                        height: height.max(1) as u32,
                        fourcc: format,
                        planes,
                    })),
                );
            }
            zwp_linux_buffer_params_v1::Request::Create {
                width,
                height,
                format,
                ..
            } => {
                let planes = data
                    .lock()
                    .map(|mut g| {
                        g.planes.sort_by_key(|(idx, _)| *idx);
                        g.planes.drain(..).map(|(_, p)| p).collect::<Vec<_>>()
                    })
                    .unwrap_or_default();
                if let Ok(buf) =
                    client.create_resource::<WlBuffer, DmabufBufferKind, DmabufState>(
                        dh,
                        1,
                        DmabufBufferKind::Dmabuf(Arc::new(DmabufFrame {
                            id: NEXT_BUFFER_ID.fetch_add(1, Ordering::Relaxed),
                            width: width.max(1) as u32,
                            height: height.max(1) as u32,
                            fourcc: format,
                            planes,
                        })),
                    )
                {
                    resource.created(&buf);
                } else {
                    resource.failed();
                }
            }
            _ => {}
        }
    }
}

impl Dispatch<WlCallback, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlCallback,
        _request: wl_callback::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}

impl GlobalDispatch<XdgWmBase, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<XdgWmBase>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        data_init.init(resource, ());
    }
}

impl Dispatch<XdgWmBase, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        resource: &XdgWmBase,
        request: xdg_wm_base::Request,
        _data: &(),
        dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            xdg_wm_base::Request::GetXdgSurface { id, surface } => {
                state.prune_stale_resources();
                for out in &state.outputs {
                    if super::same_client(dh, &surface, out) {
                        surface.enter(out);
                    }
                }
                state.main_surface = Some(surface);
                state.pointer_entered = false;
                state.keyboard_entered = false;
                data_init.init(id, ());
            }
            xdg_wm_base::Request::Pong { .. } => {}
            _ => {
                let _ = resource;
            }
        }
    }
}

impl Dispatch<XdgSurface, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        resource: &XdgSurface,
        request: xdg_surface::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        if let xdg_surface::Request::GetToplevel { id } = request {
            let tl = data_init.init(id, ());
            // Clear any stale state from a previous killed/restarted Mugetsu client.
            state.displayed_buffer = None;
            state.staged_buffer = None;
            state.pending_frame_callbacks.clear();
            state.pending_cb_since = None;
            state.hidden_shrunk = false;
            state.configured_width = state.desired_width;
            state.configured_height = state.desired_height;
            let serial = state.next_serial();
            tl.configure(state.desired_width, state.desired_height, vec![4, 0, 0, 0]);
            resource.configure(serial);
            state.toplevel = Some(tl);
            state.xdg_surface = Some(resource.clone());
        }
    }
}

impl Dispatch<XdgToplevel, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &XdgToplevel,
        _request: xdg_toplevel::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}

impl GlobalDispatch<WlSeat, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<WlSeat>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        let seat = data_init.init(resource, ());
        seat.capabilities(Capability::Pointer | Capability::Keyboard);
        seat.name("beyond-seat".to_string());
    }
}

impl Dispatch<WlSeat, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        _resource: &WlSeat,
        request: wl_seat::Request,
        _data: &(),
        dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            wl_seat::Request::GetPointer { id } => {
                state.prune_stale_resources();
                let ptr = data_init.init(id, ());
                state.pointers.push(ptr);
                state.pointer_entered = false;
            }
            wl_seat::Request::GetKeyboard { id } => {
                state.prune_stale_resources();
                let kb = data_init.init(id, ());
                send_keymap(&kb);
                if let Some(surface) = state.main_surface.clone() {
                    if super::same_client(dh, &kb, &surface) {
                        let serial = state.next_serial();
                        kb.enter(serial, &surface, vec![]);
                        kb.modifiers(serial, state.keyboard_mods, 0, 0, 0);
                        state.keyboard_entered = true;
                    }
                }
                state.keyboards.push(kb);
            }
            _ => {}
        }
    }
}

impl Dispatch<WlPointer, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        _resource: &WlPointer,
        request: wl_pointer::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_pointer::Request::SetCursor { surface: None, .. } = request {
            state.notify_cursor_shape(0);
        }
    }
}

impl GlobalDispatch<WpCursorShapeManagerV1, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<WpCursorShapeManagerV1>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        data_init.init(resource, ());
    }
}

impl Dispatch<WpCursorShapeManagerV1, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WpCursorShapeManagerV1,
        request: wp_cursor_shape_manager_v1::Request,
        _data: &(),
        _dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            wp_cursor_shape_manager_v1::Request::GetPointer {
                cursor_shape_device,
                ..
            }
            | wp_cursor_shape_manager_v1::Request::GetTabletToolV2 {
                cursor_shape_device,
                ..
            } => {
                data_init.init(cursor_shape_device, ());
            }
            _ => {}
        }
    }
}

impl Dispatch<WpCursorShapeDeviceV1, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        _resource: &WpCursorShapeDeviceV1,
        request: wp_cursor_shape_device_v1::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
        if let wp_cursor_shape_device_v1::Request::SetShape {
            shape: WEnum::Value(shape),
            ..
        } = request
        {
            let code = match shape {
                CursorShape::Default | CursorShape::ContextMenu => 1,
                CursorShape::Pointer => 2,
                CursorShape::Text | CursorShape::VerticalText => 3,
                CursorShape::Grab
                | CursorShape::Grabbing
                | CursorShape::Move
                | CursorShape::AllScroll => 4,
                CursorShape::Crosshair => 5,
                CursorShape::Wait | CursorShape::Progress => 6,
                CursorShape::NotAllowed | CursorShape::NoDrop => 7,
                CursorShape::Help => 8,
                _ => 1,
            };
            state.notify_cursor_shape(code);
        }
    }
}

impl GlobalDispatch<WlDataDeviceManager, ()> for DmabufState {
    fn bind(
        _state: &mut Self,
        _dh: &DisplayHandle,
        _client: &Client,
        resource: New<WlDataDeviceManager>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        data_init.init(resource, ());
    }
}

impl Dispatch<WlDataDeviceManager, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        _resource: &WlDataDeviceManager,
        request: wl_data_device_manager::Request,
        _data: &(),
        dh: &DisplayHandle,
        data_init: &mut DataInit<'_, Self>,
    ) {
        match request {
            wl_data_device_manager::Request::CreateDataSource { id } => {
                data_init.init(id, DataSourceData::default());
            }
            wl_data_device_manager::Request::GetDataDevice { id, .. } => {
                let dd = data_init.init(id, ());
                state.data_devices.retain(|d| d.is_alive());
                state.data_devices.push(dd.clone());
                if let Some(text) = state.clipboard_text.clone() {
                    state.send_clipboard_offer_to(&dd, dh, &text);
                }
            }
            _ => {}
        }
    }
}

impl Dispatch<WlDataDevice, ()> for DmabufState {
    fn request(
        state: &mut Self,
        _client: &Client,
        _resource: &WlDataDevice,
        request: wl_data_device::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_data_device::Request::SetSelection {
            source: Some(src), ..
        } = request
        {
            let mime = src
                .data::<DataSourceData>()
                .and_then(|d| d.mime_types.lock().ok())
                .and_then(|mimes| {
                    for preferred in ["text/plain;charset=utf-8", "text/plain", "UTF8_STRING"] {
                        if mimes.iter().any(|m| m == preferred) {
                            return Some(preferred.to_string());
                        }
                    }
                    mimes.iter().find(|m| m.starts_with("text/")).cloned()
                });
            let Some(mime) = mime else {
                return;
            };
            let mut fds = [-1i32; 2];
            // SAFETY: fds points to a valid 2-element i32 array for pipe2.
            if unsafe { libc::pipe2(fds.as_mut_ptr(), libc::O_CLOEXEC) } != 0 {
                return;
            }
            // SAFETY: pipe2 succeeded and returned two valid, owned file descriptors.
            let read_fd = unsafe { OwnedFd::from_raw_fd(fds[0]) };
            // SAFETY: pipe2 succeeded and returned two valid, owned file descriptors.
            let write_fd = unsafe { OwnedFd::from_raw_fd(fds[1]) };
            src.send(mime, write_fd.as_fd());
            drop(write_fd);

            let on_clipboard = Arc::clone(&state.on_clipboard);
            let _ = std::thread::Builder::new()
                .name("bonxie-clip-rx".to_string())
                .spawn(move || {
                    use std::os::fd::AsRawFd;
                    const MAX_CLIP_BYTES: usize = 4 * 1024 * 1024;
                    let mut file = std::fs::File::from(read_fd);
                    let mut buf = Vec::new();
                    let mut chunk = [0u8; 8192];
                    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(2);

                    while buf.len() < MAX_CLIP_BYTES {
                        if on_clipboard.lock().map(|g| g.is_none()).unwrap_or(true) {
                            return;
                        }
                        let now = std::time::Instant::now();
                        if now >= deadline {
                            break;
                        }
                        let wait_ms = deadline.saturating_duration_since(now).as_millis().min(100) as i32;
                        let mut pfd = libc::pollfd {
                            fd: file.as_raw_fd(),
                            events: libc::POLLIN,
                            revents: 0,
                        };
                        // SAFETY: pfd points to a valid single pollfd struct for the open read_fd.
                        let ready = unsafe { libc::poll(&mut pfd, 1, wait_ms) };
                        if ready < 0 {
                            let err = std::io::Error::last_os_error();
                            if err.kind() == std::io::ErrorKind::Interrupted {
                                continue;
                            }
                            break;
                        }
                        if ready == 0 {
                            continue;
                        }
                        let max_read = chunk.len().min(MAX_CLIP_BYTES - buf.len());
                        match file.read(&mut chunk[..max_read]) {
                            Ok(0) | Err(_) => break,
                            Ok(n) => buf.extend_from_slice(&chunk[..n]),
                        }
                    }

                    if let Ok(cb_opt) = on_clipboard.lock() {
                        if let Some((cb, user_data)) = *cb_opt {
                            cb(user_data, buf.as_ptr(), buf.len());
                        }
                    }
                });
        }
    }
}

impl Dispatch<WlDataSource, DataSourceData> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlDataSource,
        request: wl_data_source::Request,
        data: &DataSourceData,
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_data_source::Request::Offer { mime_type } = request {
            if let Ok(mut mimes) = data.mime_types.lock() {
                mimes.push(mime_type);
            }
        }
    }
}

impl Dispatch<WlDataOffer, String> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlDataOffer,
        request: wl_data_offer::Request,
        data: &String,
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
        if let wl_data_offer::Request::Receive { fd, .. } = request {
            let mut file = std::fs::File::from(fd);
            let _ = file.write_all(data.as_bytes());
        }
    }
}

impl Dispatch<WlKeyboard, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlKeyboard,
        _request: wl_keyboard::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}


impl GlobalDispatch<WlOutput, ()> for DmabufState {
    fn bind(
        state: &mut Self,
        dh: &DisplayHandle,
        _client: &Client,
        resource: New<WlOutput>,
        _global_data: &(),
        data_init: &mut DataInit<'_, Self>,
    ) {
        let out = data_init.init(resource, ());
        out.geometry(
            0,
            0,
            338,
            190,
            Subpixel::Unknown,
            "Beyond".to_string(),
            "Embedded".to_string(),
            wl_output::Transform::Normal,
        );
        out.mode(
            Mode::Current | Mode::Preferred,
            state.desired_width,
            state.desired_height,
            state.refresh_mhz as i32,
        );
        out.scale(1);
        out.done();
        state.prune_stale_resources();
        if let Some(surface) = &state.main_surface {
            if super::same_client(dh, surface, &out) {
                surface.enter(&out);
            }
        }
        state.outputs.push(out);
    }
}

impl Dispatch<WlOutput, ()> for DmabufState {
    fn request(
        _state: &mut Self,
        _client: &Client,
        _resource: &WlOutput,
        _request: wl_output::Request,
        _data: &(),
        _dh: &DisplayHandle,
        _data_init: &mut DataInit<'_, Self>,
    ) {
    }
}

