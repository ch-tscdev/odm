// Minimal hash router: no external package needed. "#/devices/<id>?tab=software": path and query are separate.
function split(): { path: string; query: string } {
  const hash = location.hash.replace(/^#/, '') || '/dashboard'
  const index = hash.indexOf('?')
  return index < 0 ? { path: hash, query: '' } : { path: hash.slice(0, index), query: hash.slice(index + 1) }
}

class Router {
  path = $state(split().path)
  query = $state(new URLSearchParams(split().query))

  constructor() {
    addEventListener('hashchange', () => this.sync())
  }

  private sync() {
    const { path, query } = split()
    this.path = path
    this.query = new URLSearchParams(query)
  }

  navigate(path: string) {
    location.hash = path
  }

  /** Replaces the current address without adding a history entry (e.g. to remove a token from the address). */
  replace(path: string) {
    history.replaceState(null, '', `${location.pathname}${location.search}#${path}`)
    this.sync()
  }

  /** Sets (or with null removes) one query parameter of the current page without a history entry. */
  setParam(name: string, value: string | null) {
    const query = new URLSearchParams(this.query)
    if (value === null) query.delete(name)
    else query.set(name, value)
    const text = query.toString()
    this.replace(text ? `${this.path}?${text}` : this.path)
  }
}

export const router = new Router()
