// Background worker for WB2API Usage:
// - Polls your self-hosted read-only quota endpoint
// - Passively syncs when Orca's built-in Usage refresh updates orca-usage-readings.json
// - Keeps the left status bar item updated in Orca's native neutral text color
// - Clicking the status bar item toggles a pre-warmed floating popover pinned to Orca's bottom-left
import { spawn, type ChildProcess } from 'node:child_process'
import crypto from 'node:crypto'
import fs from 'node:fs'
import http from 'node:http'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import type { JsonValue, OrcaWorkerApi } from 'orca/worker'
import type {
  AccountHealthStatus,
  DisplayMode,
  PopupTheme,
  SaveConfigInput,
  Wb2ApiAccountQuota,
  Wb2ApiPluginState,
  Wb2ApiUsageSnapshot
} from './protocol'

const STORAGE_SNAPSHOT_KEY = 'cachedSnapshot'
const SECRET_TOKEN_KEY = 'usageToken'
const STATUS_BAR_ITEM_ID = 'wb2api-quota'

const DEFAULT_ENDPOINT = ''
const DEFAULT_INTERVAL_SEC = 120
const DEFAULT_DISPLAY_MODE: DisplayMode = 'remaining'
const DEFAULT_POPUP_THEME: PopupTheme = 'orca'
const DEFAULT_WARNING_THRESHOLD = 20
const FETCH_TIMEOUT_MS = 10_000
const STATUS_BAR_TOOLTIP_MAX = 250

type RuntimeConfig = {
  endpointUrl: string
  refreshIntervalSec: number
  displayMode: DisplayMode
  popupTheme: PopupTheme
  warningThresholdPercent: number
}

let activeTimer: ReturnType<typeof setInterval> | null = null
let activePopupProc: ChildProcess | null = null
let activePopupServer: http.Server | null = null
let activePopupPort: number | null = null
let activePopupNonce: string | null = null
const activeEventStreams = new Set<http.ServerResponse>()
let activeUsageWatcher: fs.FSWatcher | null = null
let activeUsageDebounce: ReturnType<typeof setTimeout> | null = null

function pushPopupEvent(eventObj: Record<string, unknown>): boolean {
  const line = `${JSON.stringify(eventObj)}\n`
  let delivered = false
  for (const res of activeEventStreams) {
    if (res.writableEnded || res.destroyed) {
      activeEventStreams.delete(res)
      continue
    }
    try {
      res.write(line)
      delivered = true
    } catch {
      activeEventStreams.delete(res)
    }
  }
  return delivered
}

function shutdownPopupRuntime(): void {
  pushPopupEvent({ type: 'quit' })
  for (const res of activeEventStreams) {
    try {
      res.end()
    } catch {}
  }
  activeEventStreams.clear()
  if (activePopupProc && !activePopupProc.killed) {
    try {
      activePopupProc.kill()
    } catch {}
  }
  activePopupProc = null
  if (activePopupServer) {
    try {
      activePopupServer.close()
    } catch {}
    activePopupServer = null
  }
  activePopupPort = null
  activePopupNonce = null
}

function stopUsageWatcher(): void {
  if (activeUsageDebounce) {
    clearTimeout(activeUsageDebounce)
    activeUsageDebounce = null
  }
  if (activeUsageWatcher) {
    try {
      activeUsageWatcher.close()
    } catch {}
    activeUsageWatcher = null
  }
}

function clampPercent(value: number): number {
  if (!Number.isFinite(value)) return 0
  return Math.max(0, Math.min(100, Math.round(value * 10) / 10))
}

function asNumber(value: unknown, fallback = 0): number {
  if (typeof value === 'number' && Number.isFinite(value)) return value
  if (typeof value === 'string' && value.trim() !== '') {
    const parsed = Number(value)
    if (Number.isFinite(parsed)) return parsed
  }
  return fallback
}

function asOptionalNumber(value: unknown): number | null {
  if (value === null || value === undefined || value === '') return null
  const parsed = asNumber(value, Number.NaN)
  return Number.isFinite(parsed) ? parsed : null
}

