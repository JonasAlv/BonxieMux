use std::io::{Seek, Write};
use std::os::fd::AsFd;
use std::process::Command;
use std::sync::OnceLock;
use uuid::Uuid;
use wayland_server::protocol::wl_keyboard::{KeymapFormat, WlKeyboard};
use wayland_server::Resource;

macro_rules! warn { ($($t:tt)*) => { eprintln!($($t)*); }; }

fn probe_host_wayland_keymap() -> Option<Vec<u8>> {
    use std::io::Read;
    use wayland_client::protocol::{
        wl_keyboard as c_kb, wl_registry as c_reg, wl_seat as c_seat,
    };
    use wayland_client::{Connection, Dispatch as CDispatch, QueueHandle, WEnum};

    #[derive(Default)]
    struct KeymapProbe {
        seat: Option<c_seat::WlSeat>,
        kb: Option<c_kb::WlKeyboard>,
        keymap: Option<Vec<u8>>,
    }

    impl CDispatch<c_reg::WlRegistry, ()> for KeymapProbe {
        fn event(
            state: &mut Self,
            registry: &c_reg::WlRegistry,
            event: c_reg::Event,
            _: &(),
            _: &Connection,
            qh: &QueueHandle<Self>,
        ) {
            if let c_reg::Event::Global {
                name,
                interface,
                version,
            } = event
            {
                if interface == "wl_seat" && state.seat.is_none() {
                    state.seat = Some(registry.bind::<c_seat::WlSeat, _, _>(
                        name,
                        version.min(5),
                        qh,
                        (),
                    ));
                }
            }
        }
    }

    impl CDispatch<c_seat::WlSeat, ()> for KeymapProbe {
        fn event(
            state: &mut Self,
            seat: &c_seat::WlSeat,
            event: c_seat::Event,
            _: &(),
            _: &Connection,
            qh: &QueueHandle<Self>,
        ) {
            if let c_seat::Event::Capabilities {
                capabilities: WEnum::Value(caps),
            } = event
            {
                if caps.contains(c_seat::Capability::Keyboard) && state.kb.is_none() {
                    state.kb = Some(seat.get_keyboard(qh, ()));
                }
            }
        }
    }

    impl CDispatch<c_kb::WlKeyboard, ()> for KeymapProbe {
        fn event(
            state: &mut Self,
            _: &c_kb::WlKeyboard,
            event: c_kb::Event,
            _: &(),
            _: &Connection,
            _: &QueueHandle<Self>,
        ) {
            if let c_kb::Event::Keymap {
                format: WEnum::Value(c_kb::KeymapFormat::XkbV1),
                fd,
                size,
            } = event
            {
                let mut file = std::fs::File::from(fd);
                let mut buf = vec![0u8; size as usize];
                if file.read_exact(&mut buf).is_ok() {
                    while buf.last() == Some(&0) {
                        buf.pop();
                    }
                    if !buf.is_empty() {
                        state.keymap = Some(buf);
                    }
                }
            }
        }
    }

    let conn = Connection::connect_to_env().ok()?;
    let mut queue = conn.new_event_queue();
    let qh = queue.handle();
    let mut probe = KeymapProbe::default();
    let _registry = conn.display().get_registry(&qh, ());
    let _ = queue.roundtrip(&mut probe);
    let _ = queue.roundtrip(&mut probe);
    if probe.keymap.is_none() {
        let _ = queue.roundtrip(&mut probe);
    }
    probe.keymap
}

fn compile_xkb_fallback() -> Option<Vec<u8>> {
    let mut args: Vec<String> = Vec::new();
    if let Ok(model) = std::env::var("XKB_DEFAULT_MODEL") {
        if !model.trim().is_empty() {
            args.push("-model".into());
            args.push(model.trim().into());
        }
    }
    if let Ok(layout) = std::env::var("XKB_DEFAULT_LAYOUT") {
        if !layout.trim().is_empty() {
            args.push("-layout".into());
            args.push(layout.trim().into());
        }
    }
    if let Ok(variant) = std::env::var("XKB_DEFAULT_VARIANT") {
        if !variant.trim().is_empty() {
            args.push("-variant".into());
            args.push(variant.trim().into());
        }
    }
    args.push("-print".into());

    let setxkb = Command::new("setxkbmap")
        .args(&args)
        .output()
        .ok()
        .filter(|o| o.status.success() && !o.stdout.is_empty())
        .or_else(|| {
            Command::new("setxkbmap")
                .args(["-model", "pc105", "-layout", "us", "-print"])
                .output()
                .ok()
                .filter(|o| o.status.success() && !o.stdout.is_empty())
        })?;
    let mut child = Command::new("xkbcomp")
        .args(["-xkb", "-", "-"])
        .stdin(std::process::Stdio::piped())
        .stdout(std::process::Stdio::piped())
        .stderr(std::process::Stdio::null())
        .spawn()
        .ok()?;
    if let Some(mut stdin) = child.stdin.take() {
        let _ = stdin.write_all(&setxkb.stdout);
    }
    let out = child.wait_with_output().ok()?;
    if out.status.success() && !out.stdout.is_empty() {
        Some(out.stdout)
    } else {
        None
    }
}

fn cached_xkb_keymap() -> Option<&'static [u8]> {
    static KEYMAP: OnceLock<Option<Vec<u8>>> = OnceLock::new();
    KEYMAP
        .get_or_init(|| probe_host_wayland_keymap().or_else(compile_xkb_fallback))
        .as_deref()
}

pub(super) fn send_keymap(kb: &WlKeyboard) {
    let Some(bytes) = cached_xkb_keymap() else {
        warn!("No XKB keymap available for embedded keyboard");
        return;
    };
    let path = std::env::temp_dir().join(format!("beyond-xkb-{}.xkb", Uuid::new_v4().simple()));
    let Ok(mut file) = std::fs::OpenOptions::new()
        .read(true)
        .write(true)
        .create_new(true)
        .open(&path)
    else {
        return;
    };
    let _ = std::fs::remove_file(&path);
    if file.write_all(bytes).is_err() || file.rewind().is_err() {
        return;
    }
    kb.keymap(KeymapFormat::XkbV1, file.as_fd(), bytes.len() as u32);
    if kb.version() >= 4 {
        kb.repeat_info(25, 400);
    }
}
