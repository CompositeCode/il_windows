import { Editor } from '@tiptap/core'
import Collaboration from '@tiptap/extension-collaboration'
import CollaborationCaret from '@tiptap/extension-collaboration-caret'
import * as Y from 'yjs'
import { Awareness, applyAwarenessUpdate, encodeAwarenessUpdate, removeAwarenessStates } from 'y-protocols/awareness'
import { AwarenessThrottle, AWARENESS_INTERVAL_MS } from './awareness'
import { fromBase64, toBase64, utf8Length } from './base64'
import { isEditCommand, runCommand, shortcutsExtension } from './commands'
import { toMarkdown } from './markdown'
import {
  MAX_QUOTE_LENGTH,
  type EditorMessage,
  type HostChannel,
  type HostMessage,
  type Role,
  type SaveState,
  type Theme,
} from './protocol'
import { schemaExtensions } from './schema'
import { SCHEMA_VERSION } from './schema-version'
import { BATCH_DELAY_MS, MAX_UPDATE_BYTES, realTimers, UpdateBatcher, type Timers } from './updates'

/** Transaction origin for everything that came from the app (remote updates, loaded state). */
export const REMOTE = Symbol('il-remote')

/** How often the Markdown size is recomputed for the 2 MB warning while the document changes. */
const SIZE_INTERVAL_MS = 2000

export interface BridgeOptions {
  /** Where the editor mounts. */
  element: HTMLElement
  timers?: Timers
  batchDelayMs?: number
  maxUpdateBytes?: number
  awarenessIntervalMs?: number
  /** Asks for a link URL (Ctrl+K, toolbar). Defaults to `window.prompt`. */
  promptLink?: (current: string) => string | null
  /** Called after each (re)load, e.g. to rebuild the toolbar. */
  onEditor?: (editor: Editor, bridge: EditorBridge) => void
}

/**
 * The editor side of the WebView2 bridge (spec §5.7): loads the Yjs state the app fetched,
 * binds Tiptap to `XmlFragment("default")`, sends local updates (batched, merged, split) and
 * awareness (throttled), and applies what the app forwards from realtime.
 */
export class EditorBridge {
  editor: Editor | null = null
  ydoc: Y.Doc | null = null
  awareness: Awareness | null = null
  docId: string | null = null
  role: Role = 'viewer'
  showToolbar = true

  private batcher: UpdateBatcher | null = null
  private throttle: AwarenessThrottle | null = null
  private readonly seenClients = new Set<number>()
  private readonly timers: Timers
  private readonly unlisten: () => void
  private lastSelection = ''
  private saveState: SaveState = 'saved'
  private sizeTimer: unknown = null
  private lastSize = -1

  constructor(
    private readonly channel: HostChannel,
    private readonly options: BridgeOptions,
  ) {
    this.timers = options.timers ?? realTimers
    this.unlisten = channel.listen((message) => this.handle(message))
    this.post({ type: 'ready', schemaVersion: SCHEMA_VERSION })
  }

  get editable(): boolean {
    return this.role === 'editor' || this.role === 'manager' || this.role === 'owner'
  }

  /** Commenters can select text and comment, but not edit. */
  get canComment(): boolean {
    return this.role !== 'viewer'
  }

  handle(message: HostMessage): void {
    try {
      switch (message.type) {
        case 'load':
          this.load(message)
          break
        case 'applyRemoteUpdate':
          if (this.ydoc) Y.applyUpdate(this.ydoc, fromBase64(message.update), REMOTE)
          this.scheduleSize()
          break
        case 'applyAwareness':
          this.applyAwareness(message.update)
          break
        case 'setTheme':
          this.setTheme(message.theme)
          break
        case 'insertImage':
          if (this.editor && this.editable)
            this.editor.chain().focus().setImage({ src: message.src, alt: message.alt ?? '', title: message.title }).run()
          break
        case 'exec':
          this.exec(message.command, message.args)
          break
        case 'getSelection':
          this.post({ type: 'commentQuote', quote: this.selectionText() })
          break
        case 'getMarkdown':
          this.post({ type: 'markdown', text: this.markdown() })
          break
        case 'close':
          this.close()
          break
      }
    } catch (e) {
      this.post({ type: 'error', message: e instanceof Error ? e.message : String(e) })
    }
  }

