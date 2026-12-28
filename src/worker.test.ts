// Unit tests for src/worker.ts using Orca's mockHost and mountWorker.
import path from 'node:path'
import { assert, mockHost, mountWorker, test } from 'orca/testing'
import * as main from './worker'
import { applySpendingActivity, buildPopupLaunch, normalizeUsagePayload, resolveOrcaUserDataDir } from './worker'

test('normalizes snake_case payload from quota endpoint', () => {
  const snap = normalizeUsagePayload(
    {
      ok: true,
      fetched_at: 1797615863,
      source: 'demo.example.com',
      accounts: [
        {
          id: 'acc00001',
          name: 'DemoAccount',
          domain: 'cn',
          status: 'healthy',
          enabled: true,
          remaining: 4138,
          total: 4900,
          checkin_today: true,
          checkin_streak: 14,
          keepalive_enabled: true
        }
      ]
    },
    'fallback'
  )

  assert.equal(snap.source, 'demo.example.com')
  assert.equal(snap.fetchedAt, 1797615863000)
  assert.equal(snap.summary.remaining, 4138)
  assert.equal(snap.summary.total, 4900)
  assert.equal(snap.summary.used, 762)
  assert.equal(snap.summary.remainingPercent, 84.4)
  assert.equal(snap.summary.usedPercent, 15.6)
  assert.equal(snap.summary.healthyAccounts, 1)
  assert.equal(snap.accounts[0]?.checkinStreak, 14)
})

test('tooltip aggregates by domain without names, activity details or raw expiry text', () => {
  const accounts = [
    { domain: 'global', remaining: 10, total: 100 },
    { domain: ' CN ', remaining: 20, total: 30 },
    { domain: 'cn', remaining: 50, total: 70 },
    { domain: '', remaining: 0, total: 0 }
  ].map(a => ({ ...a, name: 'Private', status: 'healthy', isSpending: true, resetText: 'Private 2天后过期' }))
  const snap = normalizeUsagePayload({ accounts, source: 'https://demo.example.com/path' }, 'fallback')
  assert.equal(main.usageTooltip(snap, 'remaining'), [
    'WB2API · demo.example.com', '全部额度 · 剩 80 / 200',
    '国内区 · CN · 剩 70 / 100', '国际区 · Global · 剩 10 / 100',
    '号池健康 · 4 / 4 正常', '点击查看用量详情'
  ].join('\n'))
  assert.ok(main.usageTooltip(snap, 'used').includes('国内区 · CN · 已用 30 / 100'))
  const single = normalizeUsagePayload({ accounts: accounts.slice(1) }, 'fallback')
  assert.ok(!/Private|国内区/.test(main.usageTooltip(single, 'remaining')))
})

const now = 1797615863000
const windowMs = 30 * 60000
function balance(remaining: number, total = 100) {
  return normalizeUsagePayload({ accounts: [{ id: 'a', remaining, total }] }, 'test', now)
}

test('tracks real spending and rounds the observed deduction', () => {
  const initial = applySpendingActivity(balance(90), {}, now, windowMs)
  assert.equal(initial.snapshot.summary.spendingAccounts, 0)
  const next = applySpendingActivity(balance(71.876), initial.nextActivity, now + 1, windowMs)
  assert.equal(next.snapshot.summary.spendingAccounts, 1)
  assert.equal(next.snapshot.accounts[0]?.lastSpentAt, now + 1)
  assert.equal(next.snapshot.accounts[0]?.lastSpentDelta, 18.12)
  assert.equal(initial.nextActivity.a?.lastSpentAt, null)
})

test('ignores expiration and counts only actual usage during simultaneous expiry', () => {
  const prev = applySpendingActivity(balance(90), {}, now, windowMs).nextActivity
  const expired = applySpendingActivity(balance(70, 80), prev, now + 1, windowMs)
  assert.equal(expired.snapshot.accounts[0]?.isSpending, false)
  assert.equal(expired.snapshot.accounts[0]?.lastSpentAt, null)
  const mixed = applySpendingActivity(balance(65, 80), prev, now + 1, windowMs)
  assert.equal(mixed.snapshot.accounts[0]?.lastSpentDelta, 5)
})

