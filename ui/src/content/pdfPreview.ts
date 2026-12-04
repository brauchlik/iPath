// REVIEW3 (R19): the single-file viewer shows a PDF inline with the browser's own viewer in a frame. Only where that works: a phone cannot
// show a PDF inline, and the app (Capacitor web view) cannot send the device token with a frame's request. There the Download button stays.
export interface PdfPreviewEnvironment {
  // The app: a bearer token travels in a header, which a frame's request cannot carry.
  app: boolean;
  // navigator.pdfViewerEnabled: the browser itself says whether it shows a PDF inline (false or missing: it does not).
  pdfViewerEnabled: boolean | undefined;
  // A phone or a touch device: the viewer there shows one page at best.
  narrow: boolean;
}

export const isPdf = (contentType: string): boolean => contentType.toLowerCase().split(';')[0]!.trim() === 'application/pdf';

export const canPreviewPdf = (environment: PdfPreviewEnvironment): boolean => !environment.app && environment.pdfViewerEnabled === true && !environment.narrow;

// The preview address is the download address plus "/preview", by its path only (same site, same cookie), never by the host it names.
export function pdfPreviewPath(download: string): string | null {
  try {
    return `${new URL(download, 'http://x.invalid').pathname.replace(/\/+$/, '')}/preview`;
  } catch {
    return null;
  }
}

export function browserPdfEnvironment(app: boolean): PdfPreviewEnvironment {
  return {
    app,
    pdfViewerEnabled: typeof navigator === 'undefined' ? undefined : (navigator as Navigator & { pdfViewerEnabled?: boolean }).pdfViewerEnabled,
    narrow: typeof window.matchMedia === 'function' && window.matchMedia('(max-width: 760px), (pointer: coarse)').matches,
  };
}
