// SCHEME1: the Slide Converter registers the ipath-wsi:// address on Windows. The case page opens it with the upload link inside (percent-encoded: the
// ticket stays in the address, the browser sends nothing to any server for it).
export const converterLaunchUrl = (uploadLink: string) => `ipath-wsi://open?link=${encodeURIComponent(uploadLink)}`;

// Only Windows has the Slide Converter; the button is offered to Windows browsers only.
export const isWindowsBrowser = (userAgent: string = typeof navigator === 'undefined' ? '' : navigator.userAgent) => /Windows/i.test(userAgent);

// Opens the address through a link click (the browser asks once whether the Slide Converter may open; nothing happens when it is not installed).
export function launchConverter(uploadLink: string): void {
  const a = document.createElement('a');
  a.href = converterLaunchUrl(uploadLink);
  a.rel = 'noopener';
  document.body.append(a);
  a.click();
  a.remove();
}
