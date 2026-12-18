import './styles.css'
import { EditorBridge } from './bridge'
import { webViewChannel } from './protocol'
import { mountToolbar } from './toolbar'

const element = document.getElementById('editor')!
const toolbar = document.getElementById('toolbar')!
let unmountToolbar: (() => void) | null = null

const bridge = new EditorBridge(webViewChannel(), {
  element,
  onEditor: (editor, b) => {
    unmountToolbar?.()
    unmountToolbar = mountToolbar(toolbar, editor, b)
  },
})

// Leaving the page (window closing): remove our caret for others.
window.addEventListener('pagehide', () => bridge.handle({ type: 'close' }))
