import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as Y from 'yjs'
import { MAX_UPDATE_BYTES, splitUpdate, UpdateBatcher } from '../src/updates'

const fakeTimers = () => ({
  setTimeout: (h: () => void, ms: number) => setTimeout(h, ms),
  clearTimeout: (t: unknown) => clearTimeout(t as ReturnType<typeof setTimeout>),
  now: () => Date.now(),
})

function paragraph(doc: Y.Doc, text: string, index = doc.getXmlFragment('default').length): Y.XmlText {
  const p = new Y.XmlElement('paragraph')
  const t = new Y.XmlText()
  p.insert(0, [t])
  doc.getXmlFragment('default').insert(index, [p])
  t.insert(0, text)
  return t
}

function capture(doc: Y.Doc): Uint8Array[] {
  const updates: Uint8Array[] = []
  doc.on('update', (u: Uint8Array) => updates.push(u))
  return updates
}

const fragmentOf = (doc: Y.Doc) => doc.getXmlFragment('default').toString()

describe('UpdateBatcher', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('merges updates made within 100 ms into one', () => {
    const sent: Uint8Array[] = []
    const batcher = new UpdateBatcher((u) => sent.push(u), { timers: fakeTimers() })
    const doc = new Y.Doc()
    doc.on('update', (u: Uint8Array) => batcher.push(u))
    const text = paragraph(doc, 'a')
    for (const ch of 'bcdefg') text.insert(text.length, ch)

    vi.advanceTimersByTime(99)
    expect(sent).toHaveLength(0)
    vi.advanceTimersByTime(1)
    expect(sent).toHaveLength(1)

    const copy = new Y.Doc()
    Y.applyUpdate(copy, sent[0])
    expect(fragmentOf(copy)).toBe('<paragraph>abcdefg</paragraph>')
  })

  it('reports pending and flushed', () => {
    const states: boolean[] = []
    const batcher = new UpdateBatcher(() => {}, { timers: fakeTimers(), onPendingChange: (p) => states.push(p) })
    const doc = new Y.Doc()
    doc.on('update', (u: Uint8Array) => batcher.push(u))
    paragraph(doc, 'x')
    paragraph(doc, 'y')
    vi.advanceTimersByTime(100)
    expect(states).toEqual([true, false])
  })

  it('splits a batch larger than 256 KB into pieces that converge', () => {
    const sent: Uint8Array[] = []
    const batcher = new UpdateBatcher((u) => sent.push(u), { timers: fakeTimers() })
    const a = new Y.Doc()
    const b = new Y.Doc()
    // Start in sync.
    paragraph(a, 'start')
    Y.applyUpdate(b, Y.encodeStateAsUpdate(a))

    a.on('update', (u: Uint8Array) => batcher.push(u))
    const big = 'Lorem ipsum dolor sit amet, consectetur adipiscing elit. '.repeat(12_000) // ~684 KB
    paragraph(a, big)
    for (let i = 0; i < 300; i++) paragraph(a, `line ${i} ` + 'x'.repeat(200))
    // Deletes in the same batch travel too.
    a.getXmlFragment('default').delete(0, 1)
    vi.advanceTimersByTime(100)

    expect(sent.length).toBeGreaterThan(2)
    for (const piece of sent) expect(piece.byteLength).toBeLessThanOrEqual(MAX_UPDATE_BYTES)
    for (const piece of [...sent].reverse()) Y.applyUpdate(b, piece) // any order converges
    expect(fragmentOf(b)).toBe(fragmentOf(a))
  })
})

describe('splitUpdate', () => {
  it('returns small updates unchanged', () => {
    const doc = new Y.Doc()
    const updates = capture(doc)
    paragraph(doc, 'hello')
    expect(splitUpdate(updates[0])).toEqual([updates[0]])
  })

  it('cuts one huge text insert without breaking surrogate pairs', () => {
    const doc = new Y.Doc()
    const updates = capture(doc)
    paragraph(doc, '😀'.repeat(150_000) + 'é'.repeat(100_000)) // one struct, ~800 KB
    const update = updates.reduce((acc, u) => Y.mergeUpdates([acc, u]))
    expect(update.byteLength).toBeGreaterThan(MAX_UPDATE_BYTES)

    const pieces = splitUpdate(update, MAX_UPDATE_BYTES)
    expect(pieces.length).toBeGreaterThan(1)
    for (const piece of pieces) expect(piece.byteLength).toBeLessThanOrEqual(MAX_UPDATE_BYTES)

    const copy = new Y.Doc()
    for (const piece of pieces) Y.applyUpdate(copy, piece)
    expect(fragmentOf(copy)).toBe(fragmentOf(doc))
  })

  it('respects a smaller limit with many small structs', () => {
    const doc = new Y.Doc()
    const updates = capture(doc)
    for (let i = 0; i < 2_000; i++) paragraph(doc, `paragraph number ${i}`)
    const merged = Y.mergeUpdates(updates)
    const pieces = splitUpdate(merged, 8 * 1024)
    for (const piece of pieces) expect(piece.byteLength).toBeLessThanOrEqual(8 * 1024)
    const copy = new Y.Doc()
    for (const piece of pieces) Y.applyUpdate(copy, piece)
    expect(fragmentOf(copy)).toBe(fragmentOf(doc))
  })
})