test('expires activity after the inclusive window and retains history until removed for seven days', () => {
  const prev = applySpendingActivity(balance(90), {}, now - 1, windowMs).nextActivity
  const live = applySpendingActivity(balance(80), prev, now, windowMs).nextActivity
  const edge = applySpendingActivity(balance(80), live, now + windowMs, windowMs)
  assert.equal(edge.snapshot.accounts[0]?.isSpending, true)
  const idle = applySpendingActivity(balance(80), live, now + windowMs + 1, windowMs)
  assert.equal(idle.snapshot.summary.spendingAccounts, 0)
  assert.equal(idle.snapshot.accounts[0]?.lastSpentAt, now)
  assert.equal(idle.snapshot.accounts[0]?.lastSpentDelta, 10)
  const empty = normalizeUsagePayload({}, 'test')
  assert.ok(applySpendingActivity(empty, live, now + 86400000, windowMs).nextActivity.a)
  assert.equal(applySpendingActivity(empty, live, now + 8 * 86400000, windowMs).nextActivity.a, undefined)
})

test('cache hydration ignores stale flags and balance differences without changing stored timestamps', () => {
  const prev = applySpendingActivity(balance(90), {}, now - 1, windowMs).nextActivity
  const live = applySpendingActivity(balance(80), prev, now, windowMs)
  const cached = normalizeUsagePayload({
    accounts: [{ id: 'a', remaining: 70, total: 100, isSpending: true }]
  }, 'test')
  const hydrated = applySpendingActivity(cached, live.nextActivity, now + windowMs + 1, windowMs, false)
  assert.equal(hydrated.snapshot.accounts[0]?.isSpending, false)
  assert.equal(hydrated.snapshot.accounts[0]?.lastSpentAt, now)
  assert.deepEqual(hydrated.nextActivity, live.nextActivity)
})

test('merges server activity flags and respects configured window over server default', () => {
  const input = normalizeUsagePayload({
    summary: { spending_accounts: 3 },
    accounts: [
      { id: 'a', last_spent_at: now / 1000, last_spent_delta: 18 },
      { id: 'b', is_spending: true, lastUsedAt: now - windowMs - 1 },
      { id: 'c', is_spending: true },
      { id: 'd', is_spending: false, last_used_at: (now - 10 * 60000) / 1000 }
    ]
  }, 'test')
  assert.equal(input.summary.spendingAccounts, 3)
  const result = applySpendingActivity(input, {}, now, windowMs)
  assert.equal(result.snapshot.accounts[0]?.lastSpentAt, now)
  assert.equal(result.snapshot.accounts[0]?.isSpending, true)
  // Timestamp outside configured window wins over server's wider default flag.
  assert.equal(result.snapshot.accounts[1]?.isSpending, false)
  // Missing timestamp falls back to live server flag.
  assert.equal(result.snapshot.accounts[2]?.isSpending, true)
  // Timestamp inside configured window marks account active even if server flag was false.
  assert.equal(result.snapshot.accounts[3]?.isSpending, true)
  assert.equal(result.snapshot.summary.spendingAccounts, 3)

  // Shrinking window to 5 min hides the 10-min-old account immediately.
  const narrow = applySpendingActivity(input, {}, now, 5 * 60000)
  assert.equal(narrow.snapshot.accounts[3]?.isSpending, false)
  assert.equal(narrow.snapshot.summary.spendingAccounts, 2)

  const older = normalizeUsagePayload({ accounts: [{ id: 'a', lastSpentAt: now - 1, lastSpentDelta: 1 }] }, 'test')
  const again = applySpendingActivity(older, result.nextActivity, now + 1, windowMs)
  assert.equal(again.snapshot.accounts[0]?.lastSpentDelta, 18)
})

