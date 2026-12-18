/**
 * Converts the editor's ProseMirror JSON to GitHub-flavoured Markdown, the way the API reads a
 * document as Markdown (see the `markdown` section of `/v1/doc-schema.json`): headings 1–6,
 * quotes, bullet/ordered/task lists, code blocks with language, rules, hard breaks, images
 * (src, alt, title), tables with column alignment, bold, italic, strike, code, underline as
 * `<u>…</u>` and links (href, title). Used for "Copy as Markdown", size checks and export.
 */

export interface JSONMark {
  type: string
  attrs?: Record<string, unknown>
}

export interface JSONNode {
  type: string
  attrs?: Record<string, unknown>
  content?: JSONNode[]
  marks?: JSONMark[]
  text?: string
}

/** Marks open from outside in; code is innermost because its content is literal. */
const MARK_ORDER = ['link', 'bold', 'italic', 'strike', 'underline', 'code']

export function toMarkdown(doc: JSONNode): string {
  const blocks = (doc.content ?? []).map((node) => block(node, '')).filter((b) => b !== null) as string[]
  const text = blocks.join('\n\n')
  return text.length > 0 ? text + '\n' : ''
}

function block(node: JSONNode, indent: string): string | null {
  switch (node.type) {
    case 'paragraph':
      return escapeLineStart(inline(node.content))
    case 'heading': {
      const level = clamp(Number(node.attrs?.level ?? 1), 1, 6)
      return '#'.repeat(level) + ' ' + inline(node.content).replace(/\n/g, ' ')
    }
    case 'blockquote': {
      const inner = children(node, indent)
      return inner
        .split('\n')
        .map((line) => (line.length > 0 ? '> ' + line : '>'))
        .join('\n')
    }
    case 'bulletList':
      return list(node, () => '- ')
    case 'orderedList': {
      const start = Number(node.attrs?.start ?? 1)
      return list(node, (i) => `${start + i}. `)
    }
    case 'taskList':
      return list(node, (_, item) => (item.attrs?.checked ? '- [x] ' : '- [ ] '))
    case 'codeBlock': {
      const code = textOf(node)
      const longest = Math.max(2, ...Array.from(code.matchAll(/`+/g), (m) => m[0].length))
      const fence = '`'.repeat(longest + 1)
      const language = typeof node.attrs?.language === 'string' ? node.attrs.language : ''
      return `${fence}${language}\n${code}\n${fence}`
    }
    case 'horizontalRule':
      return '---'
    case 'table':
      return table(node)
    case 'image':
      return image(node)
    case 'ilEmbed': {
      const url = String(node.attrs?.url ?? '')
      const label = node.attrs?.label ? String(node.attrs.label) : ''
      if (!url) return null
      return label ? `[${escapeText(label)}](${url})` : `<${url}>`
    }
    default:
      // Unknown blocks keep their text.
      return node.content ? children(node, indent) : null
  }
}

function children(node: JSONNode, indent: string): string {
  return (node.content ?? [])
    .map((child) => block(child, indent))
    .filter((b) => b !== null)
    .join('\n\n')
}

function list(node: JSONNode, marker: (index: number, item: JSONNode) => string): string {
  const items = node.content ?? []
  const tight = items.every((item) => (item.content ?? []).length <= 1 || isTightItem(item))
  const rendered = items.map((item, i) => {
    const prefix = marker(i, item)
    const pad = ' '.repeat(prefix.length)
    const parts = (item.content ?? []).map((child) => block(child, '')).filter((b) => b !== null) as string[]
    const body = parts.join(tight ? '\n' : '\n\n')
    const lines = body.split('\n')
    return lines.map((line, j) => (j === 0 ? prefix + line : line.length > 0 ? pad + line : '')).join('\n')
  })
  return rendered.join(tight ? '\n' : '\n\n')
}

/** A list item with one paragraph followed only by nested lists stays tight. */
function isTightItem(item: JSONNode): boolean {
  const content = item.content ?? []
  return content[0]?.type === 'paragraph' && content.slice(1).every((c) => /List$/.test(c.type))
}

function table(node: JSONNode): string {
  const rows = node.content ?? []
  if (rows.length === 0) return ''
  const width = Math.max(...rows.map((r) => (r.content ?? []).length))
  const cellText = (cell: JSONNode | undefined) =>
    cell
      ? (cell.content ?? [])
          .map((child) => (child.type === 'paragraph' ? inline(child.content, true) : plain(child)))
          .join(' ')
          .replace(/\|/g, '\\|')
          .trim()
      : ''
  const first = rows[0].content ?? []
  const hasHeader = first.length > 0 && first.every((c) => c.type === 'tableHeader')
  // A table always gets a header row; one without gains an empty header row.
  const header = hasHeader ? first : []
  const body = hasHeader ? rows.slice(1) : rows
  const align = (i: number) => {
    const a = (first[i]?.attrs?.align as string | null | undefined) ?? null
    return a === 'left' ? ':---' : a === 'center' ? ':---:' : a === 'right' ? '---:' : '---'
  }
  const line = (cells: string[]) => '| ' + cells.join(' | ') + ' |'
  const out = [
    line(Array.from({ length: width }, (_, i) => cellText(header[i]))),
    line(Array.from({ length: width }, (_, i) => align(i))),
  ]
  for (const row of body) {
    const cells = row.content ?? []
    out.push(line(Array.from({ length: width }, (_, i) => cellText(cells[i]))))
  }
  return out.join('\n')
}

function image(node: JSONNode): string {
  const src = String(node.attrs?.src ?? '')
  const alt = node.attrs?.alt ? escapeText(String(node.attrs.alt)) : ''
  const title = node.attrs?.title ? ` "${String(node.attrs.title).replace(/"/g, '\\"')}"` : ''
  return `![${alt}](${src}${title})`
}

/** Inline content with marks as runs, so adjacent text with the same mark shares delimiters. */
function inline(content: JSONNode[] | undefined, inTable = false): string {
  if (!content) return ''
  let out = ''
  let open: JSONMark[] = []
  const close = (count: number) => {
    for (let i = 0; i < count; i++) out += closing(open.pop()!)
  }

  for (const node of content) {
    const wanted = sortMarks(node.type === 'text' ? node.marks ?? [] : [])
    // Keep the longest common prefix of open marks open.
    let keep = 0
    while (keep < open.length && keep < wanted.length && sameMark(open[keep], wanted[keep])) keep++
    close(open.length - keep)
    for (const mark of wanted.slice(keep)) {
      out += opening(mark)
      open.push(mark)
    }

    if (node.type === 'text') {
      const isCode = open.some((m) => m.type === 'code')
      out += isCode ? node.text ?? '' : escapeText(node.text ?? '')
    } else if (node.type === 'hardBreak') {
      out += inTable ? '<br>' : '\\\n'
    } else if (node.type === 'image') {
      out += image(node)
    } else if (node.content) {
      out += inline(node.content, inTable)
    }
  }
  close(open.length)
  open = []
  return out
}

function sortMarks(marks: JSONMark[]): JSONMark[] {
  return [...marks]
    .filter((m) => MARK_ORDER.includes(m.type))
    .sort((a, b) => MARK_ORDER.indexOf(a.type) - MARK_ORDER.indexOf(b.type))
}

function sameMark(a: JSONMark, b: JSONMark): boolean {
  if (a.type !== b.type) return false
  if (a.type !== 'link') return true
  return a.attrs?.href === b.attrs?.href && (a.attrs?.title ?? null) === (b.attrs?.title ?? null)
}

function opening(mark: JSONMark): string {
  switch (mark.type) {
    case 'bold':
      return '**'
    case 'italic':
      return '*'
    case 'strike':
      return '~~'
    case 'underline':
      return '<u>'
    case 'code':
      return '`'
    case 'link':
      return '['
    default:
      return ''
  }
}

function closing(mark: JSONMark): string {
  switch (mark.type) {
    case 'bold':
      return '**'
    case 'italic':
      return '*'
    case 'strike':
      return '~~'
    case 'underline':
      return '</u>'
    case 'code':
      return '`'
    case 'link': {
      const href = String(mark.attrs?.href ?? '')
      const title = mark.attrs?.title ? ` "${String(mark.attrs.title).replace(/"/g, '\\"')}"` : ''
      return `](${href}${title})`
    }
    default:
      return ''
  }
}

function escapeText(text: string): string {
  return text.replace(/([\\`*_[\]<>~])/g, '\\$1')
}

/** Escapes text at the start of a paragraph line that Markdown would read as structure. */
function escapeLineStart(text: string): string {
  return text
    .split('\n')
    .map((line) =>
      line
        .replace(/^(\s*)(#{1,6}\s)/, '$1\\$2')
        .replace(/^(\s*)([-+]\s)/, '$1\\$2')
        .replace(/^(\s*)(\d+)([.)]\s)/, '$1$2\\$3')
        .replace(/^(\s*)(>)/, '$1\\$2'),
    )
    .join('\n')
}

function textOf(node: JSONNode): string {
  if (node.type === 'text') return node.text ?? ''
  return (node.content ?? []).map(textOf).join('')
}

function plain(node: JSONNode): string {
  if (node.type === 'text') return node.text ?? ''
  if (node.type === 'hardBreak') return ' '
  return (node.content ?? []).map(plain).join(' ')
}

function clamp(n: number, min: number, max: number): number {
  return Number.isFinite(n) ? Math.min(max, Math.max(min, n)) : min
}

/** Plain text of a selection or fragment: blocks joined with a space (as `CommentAnchor` quotes are). */
export function plainText(doc: JSONNode): string {
  const blocks: string[] = []
  const walk = (node: JSONNode) => {
    if (node.type === 'text') return
    const inlineOnly = (node.content ?? []).every((c) => c.type === 'text' || c.type === 'hardBreak' || c.type === 'image')
    if (node.content && inlineOnly) blocks.push(plain(node))
    else (node.content ?? []).forEach(walk)
  }
  walk(doc)
  return blocks.filter((b) => b.length > 0).join(' ')
}
