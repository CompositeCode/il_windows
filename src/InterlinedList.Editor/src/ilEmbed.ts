import { Node, mergeAttributes } from '@tiptap/core'

/**
 * `ilEmbed`: a block that embeds an InterlinedList object (message, list, document) by URL.
 * The web editor inserts it; this editor keeps it intact and renders it as a link card.
 */
export const IlEmbed = Node.create({
  name: 'ilEmbed',
  group: 'block',
  atom: true,
  selectable: true,
  draggable: true,

  addAttributes() {
    return {
      url: { default: null },
      label: { default: null },
    }
  },

  parseHTML() {
    return [
      {
        tag: 'div[data-il-embed]',
        getAttrs: (el) => {
          const element = el as HTMLElement
          return { url: element.getAttribute('data-url'), label: element.getAttribute('data-label') }
        },
      },
    ]
  },

  renderHTML({ node, HTMLAttributes }) {
    const url = (node.attrs.url as string | null) ?? ''
    const label = (node.attrs.label as string | null) ?? url
    return [
      'div',
      mergeAttributes(HTMLAttributes, {
        'data-il-embed': '',
        'data-url': url,
        'data-label': node.attrs.label ?? '',
        class: 'il-embed',
      }),
      ['a', { href: url, rel: 'noopener noreferrer nofollow', target: '_blank' }, label],
    ]
  },
})
