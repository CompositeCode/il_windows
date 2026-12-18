// jsdom has no layout. ProseMirror measures selections when it scrolls them into view, so give
// elements and ranges empty rectangles.
const emptyRect = (): DOMRect => ({ x: 0, y: 0, width: 0, height: 0, top: 0, left: 0, right: 0, bottom: 0, toJSON: () => ({}) }) as DOMRect
const emptyRects = (): DOMRectList => {
  const list = [] as unknown as DOMRectList & DOMRect[]
  ;(list as unknown as { item: (i: number) => DOMRect | null }).item = () => null
  return list
}

for (const proto of [Element.prototype, Range.prototype] as Array<{ getClientRects?: unknown; getBoundingClientRect?: unknown }>) {
  proto.getClientRects = emptyRects
  proto.getBoundingClientRect = emptyRect
}
if (!(Text.prototype as { getClientRects?: unknown }).getClientRects) {
  ;(Text.prototype as unknown as { getClientRects: () => DOMRectList }).getClientRects = emptyRects
}
if (!document.elementFromPoint) document.elementFromPoint = () => null
