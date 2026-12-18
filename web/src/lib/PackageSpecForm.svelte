<script lang="ts">
  import type { PackageKind } from './api'
  import { i18n, type MessageKey } from './i18n.svelte'
  import type { SpecForm } from './spec'

  let {
    kind,
    spec = $bindable(),
    secretNames = [],
    platformLocked = false,
  }: { kind: PackageKind; spec: SpecForm; secretNames?: string[]; platformLocked?: boolean } = $props()

  const isScript = $derived(kind === 'Script')
  const isRepo = $derived(kind !== 'Psadt' && kind !== 'Script')
  const linux = $derived(spec.platform === 'Linux')
  // Command lines are readable by every local user on Linux (ps, /proc/<pid>/cmdline).
  const runsOnLinux = $derived(
    kind === 'Apt' || kind === 'Rpm' || kind === 'Flatpak' || kind === 'Snap' || (kind === 'Psadt' && linux),
  )

  // Placeholders show a complete, realistic example per platform (disappear as soon as something is typed).
  const examples = {
    Linux: {
      install:
        'curl -fsSL https://packages.example.org/key.gpg | gpg --dearmor --yes -o /usr/share/keyrings/example.gpg\n' +
        'echo "deb [signed-by=/usr/share/keyrings/example.gpg] https://packages.example.org/apt stable main" > /etc/apt/sources.list.d/example.list\n' +
        'apt-get update',
      uninstall: 'rm -f /etc/apt/sources.list.d/example.list /usr/share/keyrings/example.gpg\napt-get update',
      detect: 'test -f /etc/apt/sources.list.d/example.list',
    },
    Windows: {
      install: 'Enable-WindowsOptionalFeature -Online -FeatureName TelnetClient -NoRestart | Out-Null',
      uninstall: 'Disable-WindowsOptionalFeature -Online -FeatureName TelnetClient -NoRestart | Out-Null',
      detect:
        "if ((Get-WindowsOptionalFeature -Online -FeatureName TelnetClient).State -eq 'Enabled') { exit 0 }\nexit 1",
    },
  }
  const example = $derived(linux ? examples.Linux : examples.Windows)
  const versionKey = $derived(
    (kind === 'Flatpak' || kind === 'Snap' ? `sw.spec.version.${kind}` : 'sw.spec.version') as MessageKey,
  )
</script>

