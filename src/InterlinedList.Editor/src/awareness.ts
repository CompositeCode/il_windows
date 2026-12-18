import { realTimers, type Timers } from './updates'

/** The realtime cap is 120 publishes a minute per user, so awareness goes out at most once a second. */
export const AWARENESS_INTERVAL_MS = 1000

/**
 * Publishes at most once per interval: the first request goes out at once, later ones are
 * folded into a single trailing publish that encodes the state current at that moment.
 */
export class AwarenessThrottle {
  private last = Number.NEGATIVE_INFINITY
  private timer: unknown = null

  constructor(
    private readonly publish: () => void,
    private readonly intervalMs: number = AWARENESS_INTERVAL_MS,
    private readonly timers: Timers = realTimers,
  ) {}

  request(): void {
    if (this.timer !== null) return
    const wait = this.last + this.intervalMs - this.timers.now()
    if (wait <= 0) {
      this.fire()
      return
    }
    this.timer = this.timers.setTimeout(() => {
      this.timer = null
      this.fire()
    }, wait)
  }

  /** Publishes now regardless of the interval (used when leaving, to remove our state). */
  flushNow(): void {
    this.cancel()
    this.fire()
  }

  cancel(): void {
    if (this.timer !== null) this.timers.clearTimeout(this.timer)
    this.timer = null
  }

  private fire(): void {
    this.last = this.timers.now()
    this.publish()
  }
}
