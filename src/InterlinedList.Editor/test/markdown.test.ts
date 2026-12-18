import { Editor } from '@tiptap/core'
import { describe, expect, it } from 'vitest'
import { plainText, toMarkdown, type JSONNode } from '../src/markdown'
import { schemaExtensions } from '../src/schema'

const text = (t: string, marks?: JSONNode['marks']): JSONNode => ({ type: 'text', text: t, marks })
const p = (...content: JSONNode[]): JSONNode => ({ type: 'paragraph', content })

describe('toMarkdown', () => {
  it('writes GFM for every block the schema keeps', () => {
    const doc: JSONNode = {
      type: 'doc',
      content: [
        { type: 'heading', attrs: { level: 2 }, content: [text('Plan')] },
        p(
          text('Some '),
          text('bold', [{ type: 'bold' }]),
          text(' and '),
          text('both', [{ type: 'bold' }, { type: 'italic' }]),
          text(', '),
          text('struck', [{ type: 'strike' }]),
          text(', '),
          text('under', [{ type: 'underline' }]),
          text(', '),
          text('a*b', [{ type: 'code' }]),
          text(' and a '),
          text('link', [{ type: 'link', attrs: { href: 'https://example.com', title: 'Ex' } }]),
          text('.'),
        ),
        {
          type: 'bulletList',
          content: [
            { type: 'listItem', content: [p(text('one'))] },
            {
              type: 'listItem',
              content: [p(text('two')), { type: 'bulletList', content: [{ type: 'listItem', content: [p(text('nested'))] }] }],
            },
          ],
        },
        {
          type: 'orderedList',
          attrs: { start: 3 },
          content: [
            { type: 'listItem', content: [p(text('three'))] },
            { type: 'listItem', content: [p(text('four'))] },
          ],
        },
        {
          type: 'taskList',
          content: [
            { type: 'taskItem', attrs: { checked: true }, content: [p(text('done'))] },
            { type: 'taskItem', attrs: { checked: false }, content: [p(text('todo'))] },
          ],
        },
        { type: 'blockquote', content: [p(text('quoted'))] },
        { type: 'codeBlock', attrs: { language: 'ts' }, content: [text('const a = `x`')] },
        { type: 'horizontalRule' },
        p(text('line'), { type: 'hardBreak' }, text('break'), { type: 'image', attrs: { src: 'https://i/x.png', alt: 'An image', title: 'T' } }),
        {
          type: 'table',
          content: [
            {
              type: 'tableRow',
              content: [
                { type: 'tableHeader', attrs: { align: 'left' }, content: [p(text('Name'))] },
                { type: 'tableHeader', attrs: { align: 'right' }, content: [p(text('Qty'))] },
              ],
            },
            {
              type: 'tableRow',
              content: [
                { type: 'tableCell', content: [p(text('a|b'))] },
                { type: 'tableCell', content: [p(text('2'))] },
              ],
            },
          ],
        },
      ],
    }

    expect(toMarkdown(doc)).toBe(
      [
        '## Plan',
        '',
        'Some **bold** and ***both***, ~~struck~~, <u>under</u>, `a*b` and a [link](https://example.com "Ex").',
        '',
        '- one\n- two\n  - nested',
        '',
        '3. three\n4. four',
        '',
        '- [x] done\n- [ ] todo',
        '',
        '> quoted',
        '',
        '```ts\nconst a = `x`\n```',
        '',
        '---',
        '',
        'line\\\nbreak![An image](https://i/x.png "T")',
        '',
        '| Name | Qty |\n| :--- | ---: |\n| a\\|b | 2 |',
        '',
      ].join('\n'),
    )
  })

  it('escapes text that would read as Markdown', () => {
    expect(toMarkdown({ type: 'doc', content: [p(text('# not a heading *nor* emphasis'))] })).toBe(
      '\\# not a heading \\*nor\\* emphasis\n',
    )
  })

  it('gives a table without a header row an empty one', () => {
    const md = toMarkdown({
      type: 'doc',
      content: [{ type: 'table', content: [{ type: 'tableRow', content: [{ type: 'tableCell', content: [p(text('x'))] }] }] }],
    })
    expect(md).toBe('|  |\n| --- |\n| x |\n')
  })

  it('exports what a live editor holds', () => {
    const editor = new Editor({
      element: document.createElement('div'),
      extensions: schemaExtensions(),
      content: '<h1>Title</h1><p>Hello <strong>world</strong></p><ul data-type="taskList"><li data-type="taskItem" data-checked="true"><p>Ship it</p></li></ul>',
    })
    expect(toMarkdown(editor.getJSON())).toBe('# Title\n\nHello **world**\n\n- [x] Ship it\n')
    editor.destroy()
  })

  it('makes comment quotes from plain text with blocks joined by a space', () => {
    expect(plainText({ type: 'doc', content: [p(text('one')), p(text('two'))] })).toBe('one two')
  })
})
