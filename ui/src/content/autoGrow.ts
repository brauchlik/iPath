// R30: a text box that is one line high and grows with its text up to a maximum number of lines, then scrolls. The numbers come from the browser's computed style;
// the arithmetic is here so it can be tested without a layout engine.
export interface GrowInput {
  /** The element's scrollHeight with its height set to auto: the text plus padding. */
  scrollHeight: number;
  /** Top and bottom padding, and top and bottom border widths, in pixels. */
  paddingY: number;
  borderY: number;
  /** content-box adds padding and border to the height; border-box takes them inside. */
  borderBox: boolean;
  lineHeight: number;
  maxLines: number;
}

export function growTo(input: GrowInput): { height: number; scrolls: boolean } {
  const outside = input.borderBox ? input.borderY : -input.paddingY;
  const wanted = input.scrollHeight + outside;
  const cap = input.lineHeight * input.maxLines + input.paddingY + (input.borderBox ? input.borderY : 0);
  return wanted > cap ? { height: cap, scrolls: true } : { height: wanted, scrolls: false };
}
