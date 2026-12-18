import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AwarenessThrottle } from '../src/awareness'

const timers = () => ({
  setTimeout: (h: () => void, ms: number) => setTimeout(h, ms),
  clearTimeout: (t: unknown) => clearTimeout(t as ReturnType<typeof setTimeout>),
  now: () => Date.now(),
})

describe('AwarenessThrottle', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('publishes at once, then at most once a second', () => {
    const times: number[] = []
    const start = Date.now()
    const throttle = new AwarenessThrottle(() => times.push(Date.now() - start), 1000, timers())

    // A caret moving every 50 ms for 3.5 s.
    for (let t = 0; t <= 3500; t += 50) {
      throttle.request()
      vi.advanceTimersByTime(50)
    }
    vi.advanceTimersByTime(1000)

    expect(times[0]).toBe(0)
    for (let i = 1; i < times.length; i++) expect(times[i] - times[i - 1]).toBeGreaterThanOrEqual(1000)
    expect(times.length).toBeLessThanOrEqual(5)
    // The last change still goes out (trailing publish).
    expect(times[times.length - 1]).toBeGreaterThanOrEqual(3500)
  })

  it('flushNow publishes immediately and cancels the trailing publish', () => {
    let count = 0
    const throttle = new AwarenessThrottle(() => count++, 1000, timers())
    throttle.request()
    throttle.request()
    expect(count).toBe(1)
    throttle.flushNow()
    expect(count).toBe(2)
    vi.advanceTimersByTime(2000)
    expect(count).toBe(2)
  })
})