{#if kind === 'Chocolatey' || kind === 'Flatpak' || kind === 'Snap'}
  <p class="hint" role="note">{i18n.t('sw.manager.hint', { name: kind === 'Chocolatey' ? 'Chocolatey' : kind })}</p>
{/if}

<div class="grid">
  {#if !isRepo}
    <label>
      <span>{i18n.t(isScript ? 'sw.spec.scriptPlatform' : 'sw.spec.platform')}</span>
      <select bind:value={spec.platform} disabled={platformLocked}>
        <option value="Windows">Windows</option>
        <option value="Linux">Linux</option>
      </select>
    </label>
  {/if}
  {#if isRepo}
    <label class="wide">
      <span>{i18n.t(`sw.spec.identifier.${kind}` as MessageKey)}</span>
      <input bind:value={spec.identifier} required maxlength="200" />
    </label>

    <label>
      <span>{i18n.t(versionKey)}</span>
      <input bind:value={spec.version} maxlength="64" />
      {#if (kind === 'Apt' || kind === 'Rpm') && spec.version.trim() !== ''}
        <span class="small">{i18n.t(kind === 'Apt' ? 'sw.spec.pinHeldApt' : 'sw.spec.pinHeldRpm')}</span>
      {/if}
    </label>

    {#if kind === 'Winget'}
      <label>
        <span>{i18n.t('sw.spec.scope')}</span>
        <select bind:value={spec.scope}>
          <option value="machine">{i18n.t('sw.spec.scope.machine')}</option>
          <option value="user">{i18n.t('sw.spec.scope.user')}</option>
        </select>
      </label>
    {/if}

    {#if kind === 'Flatpak'}
      <label>
        <span>{i18n.t('sw.spec.scope')}</span>
        <select bind:value={spec.scope}>
          <option value="system">{i18n.t('sw.spec.scope.system')}</option>
          <option value="user">{i18n.t('sw.spec.scope.user')}</option>
        </select>
      </label>
      <label>
        <span>{i18n.t('sw.spec.remote')}</span>
        <input bind:value={spec.remote} maxlength="64" />
      </label>
    {/if}

    {#if kind === 'Winget' || kind === 'Chocolatey'}
      <label>
        <span>{i18n.t('sw.spec.source')}</span>
        <input bind:value={spec.source} maxlength="200" />
      </label>
    {/if}

    {#if kind === 'Snap'}
      <label>
        <span>{i18n.t('sw.spec.channel')}</span>
        <input bind:value={spec.channel} maxlength="64" />
      </label>
      <label class="check">
        <input type="checkbox" bind:checked={spec.classic} />
        {i18n.t('sw.spec.classic')}
      </label>
    {/if}
  {/if}

  {#if isScript}
    <p class="wide muted small intro">{i18n.t(linux ? 'sw.script.linuxHint' : 'sw.script.windowsHint')}</p>
    <label class="wide">
      <span>{i18n.t('sw.script.install')}</span>
      <textarea bind:value={spec.installScript} rows="7" maxlength="32000" required spellcheck="false" autocomplete="off" placeholder={example.install}></textarea>
    </label>
    <label class="wide">
      <span>{i18n.t('sw.script.detect')}</span>
      <textarea bind:value={spec.detectScript} rows="4" maxlength="32000" required spellcheck="false" autocomplete="off" placeholder={example.detect}></textarea>
      <span class="small">{i18n.t('sw.script.detectHint')}</span>
    </label>
    <label class="wide">
      <span>{i18n.t('sw.script.uninstall')}</span>
      <textarea bind:value={spec.uninstallScript} rows="5" maxlength="32000" required spellcheck="false" autocomplete="off" placeholder={example.uninstall}></textarea>
    </label>
  {:else}
    <label class="wide">
      <span>{i18n.t('sw.spec.arguments')}</span>
      <input bind:value={spec.arguments} maxlength="1000" autocomplete="off" />
      {#if runsOnLinux && spec.arguments.includes('{{secret:')}
        <span class="small warn">{i18n.t('sw.spec.secretArgsLinux')}</span>
      {/if}
    </label>
  {/if}

  {#if kind === 'Apt' || kind === 'Rpm'}
    <label class="wide">
      <span>{i18n.t('sw.spec.environment')}</span>
      <textarea
        bind:value={spec.environment}
        rows="3"
        maxlength="2000"
        spellcheck="false"
        autocomplete="off"
        placeholder={'HTTP_PROXY=http://proxy.example.org:3128'}
      ></textarea>
      <span class="small">{i18n.t(kind === 'Apt' ? 'sw.spec.environmentHint' : 'sw.spec.environmentHintRpm')}</span>
    </label>
  {/if}
</div>

<p class="muted small">
  {#if isScript}{i18n.t('sw.script.flow')}{:else}{isRepo ? i18n.t('sw.spec.argumentsHint') : i18n.t('sw.spec.argumentsPsadt')}{/if}
  {#if kind === 'Psadt' && spec.platform === 'Linux'}{i18n.t('sw.spec.platformLinuxHint')}{/if}
  {#if secretNames.length > 0}
    {i18n.t('sw.secrets.available')}: {secretNames.map((n) => `{{secret:${n}}}`).join(', ')}
  {/if}
</p>
{#if isRepo}
  <p class="muted small">{i18n.t('sw.spec.unattended')} {i18n.t('sw.spec.autoUpdate')}</p>
{/if}

<style>
  .hint {
    margin: 0 0 0.75rem;
    padding: 0.5rem 0.75rem;
    border-left: 3px solid var(--accent, #3b82f6);
    background: var(--surface-2, rgba(127, 127, 127, 0.1));
    font-size: 0.9rem;
  }
  .grid {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
    gap: 0.75rem;
  }
  .wide {
    grid-column: 1 / -1;
  }
  label {
    display: grid;
    gap: 0.35rem;
    font-size: 0.85rem;
    color: var(--muted);
  }
  textarea {
    font-family: var(--mono, ui-monospace, monospace);
    resize: vertical;
  }
  label.check {
    display: flex;
    align-items: center;
    gap: 0.4rem;
    color: var(--text);
  }
  .small {
    font-size: 0.85rem;
    margin: 0.4rem 0 0;
  }
  .intro {
    margin: 0;
  }
  .warn {
    color: var(--warning, var(--danger));
  }
  textarea::placeholder {
    opacity: 0.55;
  }
</style>