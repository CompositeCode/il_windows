import * as Y from 'yjs'
import * as encoding from 'lib0/encoding'

/** `POST /v1/documents/{id}/updates` accepts at most 256 KB per update. */
export const MAX_UPDATE_BYTES = 256 * 1024

/** How long local updates are collected before they are merged and handed to the app. */
export const BATCH_DELAY_MS = 100

/**
 * The largest content run (UTF-16 code units or array entries) put in one struct when an
 * update has to be split. 64 Ki units encode to at most 192 KiB of UTF-8, which leaves room
 * for the struct headers under {@link MAX_UPDATE_BYTES}.
 */
const MAX_PIECE_LENGTH = 64 * 1024

export interface Timers {
  setTimeout(handler: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  now(): number
}

export const realTimers: Timers = {
  setTimeout: (handler, ms) => globalThis.setTimeout(handler, ms),
  clearTimeout: (handle) => globalThis.clearTimeout(handle as ReturnType<typeof setTimeout>),
  now: () => Date.now(),
}

/**
 * Collects local Yjs updates for ~100 ms, merges them with `Y.mergeUpdates` (v1) and sends
 * the result in pieces of at most {@link MAX_UPDATE_BYTES} (spec §5.7).
 */
export class UpdateBatcher {
  private pending: Uint8Array[] = []
  private timer: unknown = null

  constructor(
    private readonly send: (update: Uint8Array) => void,
    private readonly options: {
      delayMs?: number
      maxBytes?: number
      timers?: Timers
      onPendingChange?: (pending: boolean) => void
    } = {},
  ) {}

  get hasPending(): boolean {
    return this.pending.length > 0
  }

  push(update: Uint8Array): void {
    const wasEmpty = this.pending.length === 0
    this.pending.push(update)
    if (wasEmpty) this.options.onPendingChange?.(true)
    if (this.timer === null) {
      const timers = this.options.timers ?? realTimers
      this.timer = timers.setTimeout(() => {
        this.timer = null
        this.flush()
      }, this.options.delayMs ?? BATCH_DELAY_MS)
    }
  }

  /** Sends everything collected so far, now. */
  flush(): void {
    if (this.timer !== null) {
      ;(this.options.timers ?? realTimers).clearTimeout(this.timer)
      this.timer = null
    }
    if (this.pending.length === 0) return
    const batch = this.pending
    this.pending = []
    const merged = batch.length === 1 ? batch[0] : Y.mergeUpdates(batch)
    for (const piece of splitUpdate(merged, this.options.maxBytes ?? MAX_UPDATE_BYTES)) this.send(piece)
    this.options.onPendingChange?.(false)
  }

  dispose(): void {
    if (this.timer !== null) (this.options.timers ?? realTimers).clearTimeout(this.timer)
    this.timer = null
    this.pending = []
  }
}

type Struct = Y.Item | Y.GC | Y.Skip

/**
 * Splits a v1 update into updates of at most `maxBytes` each. Applying every piece (in any
 * order — Yjs holds back structs whose dependencies haven't arrived) gives the same document
 * as applying the original. Struct runs longer than {@link MAX_PIECE_LENGTH} are cut into
 * several structs; the delete set travels in its own piece.
 */
export function splitUpdate(update: Uint8Array, maxBytes: number = MAX_UPDATE_BYTES): Uint8Array[] {
  if (update.byteLength <= maxBytes) return [update]

  const { structs } = Y.decodeUpdate(update)
  const pieces: Struct[] = []
  for (const struct of structs as Struct[]) pieces.push(...cutStruct(struct))

  const result: Uint8Array[] = []
  // Room for the update header, one client header per piece and the empty delete set.
  const budget = maxBytes - 64
  let chunk: Struct[] = []
  let chunkBytes = 0
  for (const piece of pieces) {
    const size = encodeStructs([piece]).byteLength
    if (chunk.length > 0 && chunkBytes + size > budget) {
      result.push(encodeStructs(chunk))
      chunk = []
      chunkBytes = 0
    }
    chunk.push(piece)
    chunkBytes += size
  }
  if (chunk.length > 0) result.push(encodeStructs(chunk))

  // Everything the original deleted: the update minus every struct it carries. (Not
  // encodeStateVectorFromUpdate: it reports 0 for a client whose structs don't start at 0.)
  const covered = new Map<number, number>()
  for (const s of structs as Struct[]) {
    const end = s.id.clock + s.length
    if ((covered.get(s.id.client) ?? 0) < end) covered.set(s.id.client, end)
  }
  const deletes = Y.diffUpdate(update, Y.encodeStateVector(covered))
  if (hasDeletes(deletes)) result.push(deletes)
  return result
}

/** Cuts an item whose content is longer than {@link MAX_PIECE_LENGTH} into several items. */
function cutStruct(struct: Struct): Struct[] {
  if (!(struct instanceof Y.Item) || struct.length <= MAX_PIECE_LENGTH || !struct.content.isCountable()) return [struct]
  const result: Struct[] = []
  const { client, clock } = struct.id
  let rest = struct.content.copy()
  let offset = 0
  while (rest.getLength() > 0) {
    let take = Math.min(MAX_PIECE_LENGTH, rest.getLength())
    if (rest instanceof Y.ContentString && take < rest.getLength()) {
      // Don't cut a surrogate pair in half.
      const code = rest.str.charCodeAt(take - 1)
      if (code >= 0xd800 && code <= 0xdbff) take -= 1
    }
    const tail = take < rest.getLength() ? rest.splice(take) : null
    const origin = offset === 0 ? struct.origin : Y.createID(client, clock + offset - 1)
    result.push(
      new Y.Item(Y.createID(client, clock + offset), null, origin, null, struct.rightOrigin, struct.parent, struct.parentSub, rest),
    )
    offset += rest.getLength()
    if (tail === null) break
    rest = tail
  }
  return result
}

/** Encodes structs (grouped by client, each group contiguous) as a v1 update with no deletes. */
function encodeStructs(structs: Struct[]): Uint8Array {
  const groups: Struct[][] = []
  for (const s of structs) {
    const last = groups[groups.length - 1]
    if (last && last[0].id.client === s.id.client) last.push(s)
    else groups.push([s])
  }
  const encoder = new Y.UpdateEncoderV1()
  encoding.writeVarUint(encoder.restEncoder, groups.length)
  for (const group of groups) {
    encoding.writeVarUint(encoder.restEncoder, group.length)
    encoder.writeClient(group[0].id.client)
    encoding.writeVarUint(encoder.restEncoder, group[0].id.clock)
    for (const s of group) s.write(encoder, 0)
  }
  encoding.writeVarUint(encoder.restEncoder, 0) // empty delete set
  return encoder.toUint8Array()
}

function hasDeletes(update: Uint8Array): boolean {
  const { ds } = Y.decodeUpdate(update)
  return ds.clients.size > 0
}
