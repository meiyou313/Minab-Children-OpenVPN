# Minab Changelog

## v0.9.9.0
- Fixed Android home-screen widgets and Windows floating desktop widget staying out of sync with live VPN state
- Added connection/disconnection pop-up alerts (on for Windows, optional for Android) and optional gentle connect/disconnect chimes
- Added left and right scroll arrows to the Windows server group strip
- Fixed the Android group delete confirmation dialog so all action buttons fit cleanly inside the card
- Added a Delete button inside the Windows server edit screen
- Distinguished up-to-date vs available-update styling in About/Update checks and hid the Download button when already up to date
- Routed external `.ovpn` and `.zip` file opens and Windows drag-and-drop through Bulk Import with staged group and login selection

## v0.9.8.9
- Fixed Windows titlebar and taskbar icon, and modernized the System Tray menu for Light and Dark themes
- Added window-wide drag-and-drop and direct `.ovpn` file opening on Windows, and routed file-manager/messenger `.ovpn` opens to Minab's importer with credentials support on Android
- Added pulsing blue dots for newly imported configs/groups and `NEW` badges for new groups across Android and Windows
- Repaired Windows Per-App split tunnel routing and DNS handling, and redesigned its settings UI with clear mode guides
- Improved background country auto-grouping on import and added a Cancel button to update checks

## v0.9.8.8
- Added Per-App VPN split tunneling on Windows (include or bypass selected .exe apps)
- Upgraded Windows System Tray Connect menu with hover submenus for Best, Last, Favorites, Fastest, and Groups
- Fixed oversized transparent border so Windows tray, taskbar, header, and EXE icons display full-size
- Set single-row group chips as default on Android and Windows
- Fixed Android Average per hour speed chart sampling and rate calculation

## v0.9.8.7
- Fixed high RAM and CPU usage during Real Test on Windows
- Clean single-file Windows portable folder and real Minab system tray icon
- Automatic in-app update check with What's New release notes
- Added multi-row group chips toggle on Home and Configs
- Added working-server actions in Test History (add to group, star, share, copy)
- Modern Bulk Import success popup, collapsible About features, and smoother Dark/Light transition
- Unified OpenVPN Log inside Diagnostics, full Sort menu on Home, and UI/layout fixes across tabs

## v0.9.8.6
- Removed the "All" option from "Healthy servers to find" in Real Test settings
- Fixed Windows OpenVPN connection freeze and duplicate log lines
- Fixed false "Blocked" results on healthy servers during Windows Real Test (DNS flush and IPv4-first probe)
- Published both classic (`old`) and redesigned (`new`) Windows x64 builds

## v0.9.8.5
- Faster multi-port failover on Windows OpenVPN configs
- Added Windows DNS leak protection (`block-outside-dns`)
- Improved Windows Real Test HTTP checks and cleaner Wintun teardown
- Persisted Windows OpenVPN logs across app restarts

## v0.9.8.4
- Added explicit Save button in Server Edit
- Natural numeric sorting (`1, 2, 4, 51, 135`) for server names
- Smarter duplicate removal across multi-remote servers and auto-copy suffixes
- Fixed Windows rapid disconnect/reconnect loop
- Added "Hide runs with 0 working" filter in Test History
- Added Real Test cancel confirmation and automatic pause/resume on Wi-Fi drop
- Bulk Import UI polish (floating Home button, clearer group box, modern Windows dropdown)

## v0.9.8.3
- Added the full Windows x64 desktop edition alongside Android (OpenVPN + Wintun, Power Orb, Ping & Real Test, groups, Smart Tools, Test History, speed graphs, backups, tray, and desktop widget)

## v0.9.8.2
- Starting Ping or Real Test clears prior results and restores untested servers as muted gray pills if stopped early
- Ranked fresh test results ahead of restored gray pills in lists and Best Server
- Updated README, docs, About features, and FAQ text

## v0.9.8.1
- Fixed crash when opening Diagnostics & Debug Logs
- Fixed instant row highlight halos and spinner states during connect/disconnect/tests
- Instant cancel when tapping disconnect while connecting
- Fixed ghost auto-reconnect and false "Connected" status

## v0.9.8
- Unique multi-group server architecture (no duplicate copies; global sync for stars, credentials, and test results)
- Added Smart Tools menu, Dead ("never-working") servers cleanup, and Clean empty groups
- Cross-platform zero-credential backups and shares with standardized dated filenames
- Redesigned Set User/Pass scope warnings and modernized all dialogs
- Redesigned searchable FAQ with tags and added local-only Diagnostics Center
- Fixed Bulk Import ZIP freezes, badge column alignment, manual disconnect loops, and notification tap target

