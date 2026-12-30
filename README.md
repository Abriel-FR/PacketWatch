<p align="center"><b>English</b> · <a href="README.fr.md">Français</a></p>

<p align="center">
  <img src="docs/images/en/banner.png" alt="PacketWatch: I open it, I enter a destination, I see right away whether the network is stable" width="100%">
</p>

<p align="center">
  <a href="https://github.com/Abriel-FR/PacketWatch/actions/workflows/ci.yml"><img src="https://github.com/Abriel-FR/PacketWatch/actions/workflows/ci.yml/badge.svg?branch=main" alt="Build and test status"></a>
  <a href="https://github.com/Abriel-FR/PacketWatch/releases/latest"><img src="https://img.shields.io/github/v/release/Abriel-FR/PacketWatch?label=version&color=3FB950" alt="Latest version"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011%20%7C%20Server%202016%2B-0078D4" alt="Windows 10, 11, Server 2016+">
  <img src="https://img.shields.io/badge/Linux-x64%20(reduced%20mode)-E3B341" alt="Linux x64, reduced mode">
  <img src="https://img.shields.io/badge/languages-EN%20%7C%20FR-8957E5" alt="Languages: English and French">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-58A6FF" alt="GPL-3.0 license"></a>
</p>

<p align="center">
  <a href="https://github.com/Abriel-FR/PacketWatch/releases"><b>Download</b></a> ·
  <a href="#features">Features</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="#command-line">Command line</a> ·
  <a href="#building">Building</a>
</p>

## Why PacketWatch?

“The Internet is slow”, “the video call keeps dropping”, “it works for everyone else”: a `ping` command prints figures that scroll by, but shows neither when the connection dropped nor where.

PacketWatch pings a destination several times per second and draws each reply as a colored `|`. A two-second outage is visible at a glance, with its time. The tool then helps answer the next two questions: **where** the losses begin, and **why**.

| You are wondering… | PacketWatch answers with |
| --- | --- |
| Is my connection stable? | the signal grid and the indicator |
| Where do these occasional outages come from? | a long test, which timestamps every outage |
| Where do the losses begin? | the “All points” view and the summary of a test |
| A website or a server does not reply: what is blocking? | the “Service” line of a test |
| Is it my computer? | network card monitoring |
| Did my change improve things? | the comparison of two tests |
| Which card or which Wi-Fi is better? | two tabs, two cards, the same destination |
| How do I prove it to support? | a timestamped Excel report |

The interface is in English at first launch. The switch between the two flags, at the top right, sets it to French, and this choice is kept. PacketWatch changes nothing on the computer or the network, and never switches Wi-Fi.

## Features

### A home page ready to test

<img src="docs/images/en/home.png" alt="Home page: test bar, connection status, network devices and recent tests" width="100%">

Type a destination, or click your router, a network device or a recent test. The connection status is shown as soon as it opens.

### A grid you read at a glance

<img src="docs/images/en/window.png" alt="Test window to 8.8.8.8: indicator and route at the top, signal grid, recap and summary on the right" width="100%">

| Color | Meaning | Local network | Internet |
| :---: | --- | --- | --- |
| 🟩 `\|` | good reply | under 10 ms | under 50 ms |
| 🟨 `\|` | slightly slow | 10 to 49 ms | 50 to 149 ms |
| 🟧 `\|` | slow | 50 ms and above | 150 ms and above |
| 🟥 `\|` | lost ping | no reply | no reply |

The indicator sums up the last minute. The statistics cover the whole test: losses, latencies, jitter and worst loss streak. Up to six tests run in parallel, each in its own tab and with the network card of your choice.

At the top, the **route** shows every device up to the destination. On the right, **“What happened”** timestamps the outages and a **summary** says where the problem starts and what to check.

### Patterns that speak for themselves

<img src="docs/images/en/patterns.png" alt="Four patterns of the grid: micro-outage, bursts of latency, periodic losses, losses preceded by a computer event" width="100%">

### Locating the losses

With each ping to the destination, PacketWatch also pings, at the same moment, the router, the provider and an Internet reference (`1.1.1.1`, except for a destination on the local network). The **“All points”** view shows them one below the other: the first red row tells where the outage starts.

<img src="docs/images/en/all-points.png" alt="“All points” view: the router replies, the provider and everything after it lose at the same time" width="100%">

The **network path** follows every device along the way, and tells a real loss from a router that simply limits its replies.

<img src="docs/images/en/path.png" alt="Network path: on the left, real losses starting from hop 3; on the right, a router that limits its replies" width="100%">