  /** Runs a toolbar/CommandBar command. */
  exec(command: string, args?: Record<string, unknown>): boolean {
    if (!this.editor) return false
    if (command === 'comment') {
      if (!this.canComment) return false
      this.post({ type: 'commentQuote', quote: this.selectionText() })
      return true
    }
    if (command === 'insertImage') {
      if (!this.editable) return false
      this.post({ type: 'requestImageUpload' })
      return true
    }
    if (isEditCommand(command) && !this.editable) return false
    if (command === 'link' && (args === undefined || !('href' in args))) {
      this.askLink()
      return true
    }
    return runCommand(this.editor, command, args)
  }

  markdown(): string {
    return this.editor ? toMarkdown(this.editor.getJSON()) : ''
  }

  selectionText(): string {
    if (!this.editor) return ''
    const { from, to, empty } = this.editor.state.selection
    if (empty) return ''
    const text = this.editor.state.doc.textBetween(from, to, ' ', ' ').replace(/\s+/g, ' ').trim()
    return text.slice(0, MAX_QUOTE_LENGTH)
  }

  dispose(): void {
    this.teardown()
    this.unlisten()
  }

  // ── Loading ──

  private load(message: Extract<HostMessage, { type: 'load' }>): void {
    this.teardown()
    this.docId = message.docId
    this.role = message.role
    this.showToolbar = message.showToolbar !== false
    this.setTheme(message.theme)
    document.documentElement.lang = message.locale || 'en'

    const ydoc = new Y.Doc()
    const state = fromBase64(message.state)
    if (state.byteLength > 0) Y.applyUpdate(ydoc, state, REMOTE)
    const awareness = new Awareness(ydoc)
    this.ydoc = ydoc
    this.awareness = awareness
    this.seenClients.clear()

    this.batcher = new UpdateBatcher((update) => this.post({ type: 'localUpdate', update: toBase64(update) }), {
      delayMs: this.options.batchDelayMs ?? BATCH_DELAY_MS,
      maxBytes: this.options.maxUpdateBytes ?? MAX_UPDATE_BYTES,
      timers: this.timers,
      onPendingChange: (pending) => this.setSaveState(pending ? 'saving' : 'saved'),
    })
    ydoc.on('update', (update: Uint8Array, origin: unknown) => {
      if (origin === REMOTE) return
      // Viewers and commenters never write; anything local is a rendering artefact.
      if (!this.editable) return
      this.batcher?.push(update)
      this.scheduleSize()
    })

    this.throttle = new AwarenessThrottle(
      () => this.publishAwareness(),
      this.options.awarenessIntervalMs ?? AWARENESS_INTERVAL_MS,
      this.timers,
    )
    awareness.on('update', (changes: { added: number[]; updated: number[]; removed: number[] }, origin: unknown) => {
      if (origin === REMOTE) {
        const unseen = changes.added.filter((id) => id !== ydoc.clientID && !this.seenClients.has(id))
        for (const id of [...changes.added, ...changes.updated]) if (id !== ydoc.clientID) this.seenClients.add(id)
        // A new peer: tell it about us.
        if (unseen.length > 0) this.throttle?.request()
        return
      }
      const mine = [...changes.added, ...changes.updated, ...changes.removed].includes(ydoc.clientID)
      if (mine) this.throttle?.request()
    })

    const user = message.user ?? { name: 'Me', color: '#3b82f6' }
    const editor = new Editor({
      element: this.options.element,
      editable: this.editable,
      extensions: [
        ...schemaExtensions(),
        Collaboration.configure({ document: ydoc, field: 'default' }),
        CollaborationCaret.configure({ provider: { awareness }, user }),
        shortcutsExtension({
          editable: () => this.editable,
          askLink: () => this.askLink(),
          host: (action) => this.post({ type: 'shortcut', action }),
        }),
      ],
      editorProps: {
        attributes: { class: 'il-doc', spellcheck: 'true', 'aria-multiline': 'true', role: 'textbox' },
        handlePaste: (_view, event) => this.takeImageFiles(event.clipboardData?.files),
        handleDrop: (_view, event) => this.takeImageFiles((event as DragEvent).dataTransfer?.files),
        handleClick: (_view, _pos, event) => {
          const anchor = (event.target as HTMLElement | null)?.closest?.('a')
          if (anchor && (event.ctrlKey || event.metaKey || !this.editable)) {
            const href = anchor.getAttribute('href')
            if (href) this.post({ type: 'openLink', href })
            event.preventDefault()
            return true
          }
          return false
        },
      },
    })
    editor.on('selectionUpdate', () => this.reportSelection())
    this.editor = editor
    this.post({ type: 'loaded', docId: message.docId, client: ydoc.clientID })
    this.options.onEditor?.(editor, this)
    this.scheduleSize()
  }

