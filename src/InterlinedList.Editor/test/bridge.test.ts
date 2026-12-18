import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as Y from 'yjs'
import { yXmlFragmentToProsemirrorJSON } from '@tiptap/y-tiptap'
import { EditorBridge } from '../src/bridge'
import { fromBase64, toBase64 } from '../src/base64'
import type { EditorMessage, HostChannel, HostMessage, Role } from '../src/protocol'
import { SCHEMA_VERSION } from '../src/schema-version'

/** Plays the app: records what the editor posts and lets the test send messages. */
class TestHost implements HostChannel {
  readonly sent: EditorMessage[] = []
  onPost: ((message: EditorMessage) => void) | null = null
  private handler: ((message: HostMessage) => void) | null = null

  post(message: EditorMessage): void {
    this.sent.push(message)
    this.onPost?.(message)
  }

  listen(handler: (message: HostMessage) => void): () => void {
    this.handler = handler
    return () => (this.handler = null)
  }

  send(message: HostMessage): void {
    this.handler?.(message)
  }

  of<T extends EditorMessage['type']>(type: T): Extract<EditorMessage, { type: T }>[] {
    return this.sent.filter((m) => m.type === type) as Extract<EditorMessage, { type: T }>[]
  }
}

function initialState(): string {
  const doc = new Y.Doc()
  const p = new Y.XmlElement('paragraph')
  const t = new Y.XmlText()
  p.insert(0, [t])
  doc.getXmlFragment('default').insert(0, [p])
  t.insert(0, 'Hello')
  return toBase64(Y.encodeStateAsUpdate(doc))
}

function open(state: string, role: Role = 'editor', name = 'Ada') {
  const host = new TestHost()
  // In the document, so ProseMirror can take focus (carets are published only while focused).
  const element = document.body.appendChild(document.createElement('div'))
  const bridge = new EditorBridge(host, { element, promptLink: () => 'example.com' })
  host.send({
    type: 'load',
    docId: 'd_1',
    state,
    watermark: '7',
    role,
    theme: 'light',
    locale: 'en-US',
    schemaVersion: SCHEMA_VERSION,
    user: { name, color: '#ff0000' },
  })
  return { host, bridge }
}

/** Relays local updates and awareness between two editors, the way the app and realtime do. */
function connect(a: ReturnType<typeof open>, b: ReturnType<typeof open>) {
  const relay = (from: TestHost, to: TestHost) => (m: EditorMessage) => {
    if (m.type === 'localUpdate') to.send({ type: 'applyRemoteUpdate', update: m.update })
    if (m.type === 'awareness') to.send({ type: 'applyAwareness', update: m.update })
    void from
  }
  a.host.onPost = relay(a.host, b.host)
  b.host.onPost = relay(b.host, a.host)
}

const json = (bridge: EditorBridge) => yXmlFragmentToProsemirrorJSON(bridge.ydoc!.getXmlFragment('default'))