function asOptionalBoolean(value: unknown): boolean | null {
  return typeof value === 'boolean' ? value : null
}

function asOptionalString(value: unknown): string | null {
  if (typeof value === 'string') {
    const trimmed = value.trim()
    return trimmed.length > 0 ? trimmed : null
  }
  return null
}

function normalizeStatus(raw: unknown, enabled: boolean): AccountHealthStatus {
  const value = typeof raw === 'string' ? raw.trim().toLowerCase() : ''
  if (value === 'healthy' || value === 'ok' || value === 'active' || value === 'online') {
    return enabled ? 'healthy' : 'disabled'
  }
  if (value === 'cooldown' || value === 'rate_limited' || value === 'limited') return 'cooldown'
  if (value === 'disabled' || value === 'inactive') return 'disabled'
  if (value === 'error' || value === 'failed' || value === 'expired' || value === 'invalid') {
    return 'error'
  }
  return enabled ? 'unknown' : 'disabled'
}

export function normalizeUsagePayload(
  raw: unknown,
  fallbackSource: string,
  now = Date.now()
): Wb2ApiUsageSnapshot {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error('接口返回的 JSON 格式无效')
  }
  const obj = raw as Record<string, unknown>
  if (obj.ok === false) {
    const errMsg = asOptionalString(obj.error) ?? '服务端返回失败状态'
    throw new Error(errMsg)
  }

  const rawAccounts = Array.isArray(obj.accounts) ? obj.accounts : []
  const accounts: Wb2ApiAccountQuota[] = rawAccounts.map((entry, idx) => {
    const rec = entry && typeof entry === 'object' ? (entry as Record<string, unknown>) : {}
    const total = Math.max(0, asNumber(rec.total ?? rec.total_credits ?? rec.quota_total, 0))
    const remainingRaw = rec.remaining ?? rec.remaining_credits ?? rec.credits ?? rec.quota_remaining
    const usedRaw = rec.used ?? rec.used_credits ?? rec.quota_used

    let remaining = Math.max(0, asNumber(remainingRaw, 0))
    let used = Math.max(0, asNumber(usedRaw, 0))
    if (remainingRaw === undefined && total > 0 && usedRaw !== undefined) {
      remaining = Math.max(0, total - used)
    } else if (usedRaw === undefined && total > 0) {
      used = Math.max(0, total - remaining)
    }

    const effectiveTotal = total > 0 ? total : remaining + used
    const remainingPercent = clampPercent(
      rec.remainingPercent !== undefined || rec.remaining_percent !== undefined
        ? asNumber(rec.remainingPercent ?? rec.remaining_percent, 0)
        : effectiveTotal > 0
          ? (remaining / effectiveTotal) * 100
          : 0
    )
    const usedPercent = clampPercent(
      rec.usedPercent !== undefined || rec.used_percent !== undefined
        ? asNumber(rec.usedPercent ?? rec.used_percent, 0)
        : effectiveTotal > 0
          ? (used / effectiveTotal) * 100
          : 0
    )

    const enabled = rec.enabled !== undefined ? Boolean(rec.enabled) : true
    const status = normalizeStatus(rec.status, enabled)

    return {
      id: asOptionalString(rec.id) ?? `account-${idx + 1}`,
      name: asOptionalString(rec.name ?? rec.label ?? rec.email) ?? `账号 ${idx + 1}`,
      domain: asOptionalString(rec.domain ?? rec.region) ?? 'cn',
      status,
      enabled,
      remaining,
      total: effectiveTotal,
      used,
      remainingPercent,
      usedPercent,
      resetText: asOptionalString(rec.resetText ?? rec.reset_text),
      resetAt: asOptionalNumber(rec.resetAt ?? rec.reset_at),
      checkinToday: asOptionalBoolean(rec.checkinToday ?? rec.checkin_today),
      checkinStreak: asOptionalNumber(rec.checkinStreak ?? rec.checkin_streak),
      keepaliveEnabled: asOptionalBoolean(rec.keepaliveEnabled ?? rec.keepalive_enabled),
      lastError: asOptionalString(rec.lastError ?? rec.last_error)
    }
  })

  const rawSummary =
    obj.summary && typeof obj.summary === 'object'
      ? (obj.summary as Record<string, unknown>)
      : null

  const aggRemaining = accounts.reduce((sum, a) => sum + a.remaining, 0)
  const aggTotal = accounts.reduce((sum, a) => sum + a.total, 0)
  const aggUsed = accounts.reduce((sum, a) => sum + a.used, 0)
  const aggHealthy = accounts.filter((a) => a.status === 'healthy').length

  const total = Math.max(0, asNumber(rawSummary?.total, aggTotal))
  const remaining = Math.max(0, asNumber(rawSummary?.remaining, aggRemaining))
  const used = Math.max(
    0,
    asNumber(rawSummary?.used, total > 0 ? Math.max(0, total - remaining) : aggUsed)
  )
  const effectiveTotal = total > 0 ? total : remaining + used

  const remainingPercent = clampPercent(
    rawSummary?.remainingPercent !== undefined || rawSummary?.remaining_percent !== undefined
      ? asNumber(rawSummary.remainingPercent ?? rawSummary.remaining_percent, 0)
      : effectiveTotal > 0
        ? (remaining / effectiveTotal) * 100
        : 0
  )
  const usedPercent = clampPercent(
    rawSummary?.usedPercent !== undefined || rawSummary?.used_percent !== undefined
      ? asNumber(rawSummary.usedPercent ?? rawSummary.used_percent, 0)
      : effectiveTotal > 0
        ? (used / effectiveTotal) * 100
        : 0
  )

  const fetchedAtRaw = asOptionalNumber(obj.fetchedAt ?? obj.fetched_at)
  const fetchedAt =
    fetchedAtRaw !== null
      ? fetchedAtRaw < 1e12
        ? Math.round(fetchedAtRaw * 1000)
        : Math.round(fetchedAtRaw)
      : now

  return {
    ok: true,
    fetchedAt,
    source: asOptionalString(obj.source) ?? fallbackSource,
    summary: {
      totalAccounts: asNumber(rawSummary?.totalAccounts ?? rawSummary?.total_accounts, accounts.length),
      healthyAccounts: asNumber(
        rawSummary?.healthyAccounts ?? rawSummary?.healthy_accounts,
        aggHealthy
      ),
      remaining,
      total: effectiveTotal,
      used,
      remainingPercent,
      usedPercent
    },
    accounts
  }
}

