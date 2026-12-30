use std::io::{Seek, Write};
use std::os::fd::AsFd;
use std::os::unix::fs::MetadataExt;
use std::sync::OnceLock;
use uuid::Uuid;
use wayland_protocols::wp::linux_dmabuf::zv1::server::zwp_linux_dmabuf_feedback_v1::{
    TrancheFlags, ZwpLinuxDmabufFeedbackV1,
};

pub(super) struct DmabufCaps {
    pub(super) main_device: Option<Vec<u8>>,
    pub(super) entries: Vec<(u32, u64)>,
}

fn probe_host_dmabuf_caps() -> DmabufCaps {
    use std::os::fd::AsRawFd;
    use wayland_client::protocol::wl_registry as c_reg;
    use wayland_client::{Connection, Dispatch as CDispatch, QueueHandle};
    use wayland_protocols::wp::linux_dmabuf::zv1::client::{
        zwp_linux_dmabuf_feedback_v1 as c_fb, zwp_linux_dmabuf_v1 as c_dmabuf,
    };

    const DRM_FORMAT_XRGB8888: u32 = 0x34325258;
    const DRM_FORMAT_ARGB8888: u32 = 0x34325241;
    const MOD_INVALID: u64 = 0x00ff_ffff_ffff_ffff;

    #[derive(Default)]
    struct DmabufProbe {
        dmabuf: Option<c_dmabuf::ZwpLinuxDmabufV1>,
        feedback: Option<c_fb::ZwpLinuxDmabufFeedbackV1>,
        pub(super) main_device: Option<Vec<u8>>,
        pub(super) entries: Vec<(u32, u64)>,
    }

    impl DmabufProbe {
        fn push_unique(&mut self, fmt: u32, modifier: u64) {
            if (fmt == DRM_FORMAT_XRGB8888 || fmt == DRM_FORMAT_ARGB8888)
                && !self.entries.contains(&(fmt, modifier))
            {
                self.entries.push((fmt, modifier));
            }
        }
    }

    impl CDispatch<c_reg::WlRegistry, ()> for DmabufProbe {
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
                if interface == "zwp_linux_dmabuf_v1" && state.dmabuf.is_none() {
                    let bound = registry.bind::<c_dmabuf::ZwpLinuxDmabufV1, _, _>(
                        name,
                        version.min(4),
                        qh,
                        (),
                    );
                    if version >= 4 {
                        state.feedback = Some(bound.get_default_feedback(qh, ()));
                    }
                    state.dmabuf = Some(bound);
                }
            }
        }
    }

    impl CDispatch<c_dmabuf::ZwpLinuxDmabufV1, ()> for DmabufProbe {
        fn event(
            state: &mut Self,
            _: &c_dmabuf::ZwpLinuxDmabufV1,
            event: c_dmabuf::Event,
            _: &(),
            _: &Connection,
            _: &QueueHandle<Self>,
        ) {
            if let c_dmabuf::Event::Modifier {
                format,
                modifier_hi,
                modifier_lo,
            } = event
            {
                let modifier = (u64::from(modifier_hi) << 32) | u64::from(modifier_lo);
                state.push_unique(format, modifier);
            }
        }
    }

    impl CDispatch<c_fb::ZwpLinuxDmabufFeedbackV1, ()> for DmabufProbe {
        fn event(
            state: &mut Self,
            _: &c_fb::ZwpLinuxDmabufFeedbackV1,
            event: c_fb::Event,
            _: &(),
            _: &Connection,
            _: &QueueHandle<Self>,
        ) {
            match event {
                c_fb::Event::MainDevice { device } => {
                    if !device.is_empty() {
                        state.main_device = Some(device);
                    }
                }
                c_fb::Event::FormatTable { fd, size } => {
                    let len = size as usize;
                    if len >= 16 {
                        // Wayland zwp_linux_dmabuf_feedback_v1 requires mmap(MAP_PRIVATE) on format_table;
                        // read() advances the compositor's shared memfd offset to EOF for subsequent launches.
                        // SAFETY: Mapping `len` read-only private bytes from a valid compositor-supplied memfd.
                        let ptr = unsafe {
                            libc::mmap(
                                std::ptr::null_mut(),
                                len,
                                libc::PROT_READ,
                                libc::MAP_PRIVATE,
                                fd.as_raw_fd(),
                                0,
                            )
                        };
                        if ptr != libc::MAP_FAILED {
                            // SAFETY: `ptr` is valid for `len` bytes until `munmap`.
                            let buf = unsafe { std::slice::from_raw_parts(ptr.cast::<u8>(), len) };
                            for chunk in buf.as_chunks::<16>().0 {
                                let fmt = u32::from_ne_bytes([chunk[0], chunk[1], chunk[2], chunk[3]]);
                                let modifier = u64::from_ne_bytes([
                                    chunk[8], chunk[9], chunk[10], chunk[11], chunk[12], chunk[13],
                                    chunk[14], chunk[15],
                                ]);
                                state.push_unique(fmt, modifier);
                            }
                            // SAFETY: `ptr` and `len` match the successful `mmap` call above.
                            unsafe {
                                libc::munmap(ptr, len);
                            }
                        }
                    }
                }
                _ => {}
            }
        }
    }

    let mut probe = DmabufProbe::default();
    if let Ok(conn) = Connection::connect_to_env() {
        let mut queue = conn.new_event_queue();
        let qh = queue.handle();
        let _registry = conn.display().get_registry(&qh, ());
        let _ = queue.roundtrip(&mut probe);
        let _ = queue.roundtrip(&mut probe);
        if probe.entries.is_empty() {
            let _ = queue.roundtrip(&mut probe);
        }
    }

    // Opt-in linear-only mode for debugging cross-API DMA-BUF modifier issues.
    if std::env::var("BONXIE_WL_LINEAR_DMABUF").as_deref() == Ok("1") {
        probe.entries.retain(|&(_, m)| m == 0 || m == MOD_INVALID);
    }

    // Only fall back to LINEAR / MOD_INVALID if the host compositor advertised no modifiers.
    if probe.entries.is_empty() {
        for &(fmt, modifier) in &[
            (DRM_FORMAT_XRGB8888, 0u64),
            (DRM_FORMAT_ARGB8888, 0u64),
            (DRM_FORMAT_XRGB8888, MOD_INVALID),
            (DRM_FORMAT_ARGB8888, MOD_INVALID),
        ] {
            probe.push_unique(fmt, modifier);
        }
    }

    let sample: Vec<String> = probe
        .entries
        .iter()
        .take(4)
        .map(|(f, m)| format!("0x{f:08x}:0x{m:016x}"))
        .collect();
    eprintln!(
        "[WaylandDmabuf] host caps: count={} main_dev={} sample=[{}]",
        probe.entries.len(),
        probe.main_device.is_some(),
        sample.join(", ")
    );

    let main_device = probe.main_device.or_else(|| {
        let dev_id: u64 = std::fs::metadata("/dev/dri/renderD128")
            .or_else(|_| std::fs::metadata("/dev/dri/card1"))
            .or_else(|_| std::fs::metadata("/dev/dri/card0"))
            .map(|m| m.rdev())
            .unwrap_or(0);
        if dev_id != 0 {
            Some(dev_id.to_ne_bytes().to_vec())
        } else {
            None
        }
    });

    DmabufCaps {
        main_device,
        entries: probe.entries,
    }
}