### Knowing whether the computer is the cause

<table>
<tr>
<td width="50%"><img src="docs/images/en/computer.png" alt="Computer monitoring: probable cause, network card status and events" width="100%"></td>
<td width="50%">

PacketWatch reads the state of the network card every second:

- cable unplugged, link speed dropping;
- change of Wi-Fi access point, weak signal;
- address, gateway or DHCP lease changed;
- VPN up or down;
- resume from sleep, card errors.

Clicking “This computer”, at the start of the route, opens this detail. Each event appears in blue in the grid. When events explain most of the losses, a **probable cause** is displayed.

</td>
</tr>
</table>

### Finding what blocks a service

Add a port to a test, or paste an `https://` address: the **Service** line checks, in order, the name (DNS), the machine (ping), the port, then the website (HTTPS and certificate). It stops at the step that blocks and suggests a lead.

<img src="docs/images/en/service.png" alt="Service line: top, every step replies; bottom, port 443 does not reply, probably a firewall" width="100%">

If the port is blocked, a second line under the route shows **at which level**: a device on the route (firewall, microsegmentation) or the server itself. On Windows, an optional button allows reading the routers' replies, which the computer's firewall hides by default.

<img src="docs/images/en/block.png" alt="The ping reaches the destination; the connection to port 1433 stops after the second device" width="100%">

PacketWatch also reports a return route that may differ from the way out. This is a lead, not proof.

### Choosing the right Wi-Fi

The **Wi-Fi** tab draws the Wi-Fi networks around you, channel by channel, and tells you if another channel is less busy than yours (Windows, with a Wi-Fi card).

<img src="docs/images/en/wifi.png" alt="Wi-Fi tab: channel 6 is shared with four other networks, channel 11 is almost free" width="100%">

| Around you | Starting setting on the router |
| --- | --- |
| Apartment building, many neighbors | 5 GHz (or 6 GHz), least busy channel, 40 MHz or 20 MHz width |
| Detached house | 5 GHz at 80 MHz near the router, 2.4 GHz for distant rooms |
| Distant room, smart devices | 2.4 GHz, channel 1, 6 or 11, 20 MHz width |
| Video calls or gaming in the same room as the router | 5 GHz, channels 36 to 48, or 6 GHz |
| Microwave oven, many Bluetooth devices | 5 GHz |

The [user guide](docs/user-guide.html) explains the method step by step: look around, choose the band, choose the channel, then check by comparing two tests.

### Keep a test and compare

**Save** keeps a test in a `.pwtest` file. The folder, to the right of **+**, opens it again later or on another computer, with its grid, path and events. It is a read-only snapshot.

<img src="docs/images/en/saved-test.png" alt="Tab bar: the folder opens a saved test, shown as read-only" width="100%">

Changed the Wi-Fi channel, a cable or the router? The two columns, to the right of the folder, compare two saved tests, a **reference** and a **compared** test:

- a conclusion in one sentence, with the measurements that changed;
- both latency curves on the same chart, with losses below;
- a zoom: drag the mouse over the curves, and all the figures follow the chosen period;
- the place where it changes: router, provider, Internet or destination;
- both paths side by side, with devices replaced, gone or added.

<img src="docs/images/en/comparison.png" alt="Comparison of two tests: conclusion, overlaid latency curves, the place where it changes and paths side by side" width="100%">

### And also

- **Home page**: connection status (router and Internet), recent tests to run again, network devices to test in one click. Printers, TVs, speakers or NAS that announce themselves on the network are recognized, with their name, without scanning addresses. A device seen before that has gone quiet stays listed in gray, with the time elapsed.
- **Excel or CSV export**, even during a test: summary, colored grid, path, events and raw data.
- **Long tests**: the tool can run for hours to catch an intermittent outage.

<sub>The images are illustrations taken from the user guide. Their data is fictitious.</sub>

## Quick start