function hostFromUrl(url: string): string {
  try {
    return new URL(url).host
  } catch {
    return url || 'wb2api'
  }
}

function formatNumber(n: number): string {
  return Math.round(n).toLocaleString('en-US')
}

function formatClock(ms: number): string {
  const d = new Date(ms)
  const hh = String(d.getHours()).padStart(2, '0')
  const mm = String(d.getMinutes()).padStart(2, '0')
  const ss = String(d.getSeconds()).padStart(2, '0')
  return `${hh}:${mm}:${ss}`
}

function formatIntervalShort(sec: number): string {
  if (sec >= 60 && sec % 60 === 0) return `${sec / 60}分钟`
  if (sec >= 60) return `${Math.floor(sec / 60)}分${sec % 60}秒`
  return `${sec}秒`
}

function truncateTooltip(text: string): string {
  return text.length <= STATUS_BAR_TOOLTIP_MAX
    ? text
    : `${text.slice(0, STATUS_BAR_TOOLTIP_MAX - 1)}…`
}

function buildStatusBarPayload(state: Wb2ApiPluginState): {
  id: string
  text: string
  icon: 'gauge'
  tone: 'neutral' | 'accent' | 'success' | 'warning' | 'danger'
  tooltip: string
  visible: boolean
} {
  if (state.status === 'unconfigured') {
    return {
      id: STATUS_BAR_ITEM_ID,
      text: 'WB2API 未配置',
      icon: 'gauge',
      tone: 'neutral',
      tooltip: '点击弹出 WB2API 使用量卡片并填入只读 Token',
      visible: true
    }
  }

  const snap = state.snapshot
  if (!snap) {
    if (state.status === 'error') {
      return {
        id: STATUS_BAR_ITEM_ID,
        text: 'WB2API 离线',
        icon: 'gauge',
        tone: 'danger',
        tooltip: truncateTooltip(`WB2API 额度获取失败：${state.error ?? '未知错误'}`),
        visible: true
      }
    }
    return {
      id: STATUS_BAR_ITEM_ID,
      text: 'WB2API ...',
      icon: 'gauge',
      tone: 'neutral',
      tooltip: '正在获取 WB2API 额度...',
      visible: true
    }
  }

  const pct =
    state.displayMode === 'used'
      ? Math.round(snap.summary.usedPercent)
      : Math.round(snap.summary.remainingPercent)
  const prefix = state.displayMode === 'used' ? '已用 ' : ''
  const errMark = state.error ? '!' : ''
  const text = `WB2API ${errMark}${prefix}${pct}%`

  // Match Orca's native neutral text color in the status bar when healthy.
  let tone: 'neutral' | 'warning' | 'danger' = 'neutral'
  const criticalThreshold = Math.max(5, Math.floor(state.warningThresholdPercent / 2))
  if (snap.summary.totalAccounts > 0 && snap.summary.healthyAccounts === 0) {
    tone = 'danger'
  } else if (snap.summary.remainingPercent <= criticalThreshold) {
    tone = 'danger'
  } else if (
    state.error ||
    snap.summary.healthyAccounts < snap.summary.totalAccounts ||
    snap.summary.remainingPercent <= state.warningThresholdPercent
  ) {
    tone = 'warning'
  }

  const nextStr = state.nextRefreshAt ? ` · 下次刷新 ${formatClock(state.nextRefreshAt)}` : ''
  const lines: string[] = [
    `WB2API (${snap.source}) · 剩 ${formatNumber(snap.summary.remaining)}/${formatNumber(snap.summary.total)} (${snap.summary.remainingPercent.toFixed(1)}%)`
  ]
  const firstAcc = snap.accounts[0]
  if (firstAcc?.resetText) {
    lines.push(`${firstAcc.name} [${firstAcc.domain}] · ${firstAcc.resetText}`)
  }
  lines.push(`每${formatIntervalShort(state.refreshIntervalSec)}自动刷新${nextStr}`)
  if (state.error) {
    lines.push(`刷新失败：${state.error}`)
  }

  return {
    id: STATUS_BAR_ITEM_ID,
    text,
    icon: 'gauge',
    tone,
    tooltip: truncateTooltip(lines.join('\n')),
    visible: true
  }
}

