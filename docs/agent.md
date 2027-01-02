# Agent

The agent is a self-contained .NET worker service for Windows (x64, ARM64) and Linux (x64, ARM64; DEB and RPM based).
It registers once with a registration token (single-use by default, optionally reusable), then polls the server (heartbeat), runs jobs and reports results. The server never
connects to the agent.

## Installation

ODM serves prebuilt agent packages and install scripts itself, so clients need no internet access. In **Enrollment**
create a token; the page then shows the ready-to-copy command:

```powershell
# Windows (PowerShell as administrator)
& ([scriptblock]::Create((irm 'https://odm.example.org/api/agent/install.ps1'))) -Token '<token>'
```

```bash
# Linux (root)
curl -fsSL 'https://odm.example.org/api/agent/install.sh' | sudo sh -s -- --token '<token>'
```

The scripts detect the architecture, verify the SHA-256 checksum of the download, install the agent
(`C:\Program Files\OpenDeviceManager` or `/opt/odm-agent`), set up a service (restart on failure) and start it.
Running a script again updates the agent to the server's version; the registration is kept (no token needed then).
The token is only briefly stored in `agent.json` in the protected state directory and removed by the agent after registration.

### Automated provisioning (reusable token)

For VMs that are set up by a script or image, create a token with several **uses** (up to 1000) and a longer validity (up to 1 year)
and pass it to the install command in your provisioning (cloud-init, Ansible, a first-boot script). Each VM registers itself and
appears in the device list; there is no approval step. The token is counted per registration and stops working when it is used
up, expired or deleted. Recommendations: as few uses and as short a validity as the lab needs, one token per environment,
delete it afterwards, and use HTTPS only. A leaked reusable token lets anyone who can reach the server register devices until then.
The same install command works for every VM.

### Automated provisioning with an API key (one-time token per host)

Instead of a reusable token, automation can fetch a fresh one-time token for every host. An admin creates an **API key** under
*Enrollment → API keys for automation* and chooses its permissions: **Register agents** (`POST /api/agents/tokens`, only
one-time tokens valid for at most 24 hours) and/or **Delete devices** (see below). A key can do nothing else. The plaintext key (`odmk_…`) is shown once; ODM stores only its
SHA-256 hash. Name, creator, expiry and last use are listed; deleting the key revokes it immediately.

```yaml
# Ansible: one token per host, created on the control node
- name: ODM registration token
  ansible.builtin.uri:
    url: "{{ odm_url }}/api/agents/tokens"
    method: POST
    headers: { X-Api-Key: "{{ odm_api_key }}" }   # from Ansible Vault
    body_format: json
    body: { label: "ansible {{ inventory_hostname }}", validHours: 1, maxUses: 1 }
    status_code: 201
  register: odm_token
  delegate_to: localhost
  no_log: true
  when: not odm_agent_installed   # e.g. stat of /var/lib/odm-agent/agent-state.json

- name: Install the ODM agent
  ansible.builtin.shell: "curl -fsSL {{ odm_url }}/api/agent/install.sh | sh -s -- --token '{{ odm_token.json.token }}'"
  become: true
  no_log: true
  when: not odm_agent_installed
```

Only register hosts that have no agent yet: a registration with the hostname of an existing device does not take it over but
creates a new device that waits for approval (see *Reinstalling a device* below).

Without HTTPS scripts and agent refuse to connect (testing only: `-AllowInsecureHttp` / `--allow-insecure-http`).
Direct downloads with checksums: `GET /api/agent/packages`, `GET /api/agent/download/{platform}`.

### Uninstalling the agent

