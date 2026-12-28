# Changelog

All notable changes to DeskWeave are documented here using [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and semantic versioning.

## [0.7.1] - 2026-12-28

### Added

- **All drives** - The system panel lists every ready fixed drive with its free space and a usage bar, system drive first. Read and write rates are shown for the system drive only. Network, removable and optical drives, drives that are not ready and `subst` letters are not shown.

### Changed

- **Worth a look** - Warns about any nearly full fixed drive, not only the system drive. The system drive keeps its limits; another drive must have less than 10% and less than 20 GiB free, or 3% and 5 GiB for critical, so a large drive kept nearly full on purpose stays quiet.
- **Disk rates** - The system drive's read and write rates count only that volume, not other partitions on the same physical disk.

## [0.7.0] - 2026-12-28

### Added

- **Worth a look** - A new panel lists conditions that have lasted long enough to matter: an app keeping a CPU core busy for 10 minutes, app memory that keeps growing, low memory or commit, a nearly full system drive, a hot CPU, a low battery, AI limits that are reached or forecast to run out before reset, and dev servers idle for an hour. Resolved items stay dimmed for 15 minutes.
- **Dev servers** - A new panel shows local servers listening on ports 1024-49151, such as Node.js, .NET, Python, Docker and databases, with the inferred project, ports, uptime or idle time, and a LAN tag when other devices can connect.
- **Last 24 hours** - A new panel shows average CPU for each hour, colored by the app that used the most CPU, and the busiest hour. History is recorded only while DeskWeave runs.
- **Battery** - On laptops, the system panel shows charge, time left or time to full, power draw, battery health and cycle count when the firmware reports them.
- **Network today** - The system panel shows today's download and upload totals for the active connection, kept across restarts and reset at local midnight.
- **Memory detail** - The system panel shows compressed memory, commit charge and page file use.
- **Panels menu** - Turn Worth a look, Dev servers and Last 24 hours on or off from the tray. The choice persists. Hiding Dev servers stops its port checks, and hiding Last 24 hours pauses recording.

### Changed

- **System panel** - CPU, RAM, system drive and battery use appear as ring gauges above the CPU history and detail lines.
- **Layout** - Optional panels fill the left side column by column after AI subscriptions and agent activity, and hide when there is no room.

## [0.6.1] - 2026-12-17

### Fixed

- **System and Top Processes** - Fix flicker caused by the panels repeatedly resizing on shorter displays.

## [0.6.0] - 2026-12-14

### Added

- **Fan readings** - Show available system and adapter fan speeds together, including stopped fans.

### Changed

- **Wi-Fi details** - Refresh the network name on connection changes instead of polling; remove the stale signal-strength display.

## [0.5.0] - 2026-11-17

### Changed

- **Antigravity model quota** - Show the CLI's Gemini and Claude/GPT weekly and five-hour quota remaining, instead of hiding the provider when AI credits are unavailable.

## [0.4.1] - 2026-11-17

### Fixed

- **Antigravity credits** - Show the reported AI credit balance instead of model rate limits. Hide Antigravity when no supported balance is available, including cached model-only entries; an explicitly reported zero balance remains visible.

## [0.4.0] - 2026-11-12

### Added

- **Agent attention** - Opt into Claude Code lifecycle hooks to see independent coding turns, approval/input requests and recent outcomes, with explicit disconnected/unknown states and safe workspace navigation from the tray.

## [0.3.0] - 2026-11-11

### Added

- **Estimated quota runway** - See whether recent subscription usage is likely to last until reset, with clear indication when there is not enough fresh history for an estimate.

## [0.2.0] - 2026-11-11

### Added

- **Service health** - Show public Claude and OpenAI health alongside GitHub and Copilot, with a grouped provider overview, independently selectable providers, official status links and clearly marked offline readings.
- **Per-process resource rankings** - Show the top three processes independently by CPU, working-set memory and GPU utilization in a dedicated widget window, with color-coded sections, ranked rows and relative usage bars. Keep its width aligned with the System panel when scaling to fit the screen.

## [0.1.0] - 2026-11-06

### Added

- **AI subscription headroom** - Display recognized paid Claude, Codex, GitHub Copilot and Antigravity plans, supported usage limits and reset times using existing provider sign-ins.
- **Local machine health** - View CPU history, RAM, system-drive space and I/O, network rates, and available GPU/NPU engine, memory and optional sensor readings. Unsupported accelerator readings stay hidden; measured idle zeros remain visible.
- **Balanced world clocks** - Keep local time centered between eight cities on each side, with UTC offsets and day-change markers.
- **GitHub service status** - See public service health, active incidents, components and maintenance, with explicitly marked last-known readings while offline.
- **Per-screen widgets** - Choose primary, secondary or both displays from the tray, with saved preferences, per-monitor DPI/layout and a primary fallback when the selected secondary disconnects.
- **Portable Windows build** - Run the self-contained Windows x64 ZIP without installing the .NET SDK or runtime.