async function readConfig(orca: OrcaWorkerApi): Promise<RuntimeConfig> {
  const endpointRaw = await orca.settings.get('endpointUrl')
  const intervalRaw = await orca.settings.get('refreshIntervalSec')
  const modeRaw = await orca.settings.get('displayMode')
  const themeRaw = await orca.settings.get('popupTheme')
  const warnRaw = await orca.settings.get('warningThresholdPercent')

  const endpointUrl =
    typeof endpointRaw === 'string' && endpointRaw.trim() !== ''
      ? endpointRaw.trim()
      : DEFAULT_ENDPOINT

  const intervalNum = asNumber(intervalRaw, DEFAULT_INTERVAL_SEC)
  const refreshIntervalSec = Math.max(15, Math.min(3600, Math.round(intervalNum)))
  const displayMode: DisplayMode = modeRaw === 'used' ? 'used' : DEFAULT_DISPLAY_MODE
  const popupTheme: PopupTheme =
    themeRaw === 'light' || themeRaw === 'dark' || themeRaw === 'auto' ? themeRaw : DEFAULT_POPUP_THEME
  const warnNum = asNumber(warnRaw, DEFAULT_WARNING_THRESHOLD)
  const warningThresholdPercent = Math.max(1, Math.min(99, Math.round(warnNum)))

  return {
    endpointUrl,
    refreshIntervalSec,
    displayMode,
    popupTheme,
    warningThresholdPercent
  }
}

