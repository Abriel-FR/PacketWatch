# Code signing policy

**Status: application to SignPath Foundation planned for later, once the project is better known. PacketWatch releases are not signed yet.**

Once the application is accepted: free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What gets signed

Only the Windows executable `PacketWatch-<version>-win-x64.exe` attached to a [GitHub release](https://github.com/Abriel-FR/PacketWatch/releases).

- It is built from this repository by [GitHub Actions](.github/workflows/release.yml), never on a personal computer.
- The release tag must match the version of the project, and all tests must pass before the files are attached.
- Every release includes `SHA256SUMS.txt`, so that a download can be checked.

## Team roles

| Role | Member |
| --- | --- |
| Author (committer) | [Abriel-FR](https://github.com/Abriel-FR) |
| Reviewer | [Abriel-FR](https://github.com/Abriel-FR) |
| Approver of signing requests | [Abriel-FR](https://github.com/Abriel-FR) |

Changes go through a pull request whose build and tests must pass before it is merged. Each signing request is approved manually.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

PacketWatch has no telemetry, no account and no automatic update. Its network traffic is limited to what a diagnosis needs:

- pings to the destination entered by the user, to the devices on the path to it and, when that destination is on the Internet, to a public reference (`1.1.1.1`, or `2606:4700:4700::1111` in IPv6);
- when the user tests a service: a DNS lookup of its name, a connection to its port, one more connection attempt per device on the path when that port is blocked and, for a website, one HTTPS request to its home page (Windows may also fetch a missing certificate from the authority that issued it);
- reverse DNS lookups, sent to the DNS server configured on the computer, to show the names of the devices found;
- when the **Nearby networks** tab opens (also at launch) or is refreshed: an mDNS and UPnP question to the local network, asking devices to introduce themselves, then a read of the description page published by each device that answers over UPnP. No address is scanned and nothing leaves the local network.

Saved tests, reports and logs stay on the computer. They can contain IP and MAC addresses, Wi-Fi network names and the computer name: read them before sharing them.

## Reporting a problem

Open an [issue](https://github.com/Abriel-FR/PacketWatch/issues) if a file presented as PacketWatch looks suspicious.
