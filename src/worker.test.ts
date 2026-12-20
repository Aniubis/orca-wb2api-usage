// Unit tests for src/worker.ts using Orca's mockHost and mountWorker.
import { assert, mockHost, mountWorker, test } from 'orca/testing'
import * as main from './worker'
import { normalizeUsagePayload } from './worker'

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