## v0.9.7.2
- Polished server row layout, Real Test badge colors, and compact bottom navigation bar
- Redesigned Settings with segmented theme picker, flag pickers, and collapsible Advanced section
- Improved Graph layout and daily bar sizing
- Improved Configs toolbar, unified test/backup scope, and Edit Configs layout
- Modernized category, tools, and confirmation dialogs

## v0.9.7.1
- Fixed disconnect auto-reconnect loop
- Added instant connecting/connected row halos and pinned row numbers
- Added shared Sort picker, live group counts, duplicate/failed cleanup, and cross-tab sync
- Added network-aware Test History, Real Test URL presets, and IP country re-detection
- Added Scoped Shared Login and compact Bulk Import layout

## v0.9.7
- Added live speed, duration, and session data bar inside Home Connect Card
- Automatic IP-based country grouping and Active/Inactive filter tabs
- Added Day/Night/System theme selector and multi-language support
- Redesigned Graph, About, Bulk Import, and bottom navigation icons
- Added monochrome status-bar icon and 3 home-screen widgets
- Moved crash/debug logs into Settings

## v0.9.6.7
- Fixed immediate startup crash on launch introduced in v0.9.6.6

## v0.9.6.6
- Replaced Connect button with animated Power Orb across all connection states
- Smooth, lag-free tab switching using virtualized lists and background caching
- Added dedicated Test Progress card and locked Connect area during active tests

## v0.9.6.5
- Fixed Real Test settings stepper buttons and single-row layout
- Server country flags now match the server host/IP instead of the group name
- Compact Bulk Import layout with post-pick login prompt
- Added green connecting halo/spinner on server rows and single-line Graph footer

## v0.9.6.4
- Fixed Ping/Real badge column alignment and reduced list lag during tests
- Moved Bulk Import group picker to the top of the screen
- Real Test countdown now shows total remaining time for the full run
- Animated Connect button at rest and made Real Test settings more compact

## v0.9.6.3
- Added animated Lottie Connect button and more compact Real Test settings
- Cleared both test columns at test start to prevent stale results mixing in
- Improved Bulk Import group selection and automatic country detection
- Added dimmed Connect button and countdown progress during Real Test

## v0.9.6.2
- Replaced Real Test settings dialog with an instant-saving inline panel
- Ping Test clears old badges before running and sorts results by lowest ping
- Real Test respects "test unpinged" off and stops after finding the target number of healthy servers

## v0.9.6.1
- Fixed update checker to detect pre-releases properly
- Improved Data Used charts (12 scrollable bars, highlighted current period, jump-to-now button, fixed label clipping)
- Fixed clipped server names on Home and steady status text during Real Test
- Added Real Test settings (wait time, server count, unpinged toggle)

## v0.9.6
- Fixed the tab-switch crash on the Graph Data Used bar strip

## v0.9.5
- Added built-in local crash reporter dialog and guarded tab-switch paths

## v0.9.4
- Fixed startup crash from v0.9.3 by restoring lazy tab loading and guarded fragment startup

## v0.9.3
- Fixed tab-switch freezes and skipped redundant list rebuilds
- Fixed public IP & country flag display before and after connecting
- Prevented long server names from wrapping and clipping

## v0.9.2
- Fixed tab-switch hangs caused by blocking profile lookups and stale disconnect state
- Fixed app title visibility in the top toolbar and monochrome connecting notification icon

## v0.9.1
- Added Favorites tab, group reordering, Configs search, and Per-app VPN bypass mode
- Fixed live Data Used counters with 50-day swipeable Daily chart
- Redesigned Home connected panel, Configs rows, and compact About page
- Improved Ping/Real test accuracy, Auto-failover safety, and server editor stability

## v0.9
- Added Connect to Best Server, Auto-failover, post-connect IP check, Search, Favorites, Home widget, Per-app VPN, Link import, and Full backup/restore
- New pink-backpack app icon and update notifications
- Fixed false low TCP/ICMP ping readings and removed broken top-bar "+" action
- Trimmed About, unified Configs scroll, and expanded FAQ

## v0.8
- Renamed app to Minab OpenVPN and updated About, Settings, and FAQ
- Added Copy/Move between groups in Configs and group-scoped Ping/Real tests
- Faster Real Test via quick pre-check, less sensitive tab swipe, and fixed Graph tab chips

## v0.7
- Added Data Used bar charts (Daily, Weekly, Monthly) and new backpack app icon
- Fixed false "Real: 0 ms" badges, badge column alignment, button clipping, and post-test sorting
- Highlighted connected server row with tappable ping retest

## v0.6
- Added Real Test to verify actual end-to-end internet access through each server

## v0.5.1
- Fixed immediate startup crash introduced in v0.5

## v0.5
- Added country flags on config rows, single-scroll Home, selective delete/share ZIP in Configs, compact bottom tab bar, and memorial header line