  private teardown(): void {
    this.batcher?.flush()
    this.batcher?.dispose()
    this.batcher = null
    this.throttle?.cancel()
    this.throttle = null
    if (this.sizeTimer !== null) this.timers.clearTimeout(this.sizeTimer)
    this.sizeTimer = null
    this.editor?.destroy()
    this.editor = null
    this.awareness?.destroy()
    this.awareness = null
    this.ydoc?.destroy()
    this.ydoc = null
    this.lastSelection = ''
  }

  /** Leaving the document: send what's pending and remove our caret for everyone. */
  private close(): void {
    this.batcher?.flush()
    if (this.awareness && this.ydoc) {
      removeAwarenessStates(this.awareness, [this.ydoc.clientID], 'local')
      this.throttle?.flushNow()
    }
  }

  // ── Awareness ──

  private applyAwareness(update: string): void {
    if (!this.awareness) return
    applyAwarenessUpdate(this.awareness, fromBase64(update), REMOTE)
  }

  private publishAwareness(): void {
    if (!this.awareness || !this.ydoc) return
    const client = this.ydoc.clientID
    const update = encodeAwarenessUpdate(this.awareness, [client])
    this.post({ type: 'awareness', update: toBase64(update), client })
  }

  // ── Helpers ──

  private askLink(): void {
    if (!this.editor || !this.editable) return
    const current = (this.editor.getAttributes('link').href as string | undefined) ?? ''
    const prompt = this.options.promptLink ?? ((value: string) => window.prompt('Link address', value))
    const href = prompt(current)
    if (href === null) return
    runCommand(this.editor, 'link', { href })
  }

  private takeImageFiles(files: FileList | undefined | null): boolean {
    if (!this.editable || !files || files.length === 0) return false
    const images = Array.from(files).filter((f) => f.type.startsWith('image/'))
    if (images.length === 0) return false
    for (const file of images) {
      const reader = new FileReader()
      reader.onload = () => {
        const result = String(reader.result ?? '')
        const data = result.includes(',') ? result.slice(result.indexOf(',') + 1) : result
        this.post({ type: 'requestImageUpload', name: file.name, contentType: file.type, data })
      }
      reader.readAsDataURL(file)
    }
    return true
  }

  private reportSelection(): void {
    const text = this.selectionText()
    if (text === this.lastSelection) return
    this.lastSelection = text
    this.post({ type: 'selectionChanged', text, hasSelection: text.length > 0 })
  }

  private setSaveState(state: SaveState): void {
    this.saveState = state
    this.post({ type: 'status', state, bytes: this.lastSize >= 0 ? this.lastSize : undefined })
  }

  /** Recomputes the Markdown size at most every couple of seconds (2 MB limit, warning at 90 %). */
  private scheduleSize(): void {
    if (this.sizeTimer !== null) return
    this.sizeTimer = this.timers.setTimeout(() => {
      this.sizeTimer = null
      if (!this.editor) return
      const bytes = utf8Length(this.markdown())
      if (bytes === this.lastSize) return
      this.lastSize = bytes
      this.post({ type: 'status', state: this.saveState, bytes })
    }, SIZE_INTERVAL_MS)
  }

  private setTheme(theme: Theme): void {
    document.documentElement.dataset.theme = theme === 'dark' ? 'dark' : 'light'
  }

  private post(message: EditorMessage): void {
    this.channel.post(message)
  }
}
