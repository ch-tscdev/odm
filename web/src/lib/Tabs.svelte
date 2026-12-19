<script lang="ts" module>
  export interface Tab {
    id: string
    label: string
    /** Shown in brackets after the label, e.g. the number of rows. */
    count?: number | null
  }
</script>

<script lang="ts">
  import { untrack, type Snippet } from 'svelte'
  import { router } from './router.svelte'

  /**
   * Tab bar. The active tab is kept in the address ("?tab=…") so that reloading and links keep it; switching
   * replaces the address, so the back button still leads to the previous page.
   */
  let {
    tabs,
    active = $bindable(),
    param = 'tab',
    onchange,
    actions,
  }: {
    tabs: Tab[]
    active: string
    param?: string
    onchange?: (id: string) => void
    /** Buttons right-aligned in the tab bar, e.g. "New …" for the list of the active tab. */
    actions?: Snippet
  } = $props()

  // Tab from the address, once when the page opens
  untrack(() => {
    const fromAddress = router.query.get(param)
    if (fromAddress && fromAddress !== active && tabs.some((t) => t.id === fromAddress)) {
      active = fromAddress
      onchange?.(fromAddress)
    }
  })

  function select(id: string) {
    if (id === active) return
    active = id
    router.setParam(param, id === tabs[0]?.id ? null : id)
    onchange?.(id)
  }

  function keydown(event: KeyboardEvent) {
    if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft') return
    const index = tabs.findIndex((t) => t.id === active)
    const next = tabs[(index + (event.key === 'ArrowRight' ? 1 : tabs.length - 1)) % tabs.length]
    select(next.id)
    ;(event.currentTarget as HTMLElement).querySelector<HTMLButtonElement>(`[data-tab="${next.id}"]`)?.focus()
  }
</script>

<div class="tabs" role="tablist" tabindex="-1" onkeydown={keydown}>
  {#each tabs as tab (tab.id)}
    <button
      type="button"
      role="tab"
      data-tab={tab.id}
      aria-selected={tab.id === active}
      tabindex={tab.id === active ? 0 : -1}
      class:active={tab.id === active}
      onclick={() => select(tab.id)}
    >
      {tab.label}{#if tab.count != null}<span class="count">{tab.count}</span>{/if}
    </button>
  {/each}
  {#if actions}<div class="actions">{@render actions()}</div>{/if}
</div>

<style>
  .tabs {
    display: flex;
    flex-wrap: wrap;
    align-items: end;
    gap: 0.25rem 1.25rem;
    border-bottom: 1px solid var(--border);
    margin: 1.25rem 0 1rem;
  }
  button {
    background: transparent;
    border: 0;
    border-bottom: 2px solid transparent;
    border-radius: 0;
    padding: 0.45rem 0.1rem;
    margin-bottom: -1px;
    color: var(--muted);
    font-weight: 500;
  }
  button:hover:not(:disabled) {
    background: transparent;
    color: var(--text);
  }
  button.active {
    color: var(--text);
    border-bottom-color: var(--accent);
    font-weight: 600;
  }
  .actions {
    margin-left: auto;
    display: flex;
    gap: 0.5rem;
    padding-bottom: 0.35rem;
  }
  .count {
    margin-left: 0.4rem;
    padding: 0 0.4rem;
    border-radius: 999px;
    background: var(--hover);
    font-size: 0.75rem;
    font-weight: 600;
    color: var(--muted);
  }
</style>