1. Get `PacketWatch-<version>-win-x64.exe` from the [releases](https://github.com/Abriel-FR/PacketWatch/releases), or [build it](#building). There is nothing to install and no admin rights are needed.
2. Run it. The **home page** tells you whether the connection is fine and lists what you can test.
3. Click **Test** next to a target, or **+** then **New test**, and type a destination (`8.8.8.8`, `192.168.1.1`, a host name).
4. Watch the grid fill up, then click **Export data** if you need a report.

> [!TIP]
> Test your router first. If it replies badly, the problem is on your side (Wi-Fi, cable, card). If it replies well but `8.8.8.8` does not, look at the Internet access.

> [!NOTE]
> The executable is not signed yet: Windows SmartScreen may show a warning at first launch, as for any little-known program. Check the SHA-256 checksum of the file, then click “More info” and “Run anyway”. See [Code signing policy](#code-signing-policy).

The user guide describes every screen. The **?** button of the application opens it in your browser, in English or French depending on the chosen language, even offline. It is also in the repository: [English](docs/user-guide.html), [français](docs/guide-utilisateur.html). GitHub does not display HTML pages: download the file, then open it in a browser.

## Compatibility

| System | Status |
| --- | --- |
| Windows 11 | tested, on a desktop PC, over Ethernet and with a 2.4 / 5 GHz Wi-Fi USB adapter |
| Windows 10, Windows Server 2016 and later | planned, not tested yet |
| Linux x64 | reduced mode, without Wi-Fi or choice of network card; tested in a virtual environment only |

6 GHz Wi-Fi and VPNs have only been checked by automated tests, not in real conditions yet. Your feedback is welcome in the [issues](https://github.com/Abriel-FR/PacketWatch/issues).

## Command line

```powershell
PacketWatch.exe 8.8.8.8 --interval 100 --interface "Wi-Fi 2"
```

| Option | Purpose |
| --- | --- |
| `destination` | IPv4, IPv6 or name: the test starts immediately |
| `--interval 100\|200\|500\|1000` | interval between two pings, in ms (200 by default) |
| `--timeout <ms>` | maximum wait for a reply, from 1 to 60000 (1000 by default) |
| `-4` / `-6` | forces IPv4 or IPv6 |
| `--interface <name\|index>` | forces the network card (Windows) |
| `--no-path` | disables the network path |
| `--no-host` | disables computer monitoring |

## Building

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/Abriel-FR/PacketWatch.git
cd PacketWatch
dotnet test PacketWatch.sln
dotnet run --project src/PacketWatch.App
```

The release executables are built by GitHub Actions: publishing a `vX.Y.Z` release automatically attaches the Windows and Linux versions, with their SHA-256 checksums. Every push to `main` also produces a test `PacketWatch.exe`, which can be downloaded from the [Actions](https://github.com/Abriel-FR/PacketWatch/actions) tab.

To produce the standalone executable on your machine, in `publish\<version>\win-x64`:

```powershell
powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

Add `-Runtime linux-x64` for Linux.

| Folder | Contents |
| --- | --- |
| `src/PacketWatch.Core` | measurements, network path, Wi-Fi, statistics, exports |
| `src/PacketWatch.App` | [Avalonia](https://avaloniaui.net) interface |
| `tests/PacketWatch.Core.Tests` | xUnit tests |
| `tools` | verification tools and data generators |

The code comments are in French.

## Code signing policy

Free signing by [SignPath Foundation](https://signpath.org/) is considered for later, once the project is better known. In the meantime, check your download with the `SHA256SUMS.txt` file attached to each release:

```powershell
Get-FileHash .\PacketWatch-<version>-win-x64.exe -Algorithm SHA256
```

Antivirus scan of `PacketWatch.exe` 2.0.0: [no detection by 68 antivirus engines, on VirusTotal](https://www.virustotal.com/gui/file/e944a3945270ba7dc903c1dd2e797f5a1fb46d2ab64192be095b27bb2a465b96) (2026-12-23). It only applies to this file, not to other versions.

The signing rules, the roles and the privacy policy are described in [CODE_SIGNING.md](CODE_SIGNING.md).

## Personal data

Saved tests (`.pwtest`), exports, the log (`%TEMP%\PacketWatch`) and the captures made by the programs in `tools` may contain IP and MAC addresses, Wi-Fi network names and the computer name. Read them before attaching them to a public issue.

Display settings (language, interval, export format, window and panel size) are kept in `%APPDATA%\PacketWatch\settings.json`, or `~/.config/PacketWatch` on Linux. This file contains no address and no network name. Delete it to go back to the initial values. The last ten tests (destination, date, duration, loss) are in `recent-tests.json`, next to it: this file never leaves the computer, and “Clear the list” on the home page deletes it. Devices seen before (IP and MAC addresses, name, date) are in `known-devices.json`, also on the computer only: they are forgotten after 7 days, or with “Forget them” on the home page.

## License

PacketWatch is distributed under the [GPL-3.0](LICENSE) license. The vendor database is generated from the public IEEE registry.
