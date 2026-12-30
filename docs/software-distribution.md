# Software distribution

ODM keeps a *desired state* (assignments) and an *actual state* (installations per device and package) and reconciles them
every minute (`Software:ReconcileSeconds`) and immediately after changes. New group members, new package versions and
auto-updating repository packages are picked up automatically. Installation is an agent job (silent, as SYSTEM/root).

## PSADT packages

1. **Software** → create a package → upload a ZIP with the PSADT package as a new version. The ZIP must contain
   `Invoke-AppDeployToolkit.ps1` (PSADT v4) or `Deploy-Application.ps1` (v3) in its root or one level below.
   The agent runs it with `-DeploymentType Install -DeployMode Silent` (`Uninstall` for removal).
2. Assign the package to a group or a device. *Latest* distributes new versions automatically,
   *Pinned* only the chosen version.
3. Status per device is shown under *Installations*. Failed installations are retried up to 3 times (every 15 minutes),
   then *Retry* restarts them.

**New version from an existing one:** *Download* next to a version (operators and administrators) saves its ZIP
(`<package>-<version>.zip`). Adjust it, upload it as a new version, test it with a pinned assignment to a test device or
group, then roll it out (e.g. switch the assignment to *Latest* or use rollout stages). The browser requests a signed link
that is valid for one version and 60 seconds and then downloads the file directly, so even large packages are not held
in memory. Each download link is recorded in the audit log.

Notes:

- The agent downloads the package through the ODM server (not directly from S3); the server checks that the device has a
  job for exactly that version. The agent verifies the SHA-256 checksum before unpacking.
- Packages are unpacked in a protected working directory (not `%TEMP%`) because they run as SYSTEM.
- When a package is assigned to a device several times, the most specific source wins: device before group.
- PSADT packages have a **platform** (Windows or Linux, chosen when the package is created and not changeable afterwards).
  Windows packages run with Windows PowerShell 5.1 on Windows devices. Exit codes 0, 1641 and 3010 count as success.
