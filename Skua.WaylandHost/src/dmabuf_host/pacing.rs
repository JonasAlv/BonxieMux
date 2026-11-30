use std::path::PathBuf;
use std::time::Duration;

pub(super) fn read_uncapped_file(path: &Option<PathBuf>) -> bool {
    path.as_ref()
        .and_then(|p| std::fs::read_to_string(p).ok())
        .is_some_and(|s| s.trim().eq_ignore_ascii_case("on"))
}

pub(super) fn read_interpolation_file(path: &Option<PathBuf>) -> bool {
    path.as_ref().is_some_and(|p| p.exists())
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum FrameCbDecision {
    FlushNow,
    WaitMs(i32),
}

// Tracks monotonic u64 `presented_serial >= frame_serial` (NOT a single AtomicBool, which can
// allow a stale presentation ack to flush a newer unpresented frame's callback) and enforces a
// 95% refresh-period floor (`950_000_000 / refresh_mhz`) so VSync stays tightly locked to the
// monitor refresh rate while tolerating minor compositor jitter without dropping 24 FPS cadence.
#[allow(clippy::too_many_arguments)]
pub(super) fn decide_frame_cb_action(
    has_pending_cbs: bool,
    visible: bool,
    uncapped: bool,
    refresh_mhz: u32,
    frame_serial: u64,
    presented_serial: u64,
    elapsed_since_flush: Duration,
    elapsed_since_pending: Duration,
) -> FrameCbDecision {
    if !has_pending_cbs {
        return FrameCbDecision::WaitMs(2000);
    }

    if !visible {
        const HIDDEN_CB_INTERVAL: Duration = Duration::from_millis(50);
        if elapsed_since_pending >= HIDDEN_CB_INTERVAL {
            return FrameCbDecision::FlushNow;
        }
        let rem = HIDDEN_CB_INTERVAL.saturating_sub(elapsed_since_pending);
        return FrameCbDecision::WaitMs((rem.as_millis() as i32).clamp(1, 50));
    }

    if uncapped {
        return FrameCbDecision::FlushNow;
    }

    let clamped_mhz = u64::from(refresh_mhz.max(24_000));
    let min_cb_interval = Duration::from_micros((950_000_000u64 / clamped_mhz).max(1000));
    let fallback_timeout = Duration::from_millis((2_500_000u64 / clamped_mhz).clamp(40, 100));
    let is_presented = presented_serial >= frame_serial;

    if (is_presented && elapsed_since_flush >= min_cb_interval)
        || elapsed_since_pending >= fallback_timeout
    {
        return FrameCbDecision::FlushNow;
    }

    if is_presented {
        let rem = min_cb_interval.saturating_sub(elapsed_since_flush);
        return FrameCbDecision::WaitMs((rem.as_millis() as i32).clamp(1, 50));
    }

    let rem = fallback_timeout.saturating_sub(elapsed_since_pending);
    FrameCbDecision::WaitMs((rem.as_millis() as i32).clamp(1, 50))
}


#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cadence_24fps_on_60hz_flushes_immediately_when_presented() {
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                10,
                10,
                Duration::from_millis(41),
                Duration::from_millis(5),
            ),
            FrameCbDecision::FlushNow
        );
    }

    #[test]
    fn vsync_jitter_16ms_on_60hz_flushes_immediately() {
        // 95% of 16.67ms = 15.83ms, so a 16ms early vsync still flushes immediately.
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                20,
                20,
                Duration::from_millis(16),
                Duration::from_millis(6),
            ),
            FrameCbDecision::FlushNow
        );
    }

    #[test]
    fn too_early_presented_waits_exact_remaining_ms_then_flushes() {
        // At 60Hz, min_cb_interval = 15.83ms. At elapsed=4ms, wait ~11ms (not 50ms!),
        // then flush as soon as elapsed reaches 16ms.
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                21,
                21,
                Duration::from_millis(4),
                Duration::from_millis(4),
            ),
            FrameCbDecision::WaitMs(11)
        );
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                21,
                21,
                Duration::from_millis(16),
                Duration::from_millis(16),
            ),
            FrameCbDecision::FlushNow
        );
    }

    #[test]
    fn unpresented_frame_waits_until_fallback_timeout() {
        // 2_500_000 / 60_000 = 41ms fallback timeout on 60Hz.
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                5,
                4,
                Duration::from_millis(20),
                Duration::from_millis(10),
            ),
            FrameCbDecision::WaitMs(31)
        );
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                false,
                60_000,
                5,
                4,
                Duration::from_millis(41),
                Duration::from_millis(41),
            ),
            FrameCbDecision::FlushNow
        );
    }

    #[test]
    fn hidden_tab_throttles_to_50ms_and_uncapped_flushes_immediately() {
        assert_eq!(
            decide_frame_cb_action(
                true,
                false,
                true,
                60_000,
                8,
                0,
                Duration::from_millis(20),
                Duration::from_millis(20),
            ),
            FrameCbDecision::WaitMs(30)
        );
        assert_eq!(
            decide_frame_cb_action(
                true,
                false,
                false,
                60_000,
                8,
                8,
                Duration::from_millis(50),
                Duration::from_millis(50),
            ),
            FrameCbDecision::FlushNow
        );
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                true,
                60_000,
                8,
                0,
                Duration::from_millis(0),
                Duration::from_millis(0),
            ),
            FrameCbDecision::FlushNow
        );
    }

    #[test]
    fn uncapped_setting_without_interpolation_remains_vsync_paced() {
        let state_effective_uncapped = false; // uncapped=true && interpolation=false
        // At 100Hz, fallback_timeout clamps to 40ms; with 5ms elapsed and frame 12 unpresented, WaitMs(35).
        assert_eq!(
            decide_frame_cb_action(
                true,
                true,
                state_effective_uncapped,
                100_000,
                12,
                11,
                Duration::from_millis(5),
                Duration::from_millis(5),
            ),
            FrameCbDecision::WaitMs(35)
        );
    }
}
