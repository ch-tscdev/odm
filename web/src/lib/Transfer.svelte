<script lang="ts">
  import { onMount } from 'svelte'
  import {
    ApiError,
    transferApi,
    type TransferEntryDto,
    type TransferNote,
    type TransferPreviewDto,
    type TransferPreviewEntryDto,
    type TransferRef,
    type TransferResultDto,
  } from './api'
  import { auth } from './auth.svelte'
  import { i18n, type MessageKey } from './i18n.svelte'
  import Tabs from './Tabs.svelte'

  const kinds = ['group', 'package', 'profile', 'policy', 'window'] as const

  let tab = $state('export')

  // ---- Export ----
  let catalog = $state<TransferEntryDto[]>([])
  let loading = $state(true)
  let failed = $state(false)
  /** Kind shown in the list, or 'selected' for everything that goes into the file. */
  let view = $state<(typeof kinds)[number] | 'selected'>('package')
  let filter = $state('')
  /** Explicitly chosen objects. */
  let chosen = $state(new Set<string>())
  /** Automatically added requirements that were deselected. */
  let excluded = $state(new Set<string>())
  let exporting = $state(false)
  let exportError = $state<string | null>(null)

  const keyOf = (r: TransferRef) => `${r.kind}:${r.name.trim().toLowerCase()}`
  const byKey = $derived(new Map(catalog.map((e) => [keyOf(e), e])))

  /** Requirements of the chosen objects, recursively (key → names of the objects that need it). */
  function requirementsOf(chosen: Set<string>, excluded: Set<string>) {
    const needed = new Map<string, Set<string>>()
    const stack = [...chosen]
    const seen = new Set(stack)
    while (stack.length > 0) {
      const entry = byKey.get(stack.pop()!)
      if (!entry) continue
      for (const r of entry.requires) {
        const key = keyOf(r)
        if (chosen.has(key) || excluded.has(key)) continue
        if (!needed.has(key)) needed.set(key, new Set())
        needed.get(key)!.add(entry.name)
        if (!seen.has(key)) {
          seen.add(key)
          stack.push(key)
        }
      }
    }
    return needed
  }

  const auto = $derived(requirementsOf(chosen, excluded))

  const selected = $derived([...byKey.keys()].filter((k) => chosen.has(k) || auto.has(k)))

  function isChecked(key: string) {
    return chosen.has(key) || auto.has(key)
  }

  function setSelected(keys: string[], on: boolean) {
    const nextChosen = new Set(chosen)
    const nextExcluded = new Set(excluded)
    for (const key of keys) {
      nextExcluded.delete(key)
      if (!on) nextChosen.delete(key)
      else if (!auto.has(key)) nextChosen.add(key)
    }
    if (!on) {
      // Still needed by another selected object: leave it out explicitly.
      const needed = requirementsOf(nextChosen, nextExcluded)
      for (const key of keys) if (needed.has(key)) nextExcluded.add(key)
    }
    // Forget exclusions nothing selected needs any more, so that a later selection adds the object again.
    const remaining = [...nextChosen, ...requirementsOf(nextChosen, nextExcluded).keys()]
    const required = new Set(remaining.flatMap((k) => byKey.get(k)?.requires.map(keyOf) ?? []))
    chosen = nextChosen
    excluded = new Set([...nextExcluded].filter((k) => required.has(k)))
  }

  function show(next: typeof view) {
    view = next
    filter = ''
  }

  const visible = $derived.by(() => {
    const text = filter.trim().toLowerCase()
    return catalog.filter(
      (e) =>
        (view === 'selected' ? isChecked(keyOf(e)) : e.kind === view) &&
        (!text || e.name.toLowerCase().includes(text) || (e.description ?? '').toLowerCase().includes(text)),
    )
  })
  const visibleSelected = $derived(visible.filter((e) => isChecked(keyOf(e))).length)

  function countOf(kind: string) {
    const all = catalog.filter((e) => e.kind === kind)
    return `${all.filter((e) => isChecked(keyOf(e))).length} / ${all.length}`
  }

  async function exportSelected() {
    exporting = true
    exportError = null
    try {
      await transferApi.export(selected.map((k) => ({ kind: byKey.get(k)!.kind, name: byKey.get(k)!.name })))
    } catch (e) {
      exportError = (e instanceof ApiError && e.detail) || i18n.t('tr.failed')
    } finally {
      exporting = false
    }
  }

  onMount(async () => {
    try {
      catalog = await transferApi.catalog()
    } catch {
      failed = true
    } finally {
      loading = false
    }
  })

  // ---- Import ----
  let files = $state<FileList | null>(null)
  let file = $state<File | null>(null)
  let preview = $state<TransferPreviewDto | null>(null)
  let picked = $state(new Set<string>())
  let checking = $state(false)
  let importing = $state(false)
  let importError = $state<string | null>(null)
  let results = $state<TransferResultDto[] | null>(null)

  const previewByKey = $derived(new Map((preview?.entries ?? []).map((e) => [keyOf(e), e])))

  async function check(event: SubmitEvent) {
    event.preventDefault()
    const chosenFile = files?.[0]
    if (!chosenFile) return
    checking = true
    importError = null
    results = null
    try {
      preview = await transferApi.preview(chosenFile)
      file = chosenFile
      picked = new Set(preview.entries.filter((e) => e.state === 'New').map(keyOf))
    } catch (e) {
      preview = null
      importError = (e instanceof ApiError && e.detail) || i18n.t('tr.failed')
    } finally {
      checking = false
    }
  }

  /** Selecting an object also selects what it needs from the file when this instance does not have it yet. */
  function pick(entry: TransferPreviewEntryDto) {
    const next = new Set(picked)
    const key = keyOf(entry)
    if (next.has(key)) {
      next.delete(key)
    } else {
      const stack = [key]
      while (stack.length > 0) {
        const current = stack.pop()!
        if (next.has(current)) continue
        next.add(current)
        for (const r of previewByKey.get(current)?.requires ?? []) {
          const required = previewByKey.get(keyOf(r))
          if (required && required.state === 'New') stack.push(keyOf(r))
        }
      }
    }
    picked = next
  }

  /** Requirements that come with the file, are new here and are not selected. */
  function unmet(entry: TransferPreviewEntryDto) {
    return entry.requires.filter((r) => {
      const required = previewByKey.get(keyOf(r))
      return required?.state === 'New' && !picked.has(keyOf(r))
    })
  }

  async function runImport() {
    if (!file || picked.size === 0) return
    if (!confirm(i18n.t('tr.confirm', { count: picked.size }))) return
    importing = true
    importError = null
    try {
      const selection = [...picked].map((k) => ({ kind: previewByKey.get(k)!.kind, name: previewByKey.get(k)!.name }))
      results = (await transferApi.import(file, selection)).results
      catalog = await transferApi.catalog().catch(() => catalog)
    } catch (e) {
      importError = (e instanceof ApiError && e.detail) || i18n.t('tr.failed')
    } finally {
      importing = false
    }
  }

  function reset() {
    preview = null
    results = null
    file = null
    files = null
    picked = new Set()
  }

  function kindLabel(kind: string) {
    const key = `tr.kind1.${kind}` as MessageKey
    const label = i18n.t(key)
    return label === undefined || label === key ? kind : label
  }

  function noteText(note: TransferNote) {
    let detail = note.detail ?? ''
    if (note.code === 'missingRequirement' && detail.includes(':')) {
      const [kind, ...name] = detail.split(':')
      detail = `${kindLabel(kind)} «${name.join(':')}»`
    }
    const key = `tr.note.${note.code}` as MessageKey
    const text = i18n.t(key, { detail })
    return text === undefined || text === key ? (note.detail ? `${note.code}: ${note.detail}` : note.code) : text
  }

  const stateClass = { New: 'ok', Changed: 'run', Unchanged: '', Blocked: 'err' } as const
  const outcomeClass = { created: 'ok', updated: 'run', unchanged: '', skipped: '', failed: 'err' } as const