test('excludes cooled-down accounts from pool health even if summary still counts them', () => {
  const snap = normalizeUsagePayload({
    source: 'demo.example.com',
    summary: { total_accounts: 7, healthy_accounts: 7 },
    accounts: [
      { id: 'cn1', domain: 'cn', status: 'healthy', enabled: true, remaining: 100, total: 100 },
      { id: 'cn2', domain: 'cn', status: 'healthy', enabled: true, remaining: 100, total: 100 },
      { id: 'cn3', domain: 'cn', status: 'healthy', enabled: true, remaining: 100, total: 100 },
      { id: 'g1', domain: 'global', status: 'cooldown', enabled: true, remaining: 375, total: 375 },
      { id: 'g2', domain: 'global', status: 'cooldown', enabled: true, remaining: 375, total: 375 },
      { id: 'g3', domain: 'global', status: 'cooldown', enabled: true, remaining: 475, total: 475 },
      { id: 'g4', domain: 'global', status: 'cooldown', enabled: true, remaining: 525, total: 525 }
    ]
  }, 'demo.example.com')
  assert.equal(snap.summary.totalAccounts, 7)
  assert.equal(snap.summary.healthyAccounts, 3)
  assert.ok(main.usageTooltip(snap, 'remaining').includes('号池健康 · 3 / 7 正常 · 4 冷却'))

  // Payloads without any per-account status still fall back to the reported summary.
  const legacy = normalizeUsagePayload({
    summary: { total_accounts: 2, healthy_accounts: 2 },
    accounts: [{ id: 'a' }, { id: 'b' }]
  }, 'test')
  assert.equal(legacy.summary.healthyAccounts, 2)
})

test('two refreshes persist activity for only the spending account', async () => {
  const originalFetch = globalThis.fetch
  let remaining = 90
  globalThis.fetch = async () => new Response(JSON.stringify({
    accounts: [{ id: 'a', remaining, total: 100 }, { id: 'b', remaining: 60, total: 100 }]
  }))
  try {
    const host = mockHost({
      settings: { endpointUrl: 'https://demo.example.com/usage', spendingWindowMinutes: 2 },
      secrets: { usageToken: 'test-token' }
    })
    const worker = await mountWorker(main, { host })
    try {
      const first = await worker.request('usage.refresh')
      assert.equal(first.snapshot?.summary.spendingAccounts, 0)
      assert.equal(first.spendingWindowMinutes, 5)
      remaining = 72
      const second = await worker.request('usage.refresh')
      assert.equal(second.snapshot?.summary.spendingAccounts, 1)
      assert.equal(second.snapshot?.accounts[0].isSpending, true)
      assert.equal(second.snapshot?.accounts[1].isSpending, false)
      const saved = host.data().storage.accountActivity as Record<string, { lastSpentDelta: number | null }>
      assert.equal(saved.a?.lastSpentDelta, 18)
      assert.equal(saved.b?.lastSpentDelta, null)
    } finally {
      await worker.deactivate()
    }
  } finally {
    globalThis.fetch = originalFetch
  }
})

test('reports unconfigured when endpoint or token is missing', async () => {
  const host = mockHost({
    settings: {
      endpointUrl: '',
      refreshIntervalSec: 120,
      displayMode: 'remaining',
      warningThresholdPercent: 20
    }
  })
  const worker = await mountWorker(main, { host })
  const state = await worker.request('usage.getState')
  assert.equal(state.status, 'unconfigured')
  assert.equal(state.hasToken, false)
  assert.deepEqual(worker.refusals, [])
  await worker.deactivate()
})

test('fetches usage with Bearer token, caches snapshot, and updates status bar', async () => {
  const originalFetch = globalThis.fetch
  const seenAuth: string[] = []
  globalThis.fetch = (async (_url: unknown, init?: RequestInit) => {
    const headers = new Headers(init?.headers)
    seenAuth.push(headers.get('Authorization') ?? '')
    return new Response(
      JSON.stringify({
        ok: true,
        fetched_at: 1797615863000,
        source: 'demo.example.com',
        accounts: [
          {
            id: 'acc00001',
            name: 'DemoAccount',
            domain: 'cn',
            status: 'healthy',
            enabled: true,
            remaining: 4138,
            total: 4900,
            checkin_today: true,
            checkin_streak: 14,
            keepalive_enabled: true
          }
        ]
      }),
      { status: 200, headers: { 'Content-Type': 'application/json' } }
    )
  }) as typeof fetch

  try {
    const host = mockHost({
      settings: {
        endpointUrl: 'https://demo.example.com/wb2api-usage',
        refreshIntervalSec: 120,
        displayMode: 'remaining',
        warningThresholdPercent: 20
      },
      secrets: {
        usageToken: 'test-secret-token'
      }
    })
    const worker = await mountWorker(main, { host })
    const refreshed = await worker.request('usage.refresh')
    assert.equal(refreshed.status, 'ready')
    assert.equal(refreshed.hasToken, true)
    assert.equal(refreshed.snapshot?.summary.remaining, 4138)
    assert.equal(refreshed.snapshot?.summary.remainingPercent, 84.4)
    assert.equal(seenAuth[seenAuth.length - 1], 'Bearer test-secret-token')
    assert.ok(host.data().storage.cachedSnapshot)
    assert.deepEqual(worker.refusals, [])
    await worker.deactivate()
  } finally {
    globalThis.fetch = originalFetch
  }
})