**Windows:** *Settings → Apps* or *Programs and Features* (`appwiz.cpl`), entry **Open Device Manager Agent**. It asks for
confirmation and administrator rights. Unattended, e.g. from a script:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramFiles\OpenDeviceManager\uninstall.ps1" -Quiet
```

**Linux:** `sudo /opt/odm-agent/uninstall.sh`

Both remove the service, the program, the registration with its credentials, the settings and the logs; Windows also the
event log source and the entry itself. With `-KeepData` / `--keep-data` the state directory stays, so a later installation
continues with the same registration (no token needed). Software installed through ODM stays. On Linux, versions pinned through ODM stay
locked; the script lists the held APT packages.

The agent (0.14.0 or later) writes the script and the Windows entry itself whenever its service starts, so agents installed
earlier get them with the update. An agent without them is updated first by running the install command again.

The device stays in ODM and goes offline; remove it there with *Delete device*, or click *Allow reinstall* before installing the agent
again under the same name. With another `Agent:StateDirectory` than the default, delete that directory yourself.

### Deleting devices

*Delete device* on the device page (operators) removes the device with everything ODM stores about it: inventory, installation
state, OS update runs and history, alert records and assignments made directly to it. Its agent loses access at once; group
assignments are unaffected. The audit log keeps the deletion. If the machine keeps running, its agent gets 401. To register it
again, create a registration token and run the install command with it (`-Token` / `--token`). The agent (0.11.1 or later)
then discards its old registration and certificate and registers as a new device; deleting `%ProgramData%\OpenDeviceManager`
or `/var/lib/odm-agent` is not necessary. Without a token it logs what to do and keeps trying.

Both conditions must hold, so a configuration error cannot make devices register again:

- The server itself answers 401 with `X-Odm-Agent-Status: unknown`, which it sends only for an agent it no longer knows
  (device deleted, credentials revoked). A 401 for any other reason (reverse proxy, missing client certificate, wrong secret)
  carries no such header: the agent just keeps trying.
- A registration token is configured. The agent removes it after registering and also as soon as a registered agent reaches
  the server, so a token from running the install command again on a working device (e.g. a playbook) does not linger.

Automation deletes devices with an API key that has the permission **Delete devices**, e.g. when a VM is removed:

```sh
curl -fsS -X DELETE -H "X-Api-Key: $ODM_API_KEY" https://odm.example.org/api/devices/by-name/vm-web01   # by host name
curl -fsS -X DELETE -H "X-Api-Key: $ODM_API_KEY" https://odm.example.org/api/devices/<device-id>        # by ID
```

`204` = deleted, `404` = no such device (already gone), `409` = several devices have this name (delete by ID).

```yaml
# Ansible, e.g. in the playbook that destroys the VM
- name: Remove the device from ODM
  ansible.builtin.uri:
    url: "{{ odm_url }}/api/devices/by-name/{{ inventory_hostname }}"
    method: DELETE
    headers: { X-Api-Key: "{{ odm_api_key }}" }
    status_code: [204, 404]
  delegate_to: localhost
  no_log: true
