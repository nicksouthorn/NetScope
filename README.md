# NetScope

A Windows (WPF) IP and network scanner: find hosts, identify services, record notes and compare
scans over time.

- [What it does](#what-it-does)
- [Installation](#installation)
- [Using NetScope](#using-netscope)
- [What a scan sends](#what-a-scan-sends)
- [Limitations and troubleshooting](#limitations-and-troubleshooting)
- [Developer guide](#developer-guide)

> **Only scan networks you own or have permission to scan.** Port scanning can trigger security
> alerts and may breach your organisation's policy.

## What it does

- Scans single addresses, ranges, subnets (CIDR or netmask) and wildcards.
- Scan depths from a simple ping to ports 1-1024, or a search for particular services.
- Shows IP address, host name, MAC address, manufacturer, ping time and open services.
- Free-text notes that stay with a device while its IP **and** MAC address are unchanged.
- Assign one or more named groups to selected devices and filter the results by group.
- Filters by ping reply, host state, service status and free text.
- Saves scans under unique names; exports text, CSV or JSON.
- Compares two scans (or any two text files) in a git-style diff.
- Right-click actions: SSH, web, Remote Desktop, SMB and NFS shares, ping, trace route, rescan.
- Light, dark and follow-Windows themes.

<img width="3838" height="2076" alt="image" src="https://github.com/user-attachments/assets/be47bbb5-e4ae-4964-9fea-24a34821c77d" />


## Installation

**Requirements:** 64-bit Windows 10 or 11. .NET does not need to be installed.

Both forms are produced by [`build.ps1`](#building).

The application icon is embedded in the executable and appears in Explorer and shortcuts.
To use the repository's social preview on GitHub, upload
`src\NetScope\Assets\GitHub-social-preview.png` in the repository's **Settings > General >
Social preview**. This changes link previews, not the repository owner's avatar.

### Portable (no installation)

Copy `dist\portable\NetScope.exe` anywhere and run it. The first start takes a little longer while
it unpacks itself into your temporary folder.

The portable program writes settings and notes to `%APPDATA%\NetScope`, the same place as the
installed one. To keep them elsewhere, for example on a memory stick, set the `NETSCOPE_DATA`
environment variable before starting it:

```bat
set NETSCOPE_DATA=%~dp0data
start "" "%~dp0NetScope.exe"
```

### Installer

1. Unzip `NetScope-Setup-<version>.zip`.
2. Double-click `Install.cmd`.

This installs for the current user into `%LOCALAPPDATA%\Programs\NetScope` (no administrator rights
needed), adds a Start menu shortcut and lists NetScope under **Settings > Apps > Installed apps**.

Options, from PowerShell or a command prompt:

| Command | Effect |
| --- | --- |
| `.\Install.cmd -DesktopShortcut` | Also add a desktop shortcut |
| `.\Install.cmd -AllUsers` | Install into Program Files (run as administrator) |
| `.\Install.cmd -InstallDir D:\Tools\NetScope` | Choose the folder (must be empty or an existing install) |

To **upgrade**, run the newer installer. To **uninstall**, use Installed apps, or run
`Uninstall.ps1` in the install folder. Settings and notes are kept unless you run
`Uninstall.ps1 -RemoveData`. Saved scans are never deleted.

The programs and scripts are not code-signed, so Windows SmartScreen may warn about them
(**More info > Run anyway**). A Group Policy that blocks PowerShell scripts also blocks the
installer; use the portable program in that case.

## Using NetScope

### Targets

Enter one or more targets, separated by commas or spaces, then press **Scan** (F5 or Enter).

| Form | Example | Scans |
| --- | --- | --- |
| Single address | `192.168.1.10` | that address |
| Range | `192.168.1.10-40` or `192.168.1.10-192.168.2.20` | every address between |
| CIDR | `192.168.1.0/24` | usable hosts (network and broadcast excluded) |
| Netmask | `192.168.1.0/255.255.255.0` | as above |
| Wildcard | `192.168.1.*` | `192.168.1.1` to `192.168.1.255` |
| Octet ranges | `10.0.1-3.*` | the same hosts in three subnets |
| Host name | `server01` | its IPv4 address |

IPv4 only, up to 65,536 addresses per scan.

### Scan depth

| Choice | What is checked |
| --- | --- |
| Ping only | ICMP echo, MAC address, host name |
| Quick | Ping and common TCP ports (21, 22, 23, 25, 53, 80, 110, 139, 143, 443, 445, 3389, 8080) |
| Standard | A wider list of service ports, plus DNS, DHCP and NTP over UDP |
| Deep | TCP 1-1024 and the Standard list, plus the UDP checks |
| Custom ports | The TCP ports you list, for example `22,80,8000-8100` |
| Find services by type | Only the services you tick |

**Find services by type** covers HTTP(S), API, SSH, print (LPD, IPP, JetDirect), DNS, DHCP, NTP,
SMB, NFS, FTP, Telnet, SMTP, POP3, IMAP, Remote Desktop, VNC, LDAP and database servers. It reports
a service only when it is confirmed. For some (print, SMB, NFS, Telnet, RDP, LDAP, database) the
confirmation is that the service's usual port accepts a connection.

An **API server** is recognised by an OpenAPI/Swagger document, a Redfish or GraphQL endpoint, a
Bearer-token challenge or a JSON response. APIs on unusual paths or ports may be missed.

A host counts as **up** if it answers a ping, is found by ARP or has a service that answers, so
devices that block ping are still listed.

### Results, filters and notes

The list shows hosts that are up. Use **Show**, **Ping**, **Service**, **Group** and **Search** to change what is
listed; for example choose *SSH server* and *Open* to list only SSH servers.

Select a host to see each service and to type **Notes**. Notes are saved automatically and reappear
in later scans when both the IP and MAC address match. If a device has no discoverable MAC address
(for example across a router), its note is matched on the IP address with a blank MAC.

To group devices, select rows using Ctrl or Shift, right-click a selected row, and choose
**Add to group**. Enter a group name or choose an existing one. An address can belong to multiple
groups; **Remove from group** removes just the selected group. The **Groups** column shows each
address's memberships, and the **Group** filter selects one group or ungrouped addresses. Group
names are case-insensitive.

Groups are saved automatically in `%APPDATA%\NetScope\groups.json` (or `NETSCOPE_DATA`) and
reappear when both IP and MAC match, just like notes. An unknown MAC is matched as blank. Groups
are also included in saved scans and text, CSV and JSON exports. When opening a saved scan, a
locally remembered assignment for the same IP and MAC takes precedence; otherwise, the saved
groups are remembered for future scans.

Deep scanning a host updates its existing row and details; it does not open a separate results
window. Only responding services are shown. If none are found, the details panel says so and the
status bar reports zero; a firewall or an unresponsive service can also prevent detection.

### Saving, opening and exporting

- **File > Save** (Ctrl+S) writes a `.nsscan` file. New files go to `Documents\NetScope Scans` with a
  name made of the date, time, targets and a random part, such as
  `scan_20261229-101500_192.168.1.0_24_4f2a9c.nsscan`. All scanned addresses are saved.
- **File > Export shown results** (Ctrl+E) writes text, CSV or JSON containing the rows currently
  shown. A JSON export can be opened and compared like a saved scan.
- A file can also be opened by passing it to the program: `NetScope.exe scan.nsscan`.

### Comparing scans

**Tools > Compare scans** (Ctrl+D). Choose an old and a new file, or **Current results**. Added lines
are green (`+`), removed lines red (`-`). Hosts that are down count as absent and ping times are
ignored, so only real changes appear. **Save diff** writes the comparison to a file. Other text files
are compared line by line.

Compare scans made with the same targets and depth, otherwise the differences in what was checked
appear as changes.

### Right-click menu

| Entry | Opens |
| --- | --- |
| Add to group / Remove from group | Change group membership for the selected addresses |
| Open SSH session | OpenSSH, PuTTY or your own client (see Settings) |
| Open in web browser / Remote Desktop | Default browser / `mstsc` |
| Browse SMB shares, Open a named SMB share | `\\address` or `\\address\share` in Explorer |
| Open NFS export | `\\address\export` in Explorer |
| Ping continuously, Trace route | A command window |
| Deep scan this host | Rescans just that row |
| Copy IP address / MAC address / host name | Clipboard |

### Settings

**Tools > Settings**: theme (also on the View menu), SSH client, program path, user name and port,
and scan timeout and concurrency. A custom SSH client takes arguments with `{user}`, `{host}` and
`{port}` placeholders. OpenSSH and PuTTY are found on `PATH` if no path is given.

On slow or distant networks increase the timeout; if hosts are missed, lower the concurrency.

## What a scan sends

NetScope never logs on and never changes a scanned device, but it is **not passive in the
packet-sniffing sense**: it actively sends read-only queries, which devices and security tools can
see and log.

| Check | Traffic |
| --- | --- |
| Ping, MAC | ICMP echo; ARP request |
| TCP services | A connection; a greeting is read where the service sends one |
| HTTP(S) and API | `GET` requests only, without credentials or redirects (certificates are not validated) |
| DNS, NTP | A standard query |
| DHCP | A DHCPINFORM, which requests no lease |
| Host names | Reverse DNS, mDNS and NetBIOS name queries |
| Print ports | Connect and close; nothing is ever written, so nothing is printed |

SNMP is not used, because it needs a community string (a credential).

## Limitations and troubleshooting

| Symptom | Reason |
| --- | --- |
| No MAC address or manufacturer | ARP only reaches the local subnet; elsewhere only NetBIOS (Windows/Samba hosts) reports it |
| Manufacturer is blank | The address is not registered with the IEEE, for example a randomised (private) MAC |
| No host name | The device has no reverse DNS record and does not answer mDNS or NetBIOS |
| DHCP server not found | Another program may hold UDP port 68, a firewall may block the reply, or the server ignores DHCPINFORM |
| NFS export does not open | Enable the Windows feature **Client for NFS** (not in Home editions) |
| SSH does not start | Install the Windows **OpenSSH Client** feature or set the program path in Settings |
| Web server shown where you expect none | A local proxy or security product may answer on that port |

## Developer guide

### Layout

| Path | Contents |
| --- | --- |
| `src\NetScope.Core` | Scanning, probes, storage, export and diff. No user interface. |
| `src\NetScope` | The WPF application |
| `src\NetScope\Actions` | Right-click and Tools menu entries |
| `src\NetScope\Themes` | Light and dark colour dictionaries |
| `tests\NetScope.Tests` | xUnit tests |
| `installer`, `build.ps1` | Packaging |
| `tools` | Manufacturer database update |

### Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run --project src\NetScope      # run from source
dotnet test NetScope.slnx              # run the tests
.\build.ps1                            # test, then build the portable exe and installer under dist\
.\build.ps1 -Runtime win-arm64         # ARM64 build
```

If PowerShell refuses to run the script:
`powershell -ExecutionPolicy Bypass -File .\build.ps1`. The version number is in
`Directory.Build.props`.

### Tests

The tests cover target parsing, port lists, the scan engine and probes (against temporary servers on
the loopback address), storage and notes, filtering, export, diff and command construction. They need
no network. Add tests beside the existing ones in `tests\NetScope.Tests`.

GitHub Actions runs the solution's tests on Windows in both Debug and Release for pushes and pull
requests. The **.NET Desktop CI** workflow can also be started manually from the Actions tab; its
test result files are retained for seven days. It does not sign or package the application.

### Adding a menu entry

Add a class with a public parameterless constructor that implements `IHostAction` (right-click) or
`IToolAction` (Tools menu), then build. It is discovered automatically.

```csharp
public sealed class NslookupAction : IHostAction
{
    public string Header => "Look up in DNS";
    public int Group => 3;   // 1 sessions, 2 shares, 3 diagnostics, 4 clipboard
    public int Order => 10;

    public void Execute(HostResult host, IActionContext context)
    {
        Commands.CheckAddress(host.Address);   // validate before passing to a program
        Launcher.Start("cmd.exe", "/k", "nslookup", host.Address);
    }
}
```

`IActionContext` provides the settings, the current results, a text prompt, the status bar and
rescanning.

### Adding a service

Add a line to `ServiceCatalog.Services` in
`src\NetScope.Core\Scanning\ServiceCatalog.cs`. `ConnectProbe` and `BannerProbe` cover most cases;
otherwise implement `IServiceProbe`. It then appears in the service search and filters. A TCP port
also has to be in `StandardPorts` or `QuickPorts` to be included in depth scans.

Probes must stay read-only: no log-ons and nothing that could create, change or print anything.

### Updating the manufacturer database

```powershell
.\tools\Update-OuiDatabase.ps1
```

This downloads the public IEEE registries and rewrites `src\NetScope.Core\Data\oui.tsv.gz`.