async function loadCachedSnapshot(orca: OrcaWorkerApi): Promise<Wb2ApiUsageSnapshot | null> {
  try {
    const cached = await orca.storage.get(STORAGE_SNAPSHOT_KEY)
    if (!cached || typeof cached !== 'object' || Array.isArray(cached)) return null
    return normalizeUsagePayload(cached, 'cached')
  } catch {
    return null
  }
}

function readJsonBody(req: http.IncomingMessage): Promise<Record<string, unknown>> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = []
    let total = 0
    req.on('data', (chunk: Buffer) => {
      total += chunk.length
      if (total > 64 * 1024) {
        reject(new Error('payload too large'))
        return
      }
      chunks.push(chunk)
    })
    req.on('end', () => {
      const raw = Buffer.concat(chunks).toString('utf8').trim()
      if (!raw) {
        resolve({})
        return
      }
      try {
        const parsed = JSON.parse(raw)
        resolve(parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : {})
      } catch {
        reject(new Error('invalid json'))
      }
    })
    req.on('error', reject)
  })
}

function resolvePopupExe(): string | null {
  try {
    const thisDir = path.dirname(fileURLToPath(import.meta.url))
    const candidate = path.resolve(thisDir, '../popup/wb2api-popup.exe')
    return fs.existsSync(candidate) ? candidate : null
  } catch {
    return null
  }
}

function startPassiveUsageSyncWatcher(onExternalRefresh: () => void): void {
  stopUsageWatcher()
  const appData = process.env.APPDATA
  if (!appData) return
  const orcaDir = path.join(appData, 'orca')
  const readingsPath = path.join(orcaDir, 'orca-usage-readings.json')
  if (!fs.existsSync(orcaDir)) return

  let lastMtimeMs = 0
  try {
    if (fs.existsSync(readingsPath)) {
      lastMtimeMs = fs.statSync(readingsPath).mtimeMs
    }
  } catch {}

  try {
    activeUsageWatcher = fs.watch(orcaDir, (_eventType, filename) => {
      if (!filename || filename.toLowerCase() !== 'orca-usage-readings.json') return
      if (activeUsageDebounce) clearTimeout(activeUsageDebounce)
      activeUsageDebounce = setTimeout(() => {
        activeUsageDebounce = null
        try {
          if (!fs.existsSync(readingsPath)) return
          const mtime = fs.statSync(readingsPath).mtimeMs
          if (mtime > lastMtimeMs + 500) {
            lastMtimeMs = mtime
            onExternalRefresh()
          }
        } catch {}
      }, 1000)
    })
    activeUsageWatcher.on('error', () => {
      stopUsageWatcher()
    })
  } catch {}
}