describe('EditorBridge', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('says ready with the schema version and loaded with its Yjs client', () => {
    const { host, bridge } = open(initialState())
    expect(host.sent[0]).toEqual({ type: 'ready', schemaVersion: SCHEMA_VERSION })
    expect(host.of('loaded')[0]).toEqual({ type: 'loaded', docId: 'd_1', client: bridge.ydoc!.clientID })
    expect(bridge.editor!.getText()).toBe('Hello')
    bridge.dispose()
  })

  it('two documents converge through batched local updates', () => {
    const state = initialState()
    const a = open(state, 'editor', 'Ada')
    const b = open(state, 'editor', 'Grace')
    connect(a, b)

    a.bridge.editor!.chain().focus('end').insertContent(' world').run()
    b.bridge.editor!.chain().focus('start').insertContent('Oh, ').run()
    // Nothing goes out before the batch window closes.
    expect(a.host.of('localUpdate')).toHaveLength(0)
    vi.advanceTimersByTime(100)

    expect(a.host.of('localUpdate').length).toBeGreaterThan(0)
    expect(b.host.of('localUpdate').length).toBeGreaterThan(0)
    expect(a.bridge.editor!.getText()).toBe('Oh, Hello world')
    expect(b.bridge.editor!.getText()).toBe('Oh, Hello world')
    expect(json(a.bridge)).toEqual(json(b.bridge))

    // Typing several characters within 100 ms is one merged update.
    const before = a.host.of('localUpdate').length
    for (const ch of '!!!') a.bridge.editor!.chain().focus('end').insertContent(ch).run()
    vi.advanceTimersByTime(100)
    expect(a.host.of('localUpdate').length).toBe(before + 1)
    expect(b.bridge.editor!.getText()).toBe('Oh, Hello world!!!')

    // Status reflects the batch.
    expect(a.host.of('status').map((s) => s.state)).toContain('saving')
    expect(a.host.of('status').at(-1)!.state).toBe('saved')
    a.bridge.dispose()
    b.bridge.dispose()
  })

  it('applies remote updates the app forwards', () => {
    const state = initialState()
    const { host, bridge } = open(state)
    const other = new Y.Doc()
    Y.applyUpdate(other, fromBase64(state))
    const updates: Uint8Array[] = []
    other.on('update', (u: Uint8Array) => updates.push(u))
    const text = (other.getXmlFragment('default').get(0) as Y.XmlElement).get(0) as Y.XmlText
    text.insert(5, ' from the web')
    host.send({ type: 'applyRemoteUpdate', update: toBase64(updates[0]) })
    expect(bridge.editor!.getText()).toBe('Hello from the web')
    // Remote changes are not echoed back.
    vi.advanceTimersByTime(200)
    expect(host.of('localUpdate')).toHaveLength(0)
    bridge.dispose()
  })

  it('is read-only for viewers and lets commenters quote', () => {
    const viewer = open(initialState(), 'viewer')
    expect(viewer.bridge.editor!.isEditable).toBe(false)
    expect(viewer.bridge.exec('bold')).toBe(false)
    expect(viewer.bridge.exec('comment')).toBe(false)
    viewer.bridge.dispose()

    const commenter = open(initialState(), 'commenter')
    expect(commenter.bridge.editor!.isEditable).toBe(false)
    commenter.bridge.editor!.commands.setTextSelection({ from: 1, to: 6 })
    expect(commenter.bridge.exec('comment')).toBe(true)
    expect(commenter.host.of('commentQuote').at(-1)).toEqual({ type: 'commentQuote', quote: 'Hello' })
    expect(commenter.host.of('selectionChanged').at(-1)).toEqual({ type: 'selectionChanged', text: 'Hello', hasSelection: true })
    vi.advanceTimersByTime(200)
    expect(commenter.host.of('localUpdate')).toHaveLength(0)
    commenter.bridge.dispose()
  })

  it('caps comment quotes at 500 characters', () => {
    const { host, bridge } = open(initialState())
    bridge.editor!.chain().focus('end').insertContent('x'.repeat(800)).run()
    bridge.editor!.commands.selectAll()
    host.send({ type: 'getSelection' })
    expect(host.of('commentQuote').at(-1)!.quote).toHaveLength(500)
    bridge.dispose()
  })

  it('returns Markdown on request and runs toolbar commands', () => {
    const { host, bridge } = open(initialState())
    bridge.editor!.commands.setTextSelection({ from: 1, to: 6 })
    host.send({ type: 'exec', command: 'bold' })
    host.send({ type: 'exec', command: 'link', args: { href: 'example.com' } })
    host.send({ type: 'getMarkdown' })
    expect(host.of('markdown').at(-1)!.text).toBe('[**Hello**](https://example.com)\n')
    host.send({ type: 'insertImage', src: 'https://cdn/x.png', alt: 'Pic' })
    host.send({ type: 'getMarkdown' })
    expect(host.of('markdown').at(-1)!.text).toContain('![Pic](https://cdn/x.png)')
    bridge.dispose()
  })

  it('publishes awareness at most once a second and shows peers', () => {
    const state = initialState()
    const a = open(state, 'editor', 'Ada')
    const b = open(state, 'editor', 'Grace')
    connect(a, b)
    a.host.sent.length = 0

    // Move the caret every 50 ms for 2 s.
    for (let i = 0; i < 40; i++) {
      a.bridge.editor!.chain().focus().setTextSelection((i % 5) + 1).run()
      vi.advanceTimersByTime(50)
    }
    vi.advanceTimersByTime(1000)
    const published = a.host.of('awareness')
    expect(published.length).toBeGreaterThan(0)
    expect(published.length).toBeLessThanOrEqual(4)
    expect(published.every((m) => m.client === a.bridge.ydoc!.clientID)).toBe(true)

    // Grace's editor knows Ada (name and colour from awareness).
    const peer = b.bridge.awareness!.getStates().get(a.bridge.ydoc!.clientID) as { user?: { name: string } }
    expect(peer.user?.name).toBe('Ada')

    // Closing removes Ada's state for everyone.
    a.host.send({ type: 'close' })
    expect(b.bridge.awareness!.getStates().has(a.bridge.ydoc!.clientID)).toBe(false)
    a.bridge.dispose()
    b.bridge.dispose()
  })

  it('reports the Markdown size for the 2 MB warning', () => {
    const { host, bridge } = open(initialState())
    bridge.editor!.chain().focus('end').insertContent(' there').run()
    vi.advanceTimersByTime(2100)
    const sized = host.of('status').filter((s) => s.bytes !== undefined)
    expect(sized.at(-1)!.bytes).toBe('Hello there\n'.length)
    bridge.dispose()
  })
})
