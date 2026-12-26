// Shared data types for WB2API Usage worker & native floating popup IPC.

export type DisplayMode = 'remaining' | 'used'
export type PopupTheme = 'orca' | 'light' | 'dark' | 'auto'
export type AccountHealthStatus = 'healthy' | 'cooldown' | 'disabled' | 'error' | 'unknown'

export interface Wb2ApiAccountQuota {
  id: string
  name: string
  domain: string
  status: AccountHealthStatus
  enabled: boolean
  remaining: number
  total: number
  used: number
  remainingPercent: number
  usedPercent: number
  resetText: string | null
  resetAt: number | null
  checkinToday: boolean | null
  checkinStreak: number | null
  keepaliveEnabled: boolean | null
  isSpending: boolean
  lastSpentAt: number | null
  lastSpentDelta: number | null
  lastError: string | null
}

export interface Wb2ApiUsageSummary {
  totalAccounts: number
  spendingAccounts: number
  healthyAccounts: number
  remaining: number
  total: number
  used: number
  remainingPercent: number
  usedPercent: number
}

export interface Wb2ApiUsageSnapshot {
  ok: boolean
  fetchedAt: number
  source: string
  summary: Wb2ApiUsageSummary
  accounts: Wb2ApiAccountQuota[]
}

export interface Wb2ApiPluginState {
  status: 'unconfigured' | 'loading' | 'ready' | 'error'
  endpointUrl: string
  hasToken: boolean
  displayMode: DisplayMode
  popupTheme: PopupTheme
  refreshIntervalSec: number
  spendingWindowMinutes: number
  warningThresholdPercent: number
  snapshot: Wb2ApiUsageSnapshot | null
  error: string | null
  lastAttemptAt: number | null
  nextRefreshAt: number | null
}

export interface SaveConfigInput {
  endpointUrl?: string
  token?: string
  displayMode?: DisplayMode
  refreshIntervalSec?: number
}