pub(super) fn cached_dmabuf_caps() -> &'static DmabufCaps {
    static CAPS: OnceLock<DmabufCaps> = OnceLock::new();
    CAPS.get_or_init(probe_host_dmabuf_caps)
}

pub(super) fn send_dmabuf_feedback(fb: &ZwpLinuxDmabufFeedbackV1) {
    let caps = cached_dmabuf_caps();
    let Some(dev_bytes) = caps.main_device.clone() else {
        return;
    };

    let mut table = Vec::with_capacity(caps.entries.len() * 16);
    for &(fmt, modifier) in &caps.entries {
        table.extend_from_slice(&fmt.to_ne_bytes());
        table.extend_from_slice(&0u32.to_ne_bytes());
        table.extend_from_slice(&modifier.to_ne_bytes());
    }

    let path = std::env::temp_dir().join(format!("beyond-dmabuf-tbl-{}", Uuid::new_v4().simple()));
    let Ok(mut file) = std::fs::OpenOptions::new()
        .read(true)
        .write(true)
        .create_new(true)
        .open(&path)
    else {
        return;
    };
    let _ = std::fs::remove_file(&path);
    if file.write_all(&table).is_err() || file.rewind().is_err() {
        return;
    }

    fb.main_device(dev_bytes.clone());
    fb.format_table(file.as_fd(), table.len() as u32);
    fb.tranche_target_device(dev_bytes);
    fb.tranche_flags(TrancheFlags::empty());
    let indices: Vec<u8> = (0u16..caps.entries.len() as u16)
        .flat_map(|i| i.to_ne_bytes())
        .collect();
    fb.tranche_formats(indices);
    fb.tranche_done();
    fb.done();
}