test('resolves the Orca user data folder on every desktop platform', () => {
  assert.equal(
    resolveOrcaUserDataDir('darwin', {}, '/Users/demo'),
    path.join('/Users/demo', 'Library', 'Application Support', 'orca')
  )
  assert.equal(
    resolveOrcaUserDataDir('win32', { APPDATA: 'C:\\Users\\demo\\AppData\\Roaming' }, 'C:\\Users\\demo'),
    path.join('C:\\Users\\demo\\AppData\\Roaming', 'orca')
  )
  assert.equal(
    resolveOrcaUserDataDir('linux', { XDG_CONFIG_HOME: '/home/demo/.config' }, '/home/demo'),
    path.join('/home/demo/.config', 'orca')
  )
  assert.equal(resolveOrcaUserDataDir('win32', {}, 'C:\\Users\\demo'), null)
  // Orca's own ORCA_USER_DATA_PATH wins when the host sets it (all platforms).
  assert.equal(
    resolveOrcaUserDataDir('darwin', { ORCA_USER_DATA_PATH: '/custom/orca' }, '/Users/demo'),
    '/custom/orca'
  )
})

test('builds the macOS osascript launch without a compiled helper', () => {
  const popupRoot = path.join('/opt', 'orca-wb2api-usage', 'popup')
  const launch = buildPopupLaunch(
    'darwin',
    popupRoot,
    { apiBase: 'http://127.0.0.1:43210', nonce: 'abc123', theme: 'dark', resident: true, hidden: true },
    () => true
  )
  assert.ok(launch)
  assert.equal(launch?.platform, 'darwin')
  assert.equal(launch?.command, '/usr/bin/osascript')
  assert.deepEqual(launch?.args, [
    '-l',
    'JavaScript',
    path.join(popupRoot, 'macos', 'wb2api-popup.jxa'),
    '--html',
    path.join(popupRoot, 'macos', 'popup.html'),
    '--api',
    'http://127.0.0.1:43210',
    '--nonce',
    'abc123',
    '--theme',
    'dark',
    '--resident',
    '--hidden'
  ])
  assert.equal(
    buildPopupLaunch(
      'darwin',
      popupRoot,
      { apiBase: 'http://127.0.0.1:1', nonce: 'n', theme: 'orca', resident: true, hidden: false },
      (filePath) => !filePath.endsWith('popup.html')
    ),
    null
  )
})

test('keeps the Windows WPF launch and declines unsupported platforms', () => {
  const popupRoot = path.join('C:\\plugins', 'orca-wb2api-usage', 'popup')
  const winLaunch = buildPopupLaunch(
    'win32',
    popupRoot,
    { apiBase: 'http://127.0.0.1:5000', nonce: 'nonce', theme: 'light', resident: true, hidden: false },
    () => true
  )
  assert.ok(winLaunch)
  assert.equal(winLaunch?.command, path.join(popupRoot, 'wb2api-popup.exe'))
  assert.deepEqual(winLaunch?.args, [
    '--api',
    'http://127.0.0.1:5000',
    '--nonce',
    'nonce',
    '--theme',
    'light',
    '--resident'
  ])
  assert.equal(
    buildPopupLaunch(
      'win32',
      popupRoot,
      { apiBase: 'http://127.0.0.1:5000', nonce: 'nonce', theme: 'light', resident: true, hidden: false },
      () => false
    ),
    null
  )
  assert.equal(
    buildPopupLaunch(
      'linux',
      popupRoot,
      { apiBase: 'http://127.0.0.1:5000', nonce: 'nonce', theme: 'light', resident: true, hidden: false },
      () => true
    ),
    null
  )
})