export default function activate(orca: OrcaWorkerApi): void {
  let state: Wb2ApiPluginState = {
    status: 'loading',
    endpointUrl: DEFAULT_ENDPOINT,
    hasToken: false,
    displayMode: DEFAULT_DISPLAY_MODE,
    popupTheme: DEFAULT_POPUP_THEME,
    refreshIntervalSec: DEFAULT_INTERVAL_SEC,
    warningThresholdPercent: DEFAULT_WARNING_THRESHOLD,
    snapshot: null,
    error: null,
    lastAttemptAt: null,
    nextRefreshAt: null
  }

  let inflight: Promise<Wb2ApiPluginState> | null = null

  async function publishStatusBar(): Promise<void> {
    try {
      await orca.host.call('statusBar.update', buildStatusBarPayload(state))
    } catch (err) {
      orca.log(`statusBar.update failed: ${err instanceof Error ? err.message : String(err)}`)
    }
  }

  function reschedule(intervalSec: number): void {
    if (activeTimer) {
      clearInterval(activeTimer)
      activeTimer = null
    }
    state = { ...state, nextRefreshAt: Date.now() + intervalSec * 1000 }
    activeTimer = setInterval(() => {
      void refreshUsage()
    }, intervalSec * 1000)
  }

  async function syncMetaFromHost(): Promise<{ cfg: RuntimeConfig; token: string | null }> {
    const [cfg, token] = await Promise.all([
      readConfig(orca),
      orca.secrets.get(SECRET_TOKEN_KEY)
    ])
    const cleanToken = token && token.trim().length > 0 ? token.trim() : null
    state = {
      ...state,
      endpointUrl: cfg.endpointUrl,
      displayMode: cfg.displayMode,
      popupTheme: cfg.popupTheme,
      refreshIntervalSec: cfg.refreshIntervalSec,
      warningThresholdPercent: cfg.warningThresholdPercent,
      hasToken: cleanToken !== null
    }
    return { cfg, token: cleanToken }
  }

  async function refreshUsage(): Promise<Wb2ApiPluginState> {
    if (inflight) return inflight

    inflight = (async () => {
      const { cfg, token } = await syncMetaFromHost()
      const attemptAt = Date.now()
      const nextAt = attemptAt + cfg.refreshIntervalSec * 1000

      if (!token || !cfg.endpointUrl) {
        state = {
          ...state,
          status: 'unconfigured',
          error: null,
          lastAttemptAt: attemptAt,
          nextRefreshAt: null
        }
        await publishStatusBar()
        pushPopupEvent({ type: 'state', state })
        return state
      }

      if (!state.snapshot) {
        state = { ...state, status: 'loading', error: null, lastAttemptAt: attemptAt, nextRefreshAt: nextAt }
        await publishStatusBar()
      }

      const controller = new AbortController()
      const timer = setTimeout(() => controller.abort(), FETCH_TIMEOUT_MS)

      try {
        const res = await fetch(cfg.endpointUrl, {
          method: 'GET',
          headers: {
            Accept: 'application/json',
            Authorization: `Bearer ${token}`
          },
          signal: controller.signal
        })

        if (res.status === 401 || res.status === 403) {
          throw new Error(`鉴权失败 (HTTP ${res.status})，请检查只读 Token`)
        }
        if (!res.ok) {
          throw new Error(`接口返回 HTTP ${res.status}`)
        }

        const body: unknown = await res.json()
        const snapshot = normalizeUsagePayload(body, hostFromUrl(cfg.endpointUrl))

        await orca.storage.set(STORAGE_SNAPSHOT_KEY, snapshot as unknown as JsonValue)
        state = {
          ...state,
          status: 'ready',
          snapshot,
          error: null,
          lastAttemptAt: attemptAt,
          nextRefreshAt: Date.now() + cfg.refreshIntervalSec * 1000
        }
      } catch (err) {
        const message =
          err instanceof Error
            ? err.name === 'AbortError'
              ? '请求超时（10s）'
              : err.message
            : String(err)
        orca.log(`refresh failed: ${message}`)
        state = {
          ...state,
          status: state.snapshot ? 'ready' : 'error',
          error: message,
          lastAttemptAt: attemptAt,
          nextRefreshAt: Date.now() + cfg.refreshIntervalSec * 1000
        }
      } finally {
        clearTimeout(timer)
      }

      reschedule(cfg.refreshIntervalSec)
      await publishStatusBar()
      pushPopupEvent({ type: 'state', state })
      return state
    })().finally(() => {
      inflight = null
    })

    return inflight
  }

  async function applySaveConfig(input: SaveConfigInput): Promise<Wb2ApiPluginState> {
    if (input.endpointUrl !== undefined) {
      const trimmed = input.endpointUrl.trim()
      if (!trimmed.startsWith('http://') && !trimmed.startsWith('https://')) {
        throw new Error('接口地址必须以 http:// 或 https:// 开头')
      }
      await orca.settings.set('endpointUrl', trimmed)
    }
    if (input.displayMode === 'remaining' || input.displayMode === 'used') {
      await orca.settings.set('displayMode', input.displayMode)
    }
    if (input.refreshIntervalSec !== undefined) {
      const clamped = Math.max(15, Math.min(3600, Math.round(input.refreshIntervalSec)))
      await orca.settings.set('refreshIntervalSec', clamped)
    }
    if (input.token !== undefined && input.token.trim().length > 0) {
      await orca.secrets.set(SECRET_TOKEN_KEY, input.token.trim())
    }

    const { cfg } = await syncMetaFromHost()
    reschedule(cfg.refreshIntervalSec)
    return await refreshUsage()
  }

  async function ensurePopupBridge(): Promise<{ apiBase: string; nonce: string } | null> {
    if (activePopupServer && activePopupPort && activePopupNonce) {
      return { apiBase: `http://127.0.0.1:${activePopupPort}`, nonce: activePopupNonce }
    }

    const nonce = crypto.randomBytes(24).toString('hex')
    const server = http.createServer(async (req, res) => {
      const sendJson = (code: number, obj: unknown) => {
        const body = JSON.stringify(obj)
        res.writeHead(code, {
          'Content-Type': 'application/json; charset=utf-8',
          'Cache-Control': 'no-store'
        })
        res.end(body)
      }

      if (req.headers['x-nonce'] !== nonce) {
        sendJson(403, { error: 'forbidden' })
        return
      }

      try {
        if (req.method === 'GET' && req.url === '/ping') {
          sendJson(200, { ok: true })
          return
        }
        if (req.method === 'GET' && req.url === '/events') {
          res.writeHead(200, {
            'Content-Type': 'application/x-ndjson; charset=utf-8',
            'Cache-Control': 'no-store',
            Connection: 'keep-alive'
          })
          res.write(':\n')
          activeEventStreams.add(res)
          req.on('close', () => {
            activeEventStreams.delete(res)
          })
          return
        }
        if (req.method === 'GET' && req.url === '/state') {
          await syncMetaFromHost()
          if (!state.hasToken || !state.endpointUrl) state = { ...state, status: 'unconfigured' }
          sendJson(200, state)
          return
        }
        if (req.method === 'POST' && req.url === '/refresh') {
          const next = await refreshUsage()
          sendJson(200, next)
          return
        }
        if (req.method === 'POST' && req.url === '/toggle-mode') {
          const nextMode: DisplayMode = state.displayMode === 'remaining' ? 'used' : 'remaining'
          await orca.settings.set('displayMode', nextMode)
          await syncMetaFromHost()
          await publishStatusBar()
          pushPopupEvent({ type: 'state', state })
          sendJson(200, state)
          return
        }
        if (req.method === 'POST' && req.url === '/save-config') {
          const body = await readJsonBody(req)
          const next = await applySaveConfig({
            endpointUrl: typeof body.endpointUrl === 'string' ? body.endpointUrl : undefined,
            token: typeof body.token === 'string' ? body.token : undefined
          })
          sendJson(200, next)
          return
        }
        if (req.method === 'POST' && req.url === '/clear-token') {
          await orca.secrets.delete(SECRET_TOKEN_KEY)
          state = { ...state, hasToken: false, status: 'unconfigured', error: null, nextRefreshAt: null }
          await publishStatusBar()
          pushPopupEvent({ type: 'state', state })
          sendJson(200, state)
          return
        }
        sendJson(404, { error: 'not found' })
      } catch (err) {
        sendJson(400, { error: err instanceof Error ? err.message : String(err) })
      }
    })

    await new Promise<void>((resolve, reject) => {
      server.once('error', reject)
      server.listen(0, '127.0.0.1', () => resolve())
    })

    const addr = server.address()
    if (!addr || typeof addr === 'string') {
      server.close()
      return null
    }

    activePopupServer = server
    activePopupPort = addr.port
    activePopupNonce = nonce
    return { apiBase: `http://127.0.0.1:${addr.port}`, nonce }
  }

  async function spawnResidentPopup(hidden: boolean): Promise<boolean> {
    if (activePopupProc && !activePopupProc.killed) return true
    const exePath = resolvePopupExe()
    if (!exePath) return false
    const bridge = await ensurePopupBridge()
    if (!bridge) return false

    const args = ['--api', bridge.apiBase, '--nonce', bridge.nonce, '--theme', state.popupTheme, '--resident']
    if (hidden) args.push('--hidden')

    const child = spawn(exePath, args, {
      stdio: 'ignore',
      windowsHide: false
    })
    activePopupProc = child
    child.once('exit', () => {
      if (activePopupProc === child) activePopupProc = null
    })
    child.once('error', (err) => {
      orca.log(`popup launch error: ${err.message}`)
      if (activePopupProc === child) activePopupProc = null
    })
    return true
  }

  async function openPopupCard(): Promise<string> {
    if (!state.snapshot) {
      const cached = await loadCachedSnapshot(orca)
      if (cached) state = { ...state, snapshot: cached }
    }
    if (!state.hasToken || !state.endpointUrl) {
      state = { ...state, status: 'unconfigured' }
    } else if (!state.snapshot || Date.now() - (state.lastAttemptAt ?? 0) > 30_000) {
      void refreshUsage()
    }

    // Fast path (<16ms): push toggle directly to pre-warmed resident window
    if (activePopupProc && !activePopupProc.killed && pushPopupEvent({ type: 'toggle', state })) {
      return 'toggled'
    }

    // Cold fallback (or first run): launch resident popup visibly right away
    const ok = await spawnResidentPopup(false)
    return ok ? 'opened' : '未找到浮窗程序 popup/wb2api-popup.exe'
  }

  orca.panels.handle('usage.getState', async () => {
    await syncMetaFromHost()
    if (!state.snapshot) {
      const cached = await loadCachedSnapshot(orca)
      if (cached) state = { ...state, snapshot: cached }
    }
    if (!state.hasToken || !state.endpointUrl) {
      state = { ...state, status: 'unconfigured' }
    } else if (state.snapshot && state.status === 'loading') {
      state = { ...state, status: 'ready' }
    }
    return state as unknown as JsonValue
  })

  orca.panels.handle('usage.refresh', async () => {
    return (await refreshUsage()) as unknown as JsonValue
  })

  orca.commands.register('wb2api.togglePopup', async () => {
    return await openPopupCard()
  })

  orca.commands.register('wb2api.refresh', async () => {
    const next = await refreshUsage()
    if (next.status === 'unconfigured') {
      return 'WB2API 尚未配置 Token，请点击状态栏 WB2API 图标填入只读 Token。'
    }
    if (next.error) {
      return `WB2API 刷新失败：${next.error}`
    }
    if (next.snapshot) {
      const s = next.snapshot.summary
      return `WB2API 已刷新：剩余 ${formatNumber(s.remaining)} / ${formatNumber(s.total)} (${s.remainingPercent.toFixed(1)}%)`
    }
    return 'WB2API 刷新完成'
  })

  orca.settings.onDidChange(() => {
    void syncMetaFromHost().then(({ cfg }) => {
      reschedule(cfg.refreshIntervalSec)
      return refreshUsage()
    })
  })

  // Passively follow Orca's built-in status bar Usage refresh button.
  startPassiveUsageSyncWatcher(() => {
    if (state.hasToken) {
      void refreshUsage()
    }
  })

  // Boot: hydrate cache, publish status bar immediately, then poll.
  void (async () => {
    const cached = await loadCachedSnapshot(orca)
    const { cfg, token } = await syncMetaFromHost()
    if (cached) {
      state = {
        ...state,
        snapshot: cached,
        status: token ? 'ready' : 'unconfigured'
      }
      await publishStatusBar()
    }
    reschedule(cfg.refreshIntervalSec)
    await refreshUsage()
    // Pre-warm hidden resident popup in desktop runtime (skip during node --test)
    if (!process.env.NODE_TEST_CONTEXT && process.platform === 'win32') {
      void spawnResidentPopup(true)
    }
  })()
}

export function deactivate(): void {
  if (activeTimer) {
    clearInterval(activeTimer)
    activeTimer = null
  }
  stopUsageWatcher()
  shutdownPopupRuntime()
}