```

### Reinstalling a device, renamed machines

A registration never takes over an existing device by itself, because the token holder would then receive that device's jobs,
packages and secrets. To reinstall the agent on a device (new OS, lost state directory), click **Allow reinstall** on the device
page first: for 24 hours the next registration with that device's name takes the device over with its assignments and history,
once; the previous agent loses access. Without that permission, a registration with an existing name creates a **new device that
waits for approval**: it is in no group or user target and its agent gets no jobs, packages or secrets. Operators either approve
it as a separate device or allow the reinstall on the original device and run the installer again.

When a machine is renamed, the agent reports the new host name, but the device keeps its name until an operator clicks
**Adopt name** on the device page (the list shows "reports as …"). Group rules on the name therefore cannot be triggered by the
device itself.

### Providing the agent packages

- **Docker image:** `docker build` builds the packages (stage `agent`, four platforms) into `/app/agent-packages`.
  Faster without packages: `--build-arg AGENT_RIDS=""`.
- **Without Docker:** `scripts/publish-agent.sh` (or `.ps1`) creates `odm-agent-<version>-<rid>.zip|tar.gz` in `agent-packages/`.
  Alternatively put the packages of a GitHub release (workflow `release-agent.yml`, triggered by tags `v*`) into that directory.
- Settings: `Agents:PackagesPath` and `Agents:PublicBaseUrl`. The highest version per platform is offered, so updating the
  server is enough to roll out new agents.

### Manual installation

```bash
dotnet publish src/Agent/Odm.Agent -c Release -r linux-x64 --self-contained -o /opt/odm-agent
install -d -m 700 /var/lib/odm-agent
printf '{"Agent":{"ServerUrl":"https://odm.example.org","RegistrationToken":"<token>"}}' > /var/lib/odm-agent/agent.json
chmod 600 /var/lib/odm-agent/agent.json
cp deploy/odm-agent.service /etc/systemd/system/ && systemctl daemon-reload && systemctl enable --now odm-agent
```

Credentials live in `C:\ProgramData\OpenDeviceManager` (SYSTEM / administrators only) or `/var/lib/odm-agent` (0700/0600).

## Licences

Every agent package contains `LICENSE` and `NOTICE` (Apache-2.0, ODM) plus `dotnet-LICENSE.txt` and `dotnet-THIRD-PARTY-NOTICES.txt` of the bundled
.NET runtime. The installers and the self-update only use the program and `appsettings.json`; the other files stay in the package.
If the runtime licence files cannot be found at build time, the script prints a warning and the package lacks them.

## Self-update

Disabled by default. Enable it in the server configuration (restart required):

```yaml
Agents__Update__Mode: Latest       # Off | Latest | Pinned
Agents__Update__TargetVersion: ""  # only for Pinned, e.g. 0.4.2 (also allows downgrades)
Agents__Update__RolloutPercent: 10 # share of devices (stable per device); raise step by step to 100
```

The agent learns the target version from the heartbeat, downloads the package from `agent-packages/`, verifies the SHA-256
checksum and hands the swap over to a helper script (Linux: transient systemd unit `odm-agent-update`; Windows: PowerShell).
The helper stops the service, replaces the program and restarts it. If the new agent does not report back within a few minutes,
the old version is restored, and the failed version is not retried on that device (`update-failed` in the state directory).
Only an idle agent updates. An agent that no longer starts must be repaired with the install command.

## Inventory

Every `Agent:InventoryHours` (default 6) and after start the agent reports hardware (manufacturer, model, CPU, memory, architecture,
total and free system disk, free space per volume, network adapters with IP and MAC addresses, boot time for the uptime, last signed-in user with time) and the installed programs (name, version, publisher). Windows reads the uninstall registry keys
(64 and 32 bit), Linux asks dpkg or rpm. The server keeps the latest report per device; it is shown on the device page and
in *Inventory*, where the device list for a program and version can be exported as CSV.

The **last user** is read on Windows from the user last shown on the sign-in screen (time: last load of that user's profile,
therefore approximate); on Linux from `last` (`/var/log/wtmp`). Virtual adapters (docker, veth, bridges), loopback and adapters without an
address are not listed; on Linux only local file systems are listed as volumes.

## Logging

The agent writes a rotating log file `agent.log` (5 × 5 MB) to `C:\ProgramData\OpenDeviceManager\logs` or
`/var/lib/odm-agent/logs` (disable with `Agent:LogToFile=false`); update runs additionally write `logs/update.log`.
On Linux the output also goes to `journalctl -u odm-agent`; on Windows warnings and above go to the Event Log
(source `OpenDeviceManagerAgent`). Log messages are English. Commands and arguments are never logged because they may contain secrets.

## Client certificates (mTLS)

In addition to its secret an agent can present a client certificate. ODM runs its own CA (ECDSA P-256). The agent creates its
key locally and sends only a certificate signing request; ODM sets the subject (`CN=<agent id>`) and key usage itself. The
certificate is issued on request and renewed through the heartbeat (30 days before expiry by default). It is bound to the
agent's credentials by its SHA-256 thumbprint.

| Setting | Meaning |
|---|---|
| `Agents:Mtls:Mode` (`ODM_MTLS_MODE`) | `Off` (default), `Optional`, `Required` |
| `Agents:Mtls:CaDirectory` | directory for `ca.crt` / `ca.key` (Docker: volume `/pki`) |
| `Agents:Mtls:CertificateValidityDays` | validity of agent certificates, default 365 |
| `Agents:Mtls:RenewBeforeDays` | renew when this many days remain, default 30 |

Requirements and behaviour:

- Either ODM terminates TLS itself (`ODM_TLS_CERT` / `ODM_TLS_KEY` in `.env`, port 8443), or a trusted reverse proxy
  forwards the certificate in a header (see below). Certificates are only issued over one of these two paths, so an agent can
  never lock itself out by enrolling over plain HTTP or through a proxy that does not forward certificates.
- Browsers may prompt for a client certificate on an endpoint that requests one; use a dedicated endpoint or port for agents.
- `Optional`: agents with a certificate must present it; agents without one are asked to request one.
  `Required`: agents without a certificate only get heartbeat and certificate issuing, no jobs.
- Recommended rollout: `Off` → `Optional` → `Required`.
- **Reset:** the device page (administrators) has *Reset certificate*, or `DELETE /api/agents/devices/{deviceId}/certificate`.
  The agent requests a new certificate with its next heartbeat.
- Back up the CA directory; if it is lost, all agents must be re-registered.
- **Agent gets 401:** the server logs every rejected agent request with the reason ("Agent request rejected …"), e.g.
  `docker compose logs odm | grep "Agent request rejected"`. "has a certificate but none … reached ODM" means the agent holds a
  certificate that does not arrive (proxy without certificate forwarding): fix the path or use *Reset certificate*; the agent
  then continues with its secret.

### mTLS behind a reverse proxy

The proxy terminates TLS, asks the agent for its certificate and passes it to ODM in a request header. ODM still validates the
certificate itself (issuer = agent CA, validity, key usage, subject = agent ID, stored thumbprint), so the proxy does not need
the CA. The agent's proof of key possession happens in the TLS handshake at the proxy.

| Setting | Meaning |
|---|---|
| `Proxy:ForwardedHeaders` | `true` to take client address and scheme from `X-Forwarded-For` / `-Proto` |
| `Proxy:TrustedProxies` | addresses or CIDR ranges of the proxies (`Proxy__TrustedProxies__0=172.31.250.0/24`). **Required** for forwarded certificates |
| `Agents:Mtls:ForwardedCertificateHeader` | header name, e.g. `X-Client-Cert`; empty = off |

Accepted header formats: URL-encoded PEM (nginx `$ssl_client_escaped_cert`, ingress-nginx `ssl-client-cert`), plain PEM, or
Base64 DER (Caddy, Traefik).

Security rules:

- The header is honoured **only** when the TCP peer is in `Proxy:TrustedProxies`. Keep ODM reachable only through the proxy
  (no published port, network policy), otherwise another host in the trusted range could forge the header.
- The proxy must **overwrite** the header on every request (and delete it when the client sent no certificate). The Compose
  variant does this with `header_up`.
- Do not set `ASPNETCORE_FORWARDEDHEADERS_ENABLED`; use `Proxy:ForwardedHeaders`, which keeps the original peer address for this check.

Docker Compose: `deploy/Caddyfile.mtls` (see [operations.md](operations.md#https-with-docker-compose)); with your own proxy set
`ODM_PROXY_FORWARDED_HEADERS`, `ODM_TRUSTED_PROXY` and `ODM_MTLS_FORWARDED_HEADER` in `.env`. Kubernetes with ingress-nginx:
set `nginx.ingress.kubernetes.io/auth-tls-pass-certificate-to-upstream: "true"`, `auth-tls-verify-client: "optional_no_ca"` and
`auth-tls-secret` (any secret with a `ca.crt`), `mtls.forwardedCertificateHeader=ssl-client-cert` and `proxy.trustedProxies` with the
ingress controller's pod range. This path is untested.