- **PSADT on Linux** uses [PSAppDeployToolkit-Linux](https://github.com/tschlaeppi/PSAppDeployToolkit-Linux): upload a ZIP that is
  a deployment package of that project (it contains `Invoke-AppDeployToolkit.ps1` and the module, e.g. the `Template/` folder with
  your install logic). The device needs PowerShell 7.4 or newer (`pwsh`, in `/usr/bin`, `/usr/local/bin`, `/opt/microsoft/powershell/7` or
  `/snap/bin`); the agent runs the script as root with `-DeploymentType Install|Uninstall -DeployMode Silent`. Linux passes only the low 8 bits
  of an exit code, so 3010 and 1641 (restart) arrive as 194 and 105; the agent treats 0, 105 and 194 as success.
- Maximum package size: `Software:MaxPackageMegabytes` (default 4096). Behind a reverse proxy its upload limit must match.

## Package dependencies

A package can **require** other packages (package page, setting *Requires*).

- Whatever a package requires is assigned to the same devices automatically, directly and indirectly, and is installed first. The package
  itself starts only when everything it requires is installed. While it waits, the device page shows *Waiting for: ...*; if a required
  package fails, the dependent package stays waiting.
- An explicit assignment of the required package stays as it is. A required package is installed even if an *uninstall* was assigned for it.
- Required packages that do not apply to a device (other platform or distribution) or have no version are skipped and do not block.
  The device page (tab *Software*) shows a note with the reason at the package that requires them.
- The device page lists automatically added packages like assigned ones, with *Needed by ...* below the name.
- Cycles are rejected; at most 20 direct dependencies per package and 10 levels of nesting. A required package counts as fulfilled with any
  installed version. Uninstalling a package never removes what it required. Deleting a package removes it from the *Requires* lists.

### Package managers are not installed by ODM

ODM never installs **Chocolatey, Flatpak or Snap** itself (nor winget, apt or dnf). They must be present on the device; otherwise the
installation fails with a clear message (e.g. "Chocolatey is not installed on this device."). The package form shows a note about this.

If you want ODM to roll out such a manager, make it a package of its own and let the packages that need it **require** that package.
Example: a PSADT or Winget package "Chocolatey" installs the manager, and every Chocolatey package requires it. Likewise a Chocolatey package
can require a Winget package that installs Chocolatey.

## Repository packages

Winget, Chocolatey, APT, RPM, Flatpak and Snap. ODM stores only the configuration; the device's package manager does the work.

- **Fixed or automatic version:** with a version entered exactly that version is installed. With the field empty the package
  manager installs the latest version and ODM has it refreshed every `Software:RepoRefreshHours` (default 24, 0 = never).
  Changing the settings creates a new *revision*; all assigned devices are reconciled to it. Revisions are internal: the
  package page lists them as settings history, everywhere else ODM shows the pinned version or *latest*.
- **Pinned APT/RPM packages are locked:** otherwise the OS updates (`apt-get upgrade`, `dnf upgrade`) would upgrade them like any
  other package. The agent (0.11.0 or later) runs `apt-mark hold` after installing a pinned version (RPM: `dnf`/`yum versionlock add`
  if the versionlock command is available, otherwise the job output warns). Before every ODM run on the package (new version,
  switch to *latest*, uninstall) the lock is released. Locked packages get **no security updates** either. Pinned APT/RPM packages
  are also run again every `Software:RepoRefreshHours`: a package moved in the meantime (e.g. a manual upgrade) is brought back to
  the pinned version and locked again; this also locks pins made before agent 0.11.0.
- **Installed version:** after a successful installation the agent (0.9.2 or later) asks the package manager which version is
  installed (`dpkg-query`, `rpm -q`, `snap list`, `flatpak info`, `winget list`, Chocolatey's `.nuspec`) and ODM shows it as
  the installed version. If it cannot be determined, the target (pinned version or *latest*) is shown.
- **Always unattended:** Winget `--silent --disable-interactivity`, Chocolatey `-y`, APT/DNF `-y`, Flatpak `--noninteractive`.
- **Per manager:** Winget (scope `machine`/`user`, source), Chocolatey (source), Flatpak (scope, remote; *version* = commit ID),
  Snap (channel, classic; *version* = revision), APT and RPM (name, version).
- **Matching devices:** Winget/Chocolatey and PSADT packages of platform Windows only on Windows, the rest (incl. PSADT packages of platform Linux) only on Linux. APT packages go to DEB based, RPM
  packages to RPM based devices (detected by OS name; unknown distributions are allowed and the agent reports a clear error if the
  package manager is missing).
- **Additional arguments** are appended to the command (split like a shell would, but without a shell). For PSADT they are passed to the script,
  which must declare the parameters. They apply to installation only, not to uninstallation.
- **Environment variables (APT, RPM)**, one `NAME=value` per line (at most 20), are set for installation, update and
  uninstallation (APT also for `apt-get update`, RPM for the dnf/yum call), e.g. `HTTP_PROXY` or a variable a package's
  maintainer scripts (RPM scriptlets) read. `{{secret:NAME}}` works in values.
  `DEBIAN_FRONTEND`, `NEEDRESTART_MODE` and `LC_ALL` are set by the agent and cannot be overridden (they keep runs unattended and
  the output readable for ODM); `PATH` and `LD_*` are not allowed. Requires agent 0.9.0 (APT) or 0.12.0 (RPM): older agents
  ignore the variables.
  Answers to package questions (debconf, e.g. Postfix) are not environment variables; use a Linux PSADT package with
  `debconf-set-selections` for those.

**Scope = user (Winget, Flatpak)** installs for the signed-in user, not for the agent's account:

- Windows: the agent starts winget in the session of the user signed in at the console (the user's own App Installer, no elevation).
- Linux: the agent runs Flatpak as the user of the first graphical or console session (`runuser`, `--user` installation).
- Nobody signed in (or only remote sessions): the job fails with a clear message and is retried by the reconciler; it succeeds
  once someone is signed in. With several users on one device only the active console user is served.
- Programs installed for a single user do not appear in the inventory (machine-wide programs only).

Known limits:

- Winget belongs to the App Installer (MSIX) and is not available to the SYSTEM account everywhere; the agent searches `WindowsApps`.
- Winget runs as SYSTEM outside an app context. The agent puts the App Installer and VCLibs package folders in front of `PATH`,
  otherwise winget can fail to start with `0xC0000135` (-1073741515, DLL not found). If it still does, the Visual C++ runtime is
  missing: install the *Microsoft Visual C++ 2015-2022 Redistributable (x64)* and make it a dependency of the Winget packages.
- Some Winget packages forbid upgrades through Winget (exit code `0x8A150114`, e.g. `Chocolatey.Chocolatey`, which updates itself).
  Without a pinned version ODM counts that as installed; with a pinned version it stays a failure. To keep Chocolatey current,
  add a Chocolatey package `chocolatey` that depends on the Winget package.
- A fixed version **older** than the installed one is only applied by Chocolatey and APT (downgrade allowed). For Winget, Snap and
  Flatpak uninstall first.

## Script packages

For small jobs without files: set up an APT repository, enable a Windows feature, write a setting. Kind *Script*, platform
**Linux** (bash) or **Windows** (Windows PowerShell 5.1), fixed after creation. All three scripts are **required**:

| Script | Purpose |
| --- | --- |
| Install | Brings the device into the desired state. |
| Uninstall | Removes it again (assignment action *Uninstall*). |
| Detection | Exit code `0` = installed, anything else = not installed. If its last output line is a version (`4.9.2`, `1.2.3-1ubuntu1`), ODM shows it as installed version. |

The detection script frames every run, so a script package describes a state, not a one-off command:

- **Install:** detection → install script only if not installed → detection must now report *installed*, otherwise the job fails.
- **Uninstall:** detection → uninstall script only if installed → detection must now report *not installed*.
- **Regularly** (`ODM_REPO_REFRESH_HOURS`, default 24 h) every installed script package runs again: if the detection still finds the
  software nothing happens; if someone removed it, the install script runs again.

How the scripts run:

- **Linux:** `bash` as root, prefixed with `set -euo pipefail` (stops at the first failing command, unset variable or failing pipe),
  `DEBIAN_FRONTEND=noninteractive`, `NEEDRESTART_MODE=a`. Exit code `0` = success.
- **Windows:** `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File` as SYSTEM, prefixed with
  `$ErrorActionPreference = 'Stop'`. Cmdlet errors stop the script (exit code 1); **exit codes of programs** (`msiexec`, `setup.exe`)
  do not: check `$LASTEXITCODE` and pass it on with `exit $LASTEXITCODE`. A script that does not call `exit` ends with 0. Exit codes
  `0`, `1641` and `3010` count as success. The detection script must end with `exit 0` / `exit 1`.
- Timeout 60 minutes per install/uninstall script, 5 minutes per detection. At most 32,000 characters per script; files belong in a
  PSADT package.
- Secrets: `{{secret:NAME}}` anywhere in a script; the values are inserted on the device right before the run, the script files are
  deleted afterwards and the values are masked in the output. Quote them (`'{{secret:NAME}}'`).
- Scripts must be safe to run more than once (retries, regular re-runs): `apt-get install` is, `echo … >> file` is not
  (use `> file` or check first).
- Changing a script creates a new revision; assignments pick it up like any other change. Needs agent 0.10.0 or later.

Example (Linux, a third-party APT repository; the software itself is an APT package that depends on this script package, so ODM
reports its real version and updates it through APT):

```bash
# Install
curl -fsSL https://packages.wazuh.com/key/GPG-KEY-WAZUH | gpg --dearmor --yes -o /usr/share/keyrings/wazuh.gpg
echo "deb [signed-by=/usr/share/keyrings/wazuh.gpg] https://packages.wazuh.com/4.x/apt/ stable main" > /etc/apt/sources.list.d/wazuh.list
apt-get update

# Detection
test -f /etc/apt/sources.list.d/wazuh.list && test -f /usr/share/keyrings/wazuh.gpg

# Uninstall
rm -f /etc/apt/sources.list.d/wazuh.list /usr/share/keyrings/wazuh.gpg
apt-get update
```

Example (Windows):

```powershell
# Install
Enable-WindowsOptionalFeature -Online -FeatureName TelnetClient -NoRestart | Out-Null

# Detection
if ((Get-WindowsOptionalFeature -Online -FeatureName TelnetClient).State -eq 'Enabled') { exit 0 }
exit 1

# Uninstall
Disable-WindowsOptionalFeature -Online -FeatureName TelnetClient -NoRestart | Out-Null
```

## Secrets

**Software → Secrets** (create and change: administrators only). In arguments (and APT/RPM environment variables) write `{{secret:NAME}}`. The value is stored
encrypted (AES-256-GCM), never shown and not shipped with the job: the agent fetches it at execution time, only for secrets
the running job uses, and removes secret values from the output before reporting.

Limits: in **arguments** the value is on the installer's command line while it runs. On Windows only administrators can read
other users' command lines; on **Linux every local user can** (`ps`, `/proc/<pid>/cmdline`), so the form warns. On Linux prefer
APT/RPM environment variables (readable by root only) or a script package (the script file is readable by root only). Anyone who
may edit packages can pass a secret to arbitrary arguments or scripts: treat secrets as credentials that operators may *use*,
not *read*.

## Software profiles

A profile is an ordered list of packages (PSADT and repository packages mixed).

- Assign a profile to a device or group. On each device a package starts only when all packages before it are installed.
  If a package fails for good (3 attempts), the following ones wait until *Retry* succeeds.
- Packages that do not fit a device (e.g. Winget on Linux) are skipped and do not block the order.
- When the same package comes from several sources, the more specific wins: device before group; for the same
  target a single package assignment before a profile.
- Profile items of PSADT packages may pin a version.
- The device page shows every profile that applies to the device (directly or via a group) below the software table, with the
  state of each package: the installation status, or *Scheduled* (rollout stage not reached yet), *Not applicable* (other platform or
  distribution) or *No version available*.

## Rollouts in stages

Package and profile assignments can be rolled out in stages; the time of the assignment is the start.

- *By percentage*, e.g. 20 % after 5 days, 40 % after 10, 100 % after 15. Which devices belong to which stage is fixed per
  assignment and device (stable hash), so the selection only grows. The last stage must be 100 %. Before the first stage no device gets the package.
- *By subgroups*: each chosen group is released after its delay. Target devices in none of the subgroups follow after the last stage.
- Stages apply to **new** installations only. Devices that already have the package keep being updated, and new package versions
  are not staged again.
- The state is visible per assignment ("stage 2/3 · 40 % released"). To change a plan, recreate the assignment (the API can also replace it with `PUT`).

## Uninstalling

An assignment has an *action*: **Install** or **Uninstall**. With *Uninstall* ODM removes the package from the target devices
**where ODM installed it**:

- PSADT: the package ZIP of the installed version runs with `-DeploymentType Uninstall`.
- Repository packages: Winget `uninstall`, Chocolatey `uninstall`, `apt-get remove`, `dnf|yum remove`, `flatpak uninstall`,
  `snap remove`.
- Failed removals are retried up to 3 times. After success the installation entry disappears.
- Switching the assignment back to *Install* cancels a pending removal and installs again.
- If a device has both an install and an uninstall source with the same specificity, install wins.
- Uninstall applies to individual package assignments, not to profiles. Deleting an assignment or a package does **not**
  uninstall anything.

## Package names and messages

Packages can be renamed on the package page (names stay unique). The full result message of an installation (up to
64 000 characters, the end of the log) is available via *Show* on the device and package pages.