</script>

<section>
  <h1>{i18n.t('tr.title')}</h1>
  <p class="muted intro">{i18n.t('tr.intro')}</p>

  {#snippet tabActions()}
    {#if tab === 'export'}
      <button class="primary" disabled={selected.length === 0 || exporting} onclick={exportSelected}>
        {exporting ? i18n.t('tr.exporting') : i18n.t('tr.export', { count: selected.length })}
      </button>
    {:else if preview && !results}
      <button class="primary" disabled={picked.size === 0 || importing} onclick={runImport}>
        {importing ? i18n.t('tr.importing') : i18n.t('tr.import', { count: picked.size })}
      </button>
    {/if}
  {/snippet}

  <Tabs
    bind:active={tab}
    actions={tabActions}
    tabs={auth.isAdmin
      ? [
          { id: 'export', label: i18n.t('tr.tab.export') },
          { id: 'import', label: i18n.t('tr.tab.import') },
        ]
      : [{ id: 'export', label: i18n.t('tr.tab.export') }]}
  />

  {#if tab === 'export'}
    {#if exportError}<p class="error" role="alert">{exportError}</p>{/if}
    {#if loading}
      <p class="muted">{i18n.t('devices.loading')}</p>
    {:else if failed}
      <p class="error">{i18n.t('devices.error')}</p>
    {:else}
      {@const viewLabel = view === 'selected' ? i18n.t('tr.selection') : i18n.t(`tr.kind.${view}` as MessageKey)}
      <div class="picker">
        <div class="side">
          <nav aria-label={i18n.t('tr.col.kind')}>
            {#each kinds as kind}
              <button type="button" class:active={view === kind} aria-current={view === kind} onclick={() => show(kind)}>
                <span>{i18n.t(`tr.kind.${kind}` as MessageKey)}</span>
                <span class="count">{countOf(kind)}</span>
              </button>
            {/each}
            <button
              type="button"
              class="total"
              class:active={view === 'selected'}
              aria-current={view === 'selected'}
              onclick={() => show('selected')}
            >
              <span>{i18n.t('tr.selected')}</span>
              <span class="count">{selected.length}</span>
            </button>
          </nav>
          <p class="muted small">{i18n.t('tr.exportHint')}</p>
        </div>

        <div class="card objects">
          <div class="search">
            <input
              type="search"
              bind:value={filter}
              placeholder={i18n.t('tr.search', { kind: viewLabel })}
              aria-label={i18n.t('tr.search', { kind: viewLabel })}
            />
          </div>
          {#if visible.length === 0}
            <p class="muted none">
              {filter.trim() ? i18n.t('tr.noMatch') : view === 'selected' ? i18n.t('tr.noneSelected') : i18n.t('tr.empty')}
            </p>
          {:else}
            <table>
              <thead>
                <tr>
                  <th class="check">
                    <input
                      type="checkbox"
                      aria-label={i18n.t('tr.selectAll')}
                      title={i18n.t('tr.selectAll')}
                      checked={visibleSelected === visible.length}
                      indeterminate={visibleSelected > 0 && visibleSelected < visible.length}
                      onchange={(e) => setSelected(visible.map(keyOf), e.currentTarget.checked)}
                    />
                  </th>
                  {#if view === 'selected'}<th>{i18n.t('tr.col.kind')}</th>{/if}
                  <th>{i18n.t('tr.col.name')}</th>
                  <th>{i18n.t('tr.col.description')}</th>
                  <th>{i18n.t('tr.col.neededBy')}</th>
                </tr>
              </thead>
              <tbody>
                {#each visible as entry (keyOf(entry))}
                  {@const key = keyOf(entry)}
                  <tr>
                    <td class="check">
                      <input
                        type="checkbox"
                        id={`tr-${key}`}
                        checked={isChecked(key)}
                        onchange={(e) => setSelected([key], e.currentTarget.checked)}
                      />
                    </td>
                    {#if view === 'selected'}<td class="muted">{kindLabel(entry.kind)}</td>{/if}
                    <td class="strong"><label for={`tr-${key}`}>{entry.name}</label></td>
                    <td class="muted">{entry.description ?? ''}</td>
                    <td class="muted">{auto.has(key) ? [...auto.get(key)!].join(', ') : ''}</td>
                  </tr>
                {/each}
              </tbody>
            </table>
          {/if}
        </div>
      </div>
    {/if}
  {:else if results}
    <h2>{i18n.t('tr.results')}</h2>
    <div class="card list">
      <table>
        <thead>
          <tr>
            <th>{i18n.t('tr.col.kind')}</th>
            <th>{i18n.t('tr.col.name')}</th>
            <th>{i18n.t('tr.col.state')}</th>
            <th>{i18n.t('tr.col.details')}</th>
          </tr>
        </thead>
        <tbody>
          {#each results as r (`${r.kind}:${r.name}`)}
            <tr>
              <td>{kindLabel(r.kind)}</td>
              <td class="strong">{r.name}</td>
              <td><span class="badge {outcomeClass[r.outcome]}">{i18n.t(`tr.outcome.${r.outcome}` as MessageKey)}</span></td>
              <td class="muted">{r.message ?? ''}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    <p><button onclick={reset}>{i18n.t('tr.again')}</button></p>
  {:else}
    <form class="card form" onsubmit={check}>
      <div class="row">
        <label class="grow">
          <span>{i18n.t('tr.file')}</span>
          <input type="file" accept=".zip,application/zip" bind:files required />
        </label>
        <button type="submit" disabled={checking}>{checking ? i18n.t('tr.checking') : i18n.t('tr.check')}</button>
      </div>
    </form>
    {#if importError}<p class="error" role="alert">{importError}</p>{/if}

    {#if preview}
      <p class="muted small">
        {i18n.t('tr.source', {
          version: preview.odmVersion ?? '?',
          date: preview.exportedAt ? i18n.formatDate(preview.exportedAt) : '?',
        })}
      </p>
      <p class="muted small hint">{i18n.t('tr.importHint')}</p>
      <div class="card list">
        <table>
          <thead>
            <tr>
              <th></th>
              <th>{i18n.t('tr.col.kind')}</th>
              <th>{i18n.t('tr.col.name')}</th>
              <th>{i18n.t('tr.col.state')}</th>
              <th>{i18n.t('tr.col.details')}</th>
            </tr>
          </thead>
          <tbody>
            {#each preview.entries as entry (keyOf(entry))}
              {@const key = keyOf(entry)}
              {@const missing = picked.has(key) ? unmet(entry) : []}
              <tr class:dim={entry.state === 'Unchanged' || entry.state === 'Blocked'}>
                <td>
                  <input
                    type="checkbox"
                    aria-label={entry.name}
                    checked={picked.has(key)}
                    disabled={entry.state === 'Unchanged' || entry.state === 'Blocked'}
                    onchange={() => pick(entry)}
                  />
                </td>
                <td>{kindLabel(entry.kind)}</td>
                <td class="strong">{entry.name}</td>
                <td><span class="badge {stateClass[entry.state]}">{i18n.t(`tr.state.${entry.state}` as MessageKey)}</span></td>
                <td>
                  {#each entry.problems as note}<div class="error small">{noteText(note)}</div>{/each}
                  {#if entry.changes.length > 0}
                    <div class="muted small">{entry.changes.map(noteText).join(' · ')}</div>
                  {/if}
                  {#if missing.length > 0}
                    <div class="warn small">{i18n.t('tr.needs', { names: missing.map((r) => r.name).join(', ') })}</div>
                  {/if}
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
    {/if}
  {/if}
</section>

<style>
  h1 {
    font-size: 1.35rem;
    margin: 0 0 0.5rem;
  }
  h2 {
    font-size: 1rem;
    margin: 0;
  }
  .intro {
    margin: 0;
    max-width: 52rem;
  }
  .hint {
    max-width: 52rem;
    margin: 0 0 0.75rem;
  }
  .small {
    font-size: 0.85rem;
  }
  .picker {
    display: grid;
    grid-template-columns: 14rem minmax(0, 1fr);
    gap: 1.25rem;
    align-items: start;
  }
  .side {
    position: sticky;
    top: calc(4rem + var(--banner-h, 0rem)); /* below the sticky top bar */
  }
  .side p {
    margin: 1rem 0.65rem 0;
  }
  nav {
    display: grid;
    gap: 0.15rem;
  }
  nav button {
    display: flex;
    justify-content: space-between;
    gap: 0.75rem;
    padding: 0.45rem 0.65rem;
    border-color: transparent;
    background: transparent;
    text-align: left;
  }
  nav button.active {
    background: var(--accent-soft);
    font-weight: 600;
  }
  nav .total {
    margin-top: 0.5rem;
  }
  .count {
    color: var(--muted);
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
  }
  /* Same frame for every kind: fills the window and grows with longer lists. */
  .objects {
    padding: 0;
    min-height: calc(100vh - 16rem - var(--banner-h, 0rem));
  }
  .search {
    padding: 0.75rem;
    border-bottom: 1px solid var(--border);
  }
  .search input {
    width: 100%;
  }
  .none {
    padding: 0 0.75rem;
  }
  .check {
    width: 2.5rem;
  }
  .objects td {
    overflow-wrap: anywhere;
  }
  .objects th,
  .objects td {
    padding: 0.4rem 0.75rem;
  }
  .objects .check input {
    display: block;
    min-height: 0;
    width: 1rem;
    height: 1.35rem;
    margin: 0;
  }
  .objects td label {
    display: block;
    cursor: pointer;
  }
  @media (max-width: 760px) {
    .picker {
      grid-template-columns: minmax(0, 1fr);
    }
    .side {
      position: static;
    }
    .objects {
      min-height: 0;
    }
  }
  .form {
    display: grid;
    gap: 0.6rem;
    margin-bottom: 1rem;
  }
  .row {
    display: flex;
    flex-wrap: wrap;
    gap: 0.75rem;
    align-items: end;
  }
  .row label {
    display: grid;
    gap: 0.35rem;
    font-size: 0.85rem;
    color: var(--muted);
  }
  .grow {
    flex: 1;
    min-width: 14rem;
  }
  .list {
    padding: 0;
    overflow-x: auto;
  }
  table {
    width: 100%;
    border-collapse: collapse;
  }
  th,
  td {
    text-align: left;
    padding: 0.5rem 0.75rem;
    border-bottom: 1px solid var(--border);
    vertical-align: top;
  }
  .strong {
    font-weight: 600;
  }
  tr.dim td {
    color: var(--muted);
  }
  .error {
    color: var(--danger);
  }
  .warn {
    color: var(--danger);
  }
</style>
